using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using VaultBackend.Data;
using VaultBackend.Deployment;
using VaultBackend.Models;
using Xunit;

namespace VaultBackend.Tests;

public class StagingSecurityTests
{
    private const string Key = "test-only-not-a-deployment-secret-0123456789abcdef";

    [Theory]
    [InlineData("/api/wallet/create-checkout-session", "{\"amount\":100}")]
    [InlineData("/api/wallet/verify-session", "{\"sessionId\":\"mock_session_test\"}")]
    [InlineData("/api/wallet/convert", "{\"amountPkr\":100}")]
    [InlineData("/api/wallet/purchase", "{\"productId\":1}")]
    public async Task PublicDemo_RejectsFinancialWrites(string path, string body)
    {
        using var factory = new StagingFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        var response = await client.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("public_demo_read_only", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ColdStart_LivenessSurvivesDatabaseOutage_ReadinessFailsClosed_CorsIsExact()
    {
        using var factory = new StagingFactory();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
        var error = await client.GetAsync("/api/tournaments");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.DoesNotContain("Password", await error.Content.ReadAsStringAsync());
        using var allowed = new HttpRequestMessage(HttpMethod.Options, "/tournamentHub/negotiate");
        allowed.Headers.Add("Origin", "https://vault.example");
        allowed.Headers.Add("Access-Control-Request-Method", "POST");
        var result = await client.SendAsync(allowed);
        Assert.Equal("https://vault.example", result.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", result.Headers.GetValues("Access-Control-Allow-Credentials").Single());
        using var denied = new HttpRequestMessage(HttpMethod.Options, "/tournamentHub/negotiate");
        denied.Headers.Add("Origin", "https://untrusted.example");
        denied.Headers.Add("Access-Control-Request-Method", "POST");
        Assert.False((await client.SendAsync(denied)).Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task PublicDemoGuard_BlocksDirectCreditsAndPaidTournamentEvenOutsideControllers()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Demo:Public"] = "true" }).Build();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection).AddInterceptors(new PublicDemoSaveGuard(config)).Options);
        await db.Database.MigrateAsync();
        db.Users.Add(new User { Username = "demo", Email = "demo@example.invalid", Wallet = new Wallet() });
        await db.SaveChangesAsync();
        (await db.Wallets.SingleAsync()).Balance = 10;
        await Assert.ThrowsAsync<PublicDemoViolationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(0m, (await db.Wallets.SingleAsync()).Balance);
        db.Tournaments.Add(new Tournament { OrganizerId = 1, EntryFee = 1, MaxSlots = 2 });
        await Assert.ThrowsAsync<PublicDemoViolationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.Transactions.Add(new Transaction { WalletId = 1, Amount = 0, Type = TransactionType.Deposit });
        await Assert.ThrowsAsync<PublicDemoViolationException>(() => db.SaveChangesAsync());
    }

    [Theory]
    [InlineData("Disable")]
    [InlineData("Require")]
    [InlineData("VerifyCA")]
    public void PublicConnection_RequiresHostCertificateVerification(string ssl) =>
        Assert.Throws<InvalidOperationException>(() => StagingSettings.PostgresConnection(
            $"Host=example.invalid;Username=test;SSL Mode={ssl}", true));

    [Fact]
    public void PublicPool_IsBoundedAndSecretsAreNotLogged()
    {
        var settings = new NpgsqlConnectionStringBuilder(StagingSettings.PostgresConnection(
            "Host=example.invalid;Username=test;SSL Mode=VerifyFull;Maximum Pool Size=100", true));
        Assert.Equal(5, settings.MaxPoolSize);
        Assert.Equal(0, settings.MinPoolSize);
        Assert.Equal(0, settings.MaxAutoPrepare);
        Assert.False(settings.IncludeErrorDetail);
        Assert.False(settings.LogParameters);
        Assert.Throws<InvalidOperationException>(() =>
            StagingSettings.FrontendOrigin("http://localhost:5173", false));
    }

    private static string Token() => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
        issuer: "VaultBackend", audience: "VaultFrontend",
        claims: new[] { new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Role, "Admin") },
        expires: DateTime.UtcNow.AddMinutes(10),
        signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)),
            SecurityAlgorithms.HmacSha256)));

    private static (string Base64, string Sha256) ReadTestRootCertificate(string connectionString)
    {
        var rootCertificatePath = new NpgsqlConnectionStringBuilder(connectionString).RootCertificate;
        if (string.IsNullOrWhiteSpace(rootCertificatePath))
            throw new InvalidOperationException("The TLS test connection must specify its trusted root certificate.");

        var certificatePem = System.IO.File.ReadAllBytes(rootCertificatePath);
        return (Convert.ToBase64String(certificatePem), Convert.ToHexString(SHA256.HashData(certificatePem)));
    }

    private sealed class StagingFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Production");

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var testTls = Environment.GetEnvironmentVariable("VAULT_TEST_POSTGRES_TLS")
                ?? throw new InvalidOperationException("Set VAULT_TEST_POSTGRES_TLS for production-mode hosting tests.");
            var (rootCertificate, rootCertificateSha256) = ReadTestRootCertificate(testTls);

            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Jwt:Key"] = Key,
                    ["Demo:Public"] = "true",
                    ["Database:Provider"] = "Postgres",
                    ["Database:RootCertificateBase64"] = rootCertificate,
                    ["Database:RootCertificateSha256"] = rootCertificateSha256,
                    ["Frontend:Origin"] = "https://vault.example",
                    ["Payments:EnableMockMode"] = "false",
                    ["Stripe:SecretKey"] = "",
                    ["ConnectionStrings:DefaultConnection"] =
                        "Host=127.0.0.1;Port=1;Database=unavailable;Username=test;SSL Mode=VerifyFull"
                }));
            return base.CreateHost(builder);
        }
    }
}
