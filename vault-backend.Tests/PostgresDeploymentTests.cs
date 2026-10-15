using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using VaultBackend.Controllers;
using VaultBackend.Data;
using VaultBackend.Models;
using VaultBackend.Services;
using Xunit;

namespace VaultBackend.Tests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VAULT_TEST_POSTGRES")))
            Skip = "Set VAULT_TEST_POSTGRES to a disposable local PostgreSQL server; CI requires it.";
    }
}

public class PostgresDeploymentTests
{
    [PostgresFact]
    public async Task DemoDatabaseConstraints_RejectMoneyEvenWhenAppIsBypassed()
    {
        await using var store = await PgStore.Create(balance: 0);
        await using var db = store.Open();
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "deployment", "demo-database-guard.sql"));
        await db.Database.ExecuteSqlRawAsync(sql);
        await db.Database.ExecuteSqlRawAsync(sql); // Upgrading demo guards is repeatable.
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("""UPDATE vault_app."Wallets" SET "Balance" = 1 WHERE "UserId" = 2"""));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("""UPDATE vault_app."Tournaments" SET "PrizePool" = 1"""));
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO vault_app."Transactions" ("WalletId","Amount","Type","Description","CreatedAt")
            VALUES (1,0,3,'blocked',now())
            """));
        Assert.Equal(201, await store.Join(2));
    }

    [PostgresFact]
    public async Task InvalidPrecisionAndUnspecifiedTime_AreRejectedWithoutRounding()
    {
        await using var store = await PgStore.Create();
        await using var db = store.Open();
        var tournament = await db.Tournaments.SingleAsync();
        tournament.EntryFee = 0.001m;
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() => db.SaveChangesAsync());
        tournament.EntryFee = 0;
        tournament.StartsAt = new DateTime(2030, 1, 1);
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() => db.SaveChangesAsync());
        await using var read = store.Open();
        Assert.Equal(0, (await read.Tournaments.SingleAsync()).EntryFee);
    }

    [PostgresFact]
    public async Task BrokenConnection_IsDiscardedAndNewContextCanReconnect()
    {
        await using var store = await PgStore.Create();
        await using var victim = store.Open();
        await victim.Database.OpenConnectionAsync();
        var pid = ((NpgsqlConnection)victim.Database.GetDbConnection()).ProcessID;
        await using (var control = store.Open())
            await control.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_terminate_backend({pid})");
        await Assert.ThrowsAnyAsync<Exception>(() => victim.Users.CountAsync());
        await using var recovered = store.Open();
        Assert.Equal(10, await recovered.Users.CountAsync());
    }

    [PostgresFact]
    public async Task Migrations_ArePostgresOnly_AndPreserveNumericUtcAndUniqueRegistration()
    {
        await using var store = await PgStore.Create();
        await using var db = store.Open();
        Assert.All(await db.Database.GetAppliedMigrationsAsync(), name => Assert.Contains("Postgres", name));
        Assert.False(db.Database.HasPendingModelChanges());
        var date = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var tournament = await db.Tournaments.SingleAsync();
        tournament.StartsAt = date;
        tournament.EntryFee = 12.34m;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        tournament = await db.Tournaments.SingleAsync();
        Assert.Equal(date, tournament.StartsAt);
        Assert.Equal(DateTimeKind.Utc, tournament.CreatedAt.Kind);
        Assert.Equal(12.34m, tournament.EntryFee);
        db.TournamentRegistrations.Add(new() { TournamentId = 1, UserId = 2 });
        await db.SaveChangesAsync();
        db.TournamentRegistrations.Add(new() { TournamentId = 1, UserId = 2 });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [PostgresFact]
    public async Task ConcurrentJoins_DoNotOverbookOrDebitRejectedPlayers()
    {
        await using var store = await PgStore.Create(fee: 12.34m, capacity: 2);
        var outcomes = await Task.WhenAll(Enumerable.Range(2, 4).Select(user => store.Join(user)));
        Assert.Equal(2, outcomes.Count(code => code == 201));
        Assert.Equal(2, outcomes.Count(code => code == 400));
        await using var db = store.Open();
        Assert.Equal(2, await db.TournamentRegistrations.CountAsync());
        Assert.Equal(2, (await db.Tournaments.SingleAsync()).FilledSlots);
        Assert.Equal(2, await db.Transactions.CountAsync());
        Assert.Equal(2, await db.Wallets.CountAsync(w => w.Balance == 87.66m));
    }

    [PostgresFact]
    public async Task DuplicateAndInsufficientJoins_LeaveOneOrNoDebit()
    {
        await using var store = await PgStore.Create(fee: 75m);
        var results = await Task.WhenAll(store.Join(2), store.Join(2));
        Assert.Equal(new[] { 201, 400 }, results.OrderBy(x => x));
        await using var db = store.Open();
        (await db.Wallets.SingleAsync(w => w.UserId == 3)).Balance = 1;
        await db.SaveChangesAsync();
        Assert.Equal(402, await store.Join(3));
        db.ChangeTracker.Clear();
        Assert.Single(await db.TournamentRegistrations.ToListAsync());
        Assert.Single(await db.Transactions.ToListAsync());
        Assert.Equal(25m, (await db.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
    }

    [PostgresFact]
    public async Task FailedJoin_RollsBackBalanceLedgerAndMembership()
    {
        await using var store = await PgStore.Create(fee: 25m);
        await using (var db = store.Open())
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION vault_app.reject_registration() RETURNS trigger LANGUAGE plpgsql AS
                $$ BEGIN RAISE EXCEPTION 'injected failure'; END $$;
                CREATE TRIGGER reject_registration BEFORE INSERT ON vault_app."TournamentRegistrations"
                FOR EACH ROW EXECUTE FUNCTION vault_app.reject_registration();
                """);
        await Assert.ThrowsAsync<DbUpdateException>(() => store.Join(2));
        await using var read = store.Open();
        Assert.Empty(await read.TournamentRegistrations.ToListAsync());
        Assert.Empty(await read.Transactions.ToListAsync());
        Assert.Equal(100m, (await read.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
        Assert.Equal(0, (await read.Tournaments.SingleAsync()).FilledSlots);
    }

    [PostgresFact]
    public async Task XminProtectsBalanceAndPointsIncludingUnchangedBalance()
    {
        await using var store = await PgStore.Create();
        await using var stale = store.Open();
        var oldWallet = await stale.Wallets.SingleAsync(w => w.UserId == 2);
        await using (var fresh = store.Open())
        {
            (await fresh.Wallets.SingleAsync(w => w.UserId == 2)).VaultPoints = 7;
            await fresh.SaveChangesAsync();
        }
        oldWallet.Balance -= 10;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        await using var read = store.Open();
        Assert.Equal(100m, (await read.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
        Assert.Equal(7, (await read.Wallets.SingleAsync(w => w.UserId == 2)).VaultPoints);
    }

    [PostgresFact]
    public async Task ConcurrentStartAndJoin_SeedOnlyCommittedRoster()
    {
        await using var store = await PgStore.Create();
        Assert.Equal(201, await store.Join(2));
        Assert.Equal(201, await store.Join(3));
        await using var startDb = store.Open();
        await startDb.Tournaments.FindAsync(1);
        var join = store.Join(4);
        var start = new BracketService(startDb).GenerateSingleEliminationBracket(1);
        await Task.WhenAll(join, start);
        Assert.Contains(await join, new[] { 201, 400 });
        await using var read = store.Open();
        var members = await read.TournamentRegistrations.OrderBy(r => r.UserId).Select(r => r.UserId).ToArrayAsync();
        var matches = await read.Matches.Where(m => m.Round == 1).ToListAsync();
        Assert.Equal(members, matches.SelectMany(m => new[] { m.Player1Id, m.Player2Id }).OfType<int>().OrderBy(x => x));
        Assert.Equal(TournamentStatus.InProgress, (await read.Tournaments.SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task Brackets_KeepSeedsByesAndAtomicGenerationOnPostgres()
    {
        foreach (var count in new[] { 2, 3, 5, 6, 7, 8 })
        {
            await using var store = await PgStore.Create(capacity: 16);
            for (var i = 2; i < count + 2; i++) Assert.Equal(201, await store.Join(i));
            await using var db = store.Open();
            await new BracketService(db).GenerateSingleEliminationBracket(1);
            var first = await db.Matches.Where(m => m.Round == 1).OrderBy(m => m.MatchNumber).ToListAsync();
            Assert.DoesNotContain(first, m => m.Player1Id == null && m.Player2Id == null);
            Assert.Equal(count, first.SelectMany(m => new[] { m.Player1Id, m.Player2Id }).OfType<int>().Distinct().Count());
            var size = 2;
            while (size < count) size *= 2;
            Assert.Equal(size - count, first.Count(m => m.Status == MatchStatus.Completed));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => new BracketService(db).GenerateSingleEliminationBracket(1));
            Assert.Single(await db.Brackets.ToListAsync());
        }
    }

    [PostgresFact]
    public async Task BracketFailure_RollsBackAllIntermediateSaves()
    {
        await using var store = await PgStore.Create();
        await store.Join(2);
        await store.Join(3);
        await using var db = store.Open();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION vault_app.reject_start() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN RAISE EXCEPTION 'injected failure'; END $$;
            CREATE TRIGGER reject_start BEFORE UPDATE ON vault_app."Tournaments"
            FOR EACH ROW EXECUTE FUNCTION vault_app.reject_start();
            """);
        await Assert.ThrowsAsync<DbUpdateException>(
            () => new BracketService(db).GenerateSingleEliminationBracket(1));
        await using var read = store.Open();
        Assert.Empty(await read.Brackets.ToListAsync());
        Assert.Empty(await read.Matches.ToListAsync());
        Assert.Equal(TournamentStatus.Open, (await read.Tournaments.SingleAsync()).Status);
    }

    private sealed class PgStore : IAsyncDisposable
    {
        private readonly string database = "vault_test_" + Guid.NewGuid().ToString("N");
        private readonly string admin = Environment.GetEnvironmentVariable("VAULT_TEST_POSTGRES")!;
        public PostgresDbContext Open()
        {
            var cs = new NpgsqlConnectionStringBuilder(admin) { Database = database, Pooling = false };
            return new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(cs.ConnectionString,
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "vault_app")).Options);
        }

        public static async Task<PgStore> Create(decimal fee = 0, int capacity = 8, decimal balance = 100)
        {
            var store = new PgStore();
            await using var admin = new NpgsqlConnection(store.admin);
            await admin.OpenAsync();
            await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{store.database}\"", admin))
                await create.ExecuteNonQueryAsync();
            await using var db = store.Open();
            await db.Database.MigrateAsync();
            // Generated identities, not manually assigned IDs, also exercise PostgreSQL sequences.
            for (var i = 1; i <= 10; i++)
                db.Users.Add(new User { Username = $"user{i}", Email = $"user{i}@example.invalid",
                    Rank = PlayerRank.Gold, Wallet = new Wallet { Balance = balance } });
            await db.SaveChangesAsync();
            db.Tournaments.Add(new Tournament { OrganizerId = 1, MaxSlots = capacity, EntryFee = fee });
            await db.SaveChangesAsync();
            return store;
        }

        public async Task<int> Join(int userId)
        {
            await using var db = Open();
            var controller = new TournamentsController(db)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }, "test"))
                }}
            };
            return Assert.IsAssignableFrom<ObjectResult>(await controller.Join(1)).StatusCode!.Value;
        }

        public async ValueTask DisposeAsync()
        {
            if (!database.StartsWith("vault_test_", StringComparison.Ordinal)) throw new InvalidOperationException();
            await using var connection = new NpgsqlConnection(admin);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
