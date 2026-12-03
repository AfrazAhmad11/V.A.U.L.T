using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using VaultBackend.Models;
using Xunit;

namespace VaultBackend.Tests;

// SQL identifiers/passwords below are generated GUIDs owned by this disposable test.
#pragma warning disable EF1002
[Collection("PostgresContracts")]
public sealed class PostgresHttpSecurityTests
{
    private const string Key = "http-test-only-signing-key-0123456789abcdef";
    [Fact]
    public async Task RestrictedRole_TlsHttp_SignupRollback_NoPrivilegeOrMoneyInjection_FreeLifecycle()
    {
        var tls = Environment.GetEnvironmentVariable("VAULT_TEST_POSTGRES_TLS")
            ?? throw new InvalidOperationException("Set VAULT_TEST_POSTGRES_TLS to the local test server with SSL Mode=VerifyFull and its trusted root certificate.");
        await using var store = await PostgresTestDatabase.Create();
        var role = "vault_http_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await using var owner = store.Open();
        owner.Users.Add(new User { Username = "owner", Email = "owner@example.invalid", Role = UserRole.Organizer,
            Institution = "Demo university", Wallet = new Wallet() });
        await owner.SaveChangesAsync();
        var organizer = (await owner.Users.SingleAsync()).UserId;
        var deployment = Path.Combine(AppContext.BaseDirectory, "deployment");
        await owner.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(Path.Combine(deployment, "demo-database-guard.sql")));
        var database = new NpgsqlConnectionStringBuilder(store.ConnectionString).Database!;
        var grants = (await File.ReadAllTextAsync(Path.Combine(deployment, "runtime-role.sql")))
            .Replace("vault_demo", role).Replace("DATABASE postgres", $"DATABASE \"{database}\"");
        await owner.Database.ExecuteSqlRawAsync(grants);
        await owner.Database.ExecuteSqlRawAsync(grants); // Preserve password and reset grants on reapply.
        await owner.Database.ExecuteSqlRawAsync($"ALTER ROLE \"{role}\" PASSWORD '{password}'");
        var cs = new NpgsqlConnectionStringBuilder(tls) { Database = database, Username = role, Password = password, Pooling = false };
        try
        {
            using var factory = new DemoFactory(cs.ConnectionString);
            using var client = factory.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
            // Real HTTP signup using the restricted login, not a controller-only test.
            await owner.Database.ExecuteSqlRawAsync(PostgresTestDatabase.FailureTrigger("Wallets", "INSERT"));
            var payload = new { Username = "attacker", Email = "attacker@example.invalid", Password = "test-password",
                GameTag = "FPS", City = "Demo", Rank = "Gold", Institution = "Demo university", Role = "Admin", IsInstitutionVerified = true,
                CampusChampionCount = 99, Balance = 500, Wallet = new { Balance = 500, VaultPoints = 500 } };
            Assert.Equal(HttpStatusCode.InternalServerError, (await client.PostAsJsonAsync("/api/auth/register", payload)).StatusCode);
            Assert.False(await owner.Users.AnyAsync(u => u.Username == "attacker"));
            Assert.Equal(1, await owner.Wallets.CountAsync());
            await owner.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_write ON vault_app.\"Wallets\"; DROP FUNCTION vault_app.fail_write()");
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/auth/register", payload)).StatusCode);
            owner.ChangeTracker.Clear();
            var player = await owner.Users.SingleAsync(u => u.Username == "attacker");
            Assert.Equal(UserRole.Player, player.Role); Assert.False(player.IsInstitutionVerified);
            Assert.Equal(0, player.CampusChampionCount);
            var wallet = await owner.Wallets.SingleAsync(w => w.UserId == player.UserId);
            Assert.Equal(0, wallet.Balance); Assert.Equal(0, wallet.VaultPoints);
            var login = await client.PostAsJsonAsync("/api/auth/login", new { payload.Email, payload.Password });
            var loginJson = await login.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Player", loginJson.GetProperty("role").GetString());
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", loginJson.GetProperty("token").GetString());
            var free = new { Title = "Free demo", GameTitle = "Valorant", GameTag = "FPS", City = "Demo", TargetInstitution = "Demo university", MaxSlots = 2, EntryFee = 0, PrizePool = 0 };
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/tournaments", free)).StatusCode);
            foreach (var path in new[] { "create-checkout-session", "verify-session", "convert", "purchase" })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/wallet/" + path,
                    new { Amount = 100, SessionId = "mock_session_attack", AmountPkr = 100, ProductId = 1 })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/users/profile",
                new { Username = "attacker", GameTag = "FPS", City = "Demo", Rank = "Gold", Role = "Admin" })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(organizer, "Organizer"));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/tournaments",
                new { free.Title, free.GameTitle, free.GameTag, free.City, free.MaxSlots, EntryFee = 1, PrizePool = 1 })).StatusCode);
            var created = await client.PostAsJsonAsync("/api/tournaments", free);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var tournament = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tournamentId").GetInt32();
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/tournaments/{tournament}/join", new { })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(player.UserId, "Player"));
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/tournaments/{tournament}/join", new { })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(organizer, "Organizer"));
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/brackets/generate/{tournament}", new { })).StatusCode);
            var match = await owner.Matches.AsNoTracking().SingleAsync(m => m.Bracket.TournamentId == tournament);
            // Real SignalR negotiate/handshake/group invocation and delivered event.
            // Long polling runs through TestServer; browser WebSocket checks remain
            // part of the public deployment checklist, not a mocked transport claim.
            await using var hub = new HubConnectionBuilder().WithUrl(new Uri(client.BaseAddress!, "/tournamentHub"), options => {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            }).Build();
            var notified = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            hub.On<int, int?>("MatchUpdated", (id, _) => { notified.TrySetResult(id); });
            await hub.StartAsync();
            await hub.InvokeAsync("JoinTournamentGroup", tournament.ToString());
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(match.Player1Id!.Value, "Player"));
            var proposal = await client.PostAsJsonAsync($"/api/matches/{match.MatchId}/report", new { Player1Score = 3, Player2Score = 1, Amount = 1000 });
            Assert.Equal(HttpStatusCode.OK, proposal.StatusCode);
            Assert.Equal(match.MatchId, await notified.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            var proposalId = (await proposal.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("proposalId").GetGuid();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(match.Player2Id!.Value, "Player"));
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/matches/{match.MatchId}/confirm", new { ProposalId = proposalId })).StatusCode);
            Assert.Equal(0, (await owner.TournamentSettlements.SingleAsync()).Amount);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(organizer, "Organizer"));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"/api/tournaments/{tournament}")).StatusCode);
            // Restricted-role edits and cancellation, then a separately adjudicated final.
            var extra = await client.PostAsJsonAsync("/api/tournaments", free);
            var extraId = (await extra.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tournamentId").GetInt32();
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/tournaments/{extraId}", free)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/tournaments/{extraId}")).StatusCode);
            extra = await client.PostAsJsonAsync("/api/tournaments", free);
            extraId = (await extra.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tournamentId").GetInt32();
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/tournaments/{extraId}/join", new { })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(player.UserId, "Player"));
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/tournaments/{extraId}/join", new { })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(organizer, "Organizer"));
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/brackets/generate/{extraId}", new { })).StatusCode);
            var disputed = await owner.Matches.AsNoTracking().SingleAsync(m => m.Bracket.TournamentId == extraId);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(disputed.Player1Id!.Value, "Player"));
            var reported = await client.PostAsJsonAsync($"/api/matches/{disputed.MatchId}/report", new { Player1Score = 3, Player2Score = 1 });
            var pending = (await reported.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("proposalId").GetGuid();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(disputed.Player2Id!.Value, "Player"));
            var rejected = await client.PostAsJsonAsync($"/api/matches/{disputed.MatchId}/reject", new { ProposalId = pending, Reason = "Disputed demo score" });
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
            var disputeId = (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("disputeId").GetInt32();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(organizer, "Organizer"));
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/disputes/{disputeId}/resolve", new {
                WinnerId = disputed.Player1Id, Player1Score = 3, Player2Score = 1, Resolution = "Reviewed demonstration" })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(player.UserId, "Player"));
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/disputes", new { MatchId = disputed.MatchId, Reason = "Repeat appeal is final" })).StatusCode);
            Assert.Equal(2, await owner.TournamentSettlements.CountAsync());
            Assert.Equal(2, await owner.Users.AsNoTracking().Where(u => u.UserId == organizer).Select(u => u.CampusChampionCount).SingleAsync());
            Assert.Empty(await owner.Transactions.ToListAsync());
            Assert.All(await owner.Wallets.ToListAsync(), w => { Assert.Equal(0, w.Balance); Assert.Equal(0, w.VaultPoints); });
            // Bypass HTTP and the SaveChanges interceptor with the same restricted DB role.
            await using var runtime = new NpgsqlConnection(cs.ConnectionString);
            await runtime.OpenAsync();
            foreach (var sql in new[] {
                "UPDATE vault_app.\"Users\" SET \"Role\"=2",
                "UPDATE vault_app.\"Wallets\" SET \"Balance\"=1",
                "UPDATE vault_app.\"Wallets\" SET \"VaultPoints\"=1",
                "UPDATE vault_app.\"Tournaments\" SET \"PrizePool\"=1",
                "UPDATE vault_app.\"Tournaments\" SET \"EntryFee\"=1",
                "UPDATE vault_app.\"TournamentSettlements\" SET \"Amount\"=1",
                $"INSERT INTO vault_app.\"Wallets\" (\"UserId\",\"Balance\",\"VaultPoints\",\"Currency\",\"CreatedAt\") VALUES ({player.UserId},1,0,'PKR',now())",
                $"INSERT INTO vault_app.\"Transactions\" (\"WalletId\",\"Amount\",\"Type\",\"Description\",\"CreatedAt\") VALUES ({wallet.WalletId},1,0,'attack',now())",
                "CREATE TABLE vault_app.attack (id int)",
                "INSERT INTO vault_app.\"Users\" (\"Username\",\"Email\",\"PasswordHash\",\"GameTag\",\"City\",\"Rank\",\"Role\",\"Bio\",\"CreatedAt\",\"IsInstitutionVerified\",\"CampusChampionCount\") VALUES ('evil','evil@example.invalid','','','',3,2,'',now(),false,0)" })
            {
                await using var command = new NpgsqlCommand(sql, runtime);
                var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
                Assert.Contains(error.SqlState, new[] { PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.CheckViolation });
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await owner.Database.ExecuteSqlRawAsync($"DROP OWNED BY \"{role}\"; DROP ROLE \"{role}\"");
        }
    }

    private static string Token(int id, string role) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
        issuer: "VaultBackend", audience: "VaultFrontend", expires: DateTime.UtcNow.AddMinutes(10),
        claims: new[] { new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim(ClaimTypes.Role, role) },
        signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256)));
    private static (string Base64, string Sha256) ReadTestRootCertificate(string connectionString)
    {
        var rootCertificatePath = new NpgsqlConnectionStringBuilder(connectionString).RootCertificate;
        if (string.IsNullOrWhiteSpace(rootCertificatePath))
            throw new InvalidOperationException("The TLS test connection must specify its trusted root certificate.");

        var certificatePem = System.IO.File.ReadAllBytes(rootCertificatePath);
        return (Convert.ToBase64String(certificatePem), Convert.ToHexString(SHA256.HashData(certificatePem)));
    }

    private sealed class DemoFactory(string connection) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Production");
        protected override IHost CreateHost(IHostBuilder builder)
        {
            var (rootCertificate, rootCertificateSha256) = ReadTestRootCertificate(connection);
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?> {
                ["Jwt:Key"] = Key, ["Demo:Public"] = "true", ["Database:Provider"] = "Postgres",
                ["Database:RootCertificateBase64"] = rootCertificate,
                ["Database:RootCertificateSha256"] = rootCertificateSha256,
                ["Frontend:Origin"] = "https://vault.example", ["Payments:EnableMockMode"] = "false",
                ["Stripe:SecretKey"] = "", ["ConnectionStrings:DefaultConnection"] = connection }));
            return base.CreateHost(builder);
        }
    }
}
