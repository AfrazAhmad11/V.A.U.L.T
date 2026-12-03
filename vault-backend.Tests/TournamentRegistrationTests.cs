using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VaultBackend.Controllers;
using VaultBackend.Data;
using VaultBackend.DTOs;
using VaultBackend.Models;
using VaultBackend.Services;
using Xunit;

namespace VaultBackend.Tests;

public class TournamentRegistrationTests
{
    protected virtual bool UsePostgres => false;
    private Task<TestStore> CreateStore(decimal fee = 0, int capacity = 4,
        TournamentStatus status = TournamentStatus.Open, string? institution = null, bool fileBacked = false) =>
        TestStore.Create(fee, capacity, status, institution, fileBacked, UsePostgres);

    [Fact]
    public async Task ConcurrentRegistrationAndCapacityEdit_ValidateUnderSameLock()
    {
        await using var store = await CreateStore(fileBacked: true);
        await store.Join(2); await store.Join(3);
        using var gate = new Barrier(3);
        var join = Task.Run(async () => { gate.SignalAndWait(TimeSpan.FromSeconds(20)); return await store.Join(4); });
        var edit = Task.Run(async () => {
            await using var db = store.Open();
            await db.Tournaments.FindAsync(1); // Deliberately cache the earlier roster state.
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            return Code(await Controller(db, 1).Update(1, Dto(2)));
        });
        gate.SignalAndWait(TimeSpan.FromSeconds(20));
        await Task.WhenAll(join, edit);
        Assert.True((await join == 201 && await edit == 400) || (await join == 400 && await edit == 200));
        await using var read = store.Open();
        var tournament = await read.Tournaments.SingleAsync();
        Assert.Equal(await read.TournamentRegistrations.CountAsync(), tournament.FilledSlots);
        Assert.True(tournament.FilledSlots <= tournament.MaxSlots);
    }

    [Fact]
    public async Task ConcurrentRegistrationAndCancellation_RefundOnlyCommittedRoster()
    {
        await using var store = await CreateStore(fee: 25, fileBacked: true);
        await store.Join(2);
        using var gate = new Barrier(3);
        var join = Task.Run(async () => {
            await using var db = store.Open(); gate.SignalAndWait(TimeSpan.FromSeconds(20));
            var result = await Controller(db, 3).Join(1);
            return result is StatusCodeResult status ? status.StatusCode : Code(result);
        });
        var cancel = Task.Run(async () => {
            await using var db = store.Open(); gate.SignalAndWait(TimeSpan.FromSeconds(20));
            return Code(await Controller(db, 1).Delete(1));
        });
        gate.SignalAndWait(TimeSpan.FromSeconds(20)); await Task.WhenAll(join, cancel);
        Assert.Equal(200, await cancel); Assert.Contains(await join, new[] { 201, 404 });
        await using var read = store.Open();
        Assert.Empty(await read.Tournaments.ToListAsync()); Assert.Empty(await read.TournamentRegistrations.ToListAsync());
        Assert.All(await read.Wallets.ToListAsync(), w => Assert.Equal(100, w.Balance));
        Assert.Equal(await join == 201 ? 4 : 2, await read.Transactions.CountAsync());
    }
    [Theory]
    [InlineData(1)]
    [InlineData(2030)]
    public async Task CreateAndRead_PreserveExplicitStartAcrossContexts(int year)
    {
        await using var store = await CreateStore();
        var expected = year == 1 ? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)
            : new DateTime(year, 4, 5, 12, 30, 0, DateTimeKind.Utc);
        await using (var db = store.Open())
            Assert.Equal(201, Code(await Controller(db, 1).Create(Dto(4, expected))));

        await using var read = store.Open();
        var persisted = await read.Tournaments.OrderBy(t => t.TournamentId).LastAsync();
        Assert.Equal(expected, persisted.StartsAt);
        Assert.Equal(DateTimeKind.Utc, persisted.StartsAt.Kind);
        var single = Assert.IsType<TournamentResponseDto>(
            Assert.IsType<OkObjectResult>(await Controller(read, 1).GetById(persisted.TournamentId)).Value);
        Assert.Equal(expected, single.StartsAt);
        var list = Assert.IsType<List<TournamentResponseDto>>(
            Assert.IsType<OkObjectResult>(await Controller(read, 1).GetAll(null, null, null)).Value);
        Assert.Equal(expected, list.Single(t => t.TournamentId == persisted.TournamentId).StartsAt);
    }

    [Fact]
    public async Task OmittedStart_DefaultsOnlyOnCreate_AndUpdatePreservesIt()
    {
        await using var store = await CreateStore();
        var before = DateTime.UtcNow.AddDays(7);
        await using (var db = store.Open())
            Assert.Equal(201, Code(await Controller(db, 1).Create(Dto(4))));
        DateTime start;
        int id;
        await using (var db = store.Open())
        {
            var tournament = await db.Tournaments.OrderBy(t => t.TournamentId).LastAsync();
            id = tournament.TournamentId;
            start = tournament.StartsAt;
            Assert.InRange(start, before, DateTime.UtcNow.AddDays(7));
            Assert.Equal(200, Code(await Controller(db, 1).Update(id, Dto(4))));
        }
        await using var read = store.Open();
        Assert.Equal(start, (await read.Tournaments.FindAsync(id))!.StartsAt);
    }

    [Fact]
    public async Task PaidJoin_DebitsExactlyOnce_AndDuplicateIsFriendly()
    {
        await using var store = await CreateStore(fee: 25);
        Assert.Equal(201, await store.Join(2));
        Assert.Equal((1, 1, TournamentStatus.Open, 75m, 1), await store.Snapshot());
        await using (var db = store.Open())
        {
            var duplicate = Assert.IsType<BadRequestObjectResult>(await Controller(db, 2).Join(1));
            Assert.Contains("Already joined", System.Text.Json.JsonSerializer.Serialize(duplicate.Value));
        }
        Assert.Equal((1, 1, TournamentStatus.Open, 75m, 1), await store.Snapshot());
        await using var read = store.Open();
        var ledger = await read.Transactions.SingleAsync();
        Assert.Equal(25m, ledger.Amount);
        Assert.Equal(TransactionType.EntryFee, ledger.Type);
    }

    [Fact]
    public async Task FreeJoin_UpdatesCountWithoutLedger()
    {
        await using var store = await CreateStore();
        Assert.Equal(201, await store.Join(2));
        Assert.Equal((1, 1, TournamentStatus.Open, 100m, 0), await store.Snapshot());
    }

    [Fact]
    public async Task DatabaseUniqueIndex_RejectsDuplicateWithoutController()
    {
        await using var store = await CreateStore();
        Assert.Equal(201, await store.Join(2));
        await using var db = store.Open();
        db.TournamentRegistrations.Add(new TournamentRegistration { TournamentId = 1, UserId = 2 });
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        if (UsePostgres)
            Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, Assert.IsType<Npgsql.PostgresException>(exception.InnerException).SqlState);
        else
            Assert.Equal(2067, Assert.IsType<SqliteException>(exception.InnerException).SqliteExtendedErrorCode);
        Assert.Equal((1, 1, TournamentStatus.Open, 100m, 0), await store.Snapshot());
    }

    [Fact]
    public async Task CapacityAndThresholds_RejectExtraPlayerWithoutCharging()
    {
        await using var store = await CreateStore(fee: 25);
        foreach (var user in new[] { 2, 3, 4 })
            Assert.Equal(201, await store.Join(user));
        Assert.Equal((3, 3, TournamentStatus.FillingFast, 75m, 3), await store.Snapshot());
        Assert.Equal(201, await store.Join(5));
        var before = await store.Snapshot();
        Assert.Equal(TournamentStatus.Full, before.Status);
        Assert.Equal(400, await store.Join(6));
        Assert.Equal(before, await store.Snapshot());
        await using var db = store.Open();
        Assert.Equal(100m, (await db.Wallets.SingleAsync(w => w.UserId == 6)).Balance);
    }

    [Theory]
    [InlineData(TournamentStatus.InProgress)]
    [InlineData(TournamentStatus.Completed)]
    [InlineData(TournamentStatus.Full)]
    public async Task ClosedState_RejectsJoinWithoutChanges(TournamentStatus status)
    {
        await using var store = await CreateStore(fee: 25, status: status);
        var before = await store.Snapshot();
        Assert.Equal(400, await store.Join(2));
        Assert.Equal(before, await store.Snapshot());
    }

    [Fact]
    public async Task InsufficientBalance_LeavesEverythingUnchanged()
    {
        await using var store = await CreateStore(fee: 101);
        var before = await store.Snapshot();
        Assert.Equal(402, await store.Join(2));
        Assert.Equal(before, await store.Snapshot());
    }

    [Theory]
    [InlineData("TournamentRegistrations", "INSERT")]
    [InlineData("Transactions", "INSERT")]
    [InlineData("Wallets", "UPDATE")]
    [InlineData("Tournaments", "UPDATE")]
    public async Task DatabaseFailure_RollsBackWholeJoin_AndPropagates(string table, string operation)
    {
        await using var store = await CreateStore(fee: 25);
        await using (var setup = store.Open())
        {
            // Test-only fault injection in the database, never in production code.
            var sql = $"CREATE TRIGGER FailJoin BEFORE {operation} ON {table} BEGIN SELECT RAISE(ABORT, 'injected failure'); END;";
            await setup.Database.ExecuteSqlRawAsync(setup.Database.IsNpgsql()
                ? PostgresTestDatabase.FailureTrigger(table, operation) : sql);
        }
        var before = await store.Snapshot();
        await Assert.ThrowsAsync<DbUpdateException>(() => store.Join(2));
        Assert.Equal(before, await store.Snapshot());
    }

    [Theory]
    [InlineData(null, 403)]
    [InlineData("Other university", 403)]
    [InlineData("NUST", 201)]
    public async Task InstitutionRestriction_IsPreserved(string? institution, int expected)
    {
        await using var store = await CreateStore(fee: 25, institution: "NUST");
        await using (var db = store.Open())
        {
            (await db.Users.FindAsync(2))!.Institution = institution;
            await db.SaveChangesAsync();
        }
        var before = await store.Snapshot();
        Assert.Equal(expected, await store.Join(2));
        if (expected == 403) Assert.Equal(before, await store.Snapshot());
        else Assert.Equal((1, 1, TournamentStatus.Open, 75m, 1), await store.Snapshot());
    }

    [Fact]
    public async Task CapacityEdits_CannotShrinkBelowCount_AndCanReopenFullTournament()
    {
        await using var store = await CreateStore(capacity: 2);
        Assert.Equal(201, await store.Join(2));
        Assert.Equal(201, await store.Join(3));
        var before = await store.Snapshot();
        await using (var db = store.Open())
            Assert.Equal(400, Code(await Controller(db, 1).Update(1, Dto(1))));
        Assert.Equal(before, await store.Snapshot());
        await using (var db = store.Open())
            Assert.Equal(200, Code(await Controller(db, 1).Update(1, Dto(4))));
        Assert.Equal((2, 2, TournamentStatus.Open, 100m, 0), await store.Snapshot());
        Assert.Equal(201, await store.Join(4));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentJoins_UseIndependentConnections_AndNeverOverbookOrDoubleCharge(bool sameUser)
    {
        await using var store = await CreateStore(fee: 25, capacity: 2, fileBacked: true);
        Assert.Equal(201, await store.Join(2));
        using var gate = new Barrier(3);
        Task<int> Attempt(int user) => Task.Run(async () =>
        {
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            return await store.Join(user);
        });
        var first = Attempt(3);
        var second = Attempt(sameUser ? 3 : 4);
        gate.SignalAndWait(TimeSpan.FromSeconds(20));
        var results = await Task.WhenAll(first, second);
        Assert.Equal(new[] { 201, 400 }, results.OrderBy(code => code).ToArray());
        Assert.Equal((2, 2, TournamentStatus.Full, 75m, 2), await store.Snapshot());
        await using var db = store.Open();
        Assert.Equal(550m, (await db.Wallets.ToListAsync()).Sum(w => w.Balance));
    }

    [Fact]
    public async Task ConcurrentJoinsAcrossTournaments_CannotOverspendSameWallet()
    {
        await using var store = await CreateStore(fee: 75, fileBacked: true);
        await using (var db = store.Open())
        {
            db.Tournaments.Add(new Tournament { OrganizerId = 1, MaxSlots = 4, EntryFee = 75 });
            await db.SaveChangesAsync();
        }
        using var gate = new Barrier(3);
        Task<int> Attempt(int id) => Task.Run(async () =>
        {
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            await using var db = store.Open();
            return Code(await Controller(db, 2).Join(id));
        });
        var first = Attempt(1);
        var second = Attempt(2);
        gate.SignalAndWait(TimeSpan.FromSeconds(20));
        Assert.Equal(new[] { 201, 402 }, (await Task.WhenAll(first, second)).OrderBy(x => x));
        await using var read = store.Open();
        Assert.Equal(25m, (await read.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
        Assert.Single(await read.Transactions.ToListAsync());
        Assert.Single(await read.TournamentRegistrations.ToListAsync());
        Assert.Equal(1, await read.Tournaments.SumAsync(t => t.FilledSlots));
    }

    [Fact]
    public async Task StaleWalletWrite_CannotOverwriteEntryFeeDebit()
    {
        await using var store = await CreateStore(fee: 25);
        await using var stale = store.Open();
        var wallet = await stale.Wallets.SingleAsync(w => w.UserId == 2);
        Assert.Equal(201, await store.Join(2));
        wallet.Balance += 50;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        Assert.Equal((1, 1, TournamentStatus.Open, 75m, 1), await store.Snapshot());
    }

    [Fact]
    public async Task BracketStart_FreezesMembership_WithoutChangingSeeds()
    {
        await using var store = await CreateStore();
        Assert.Equal(201, await store.Join(2));
        Assert.Equal(201, await store.Join(3));
        await using (var db = store.Open())
            await new BracketService(db).GenerateSingleEliminationBracket(1);
        var before = await store.Snapshot();
        Assert.Equal(TournamentStatus.InProgress, before.Status);
        Assert.Equal(400, await store.Join(4));
        Assert.Equal(before, await store.Snapshot());
    }

    [Fact]
    public async Task ActualRegistrationCount_RejectsJoinEvenIfStoredCountIsStale()
    {
        await using var store = await CreateStore(capacity: 2, fee: 25);
        await using (var db = store.Open())
        {
            db.TournamentRegistrations.AddRange(
                new TournamentRegistration { TournamentId = 1, UserId = 3 },
                new TournamentRegistration { TournamentId = 1, UserId = 4 });
            await db.SaveChangesAsync();
        }
        var before = await store.Snapshot();
        Assert.Equal(400, await store.Join(2));
        Assert.Equal(before, await store.Snapshot());
    }

    [Fact]
    public async Task SuccessfulJoin_ReconcilesStoredCountFromMembership()
    {
        await using var store = await CreateStore();
        await using (var db = store.Open())
        {
            (await db.Tournaments.FindAsync(1))!.FilledSlots = 2;
            await db.SaveChangesAsync();
        }
        Assert.Equal(201, await store.Join(2));
        Assert.Equal((1, 1, TournamentStatus.Open, 100m, 0), await store.Snapshot());
    }

    [Fact]
    public async Task MissingWallet_RejectsPaidJoinWithoutChanges()
    {
        await using var store = await CreateStore(fee: 25);
        await using (var db = store.Open())
        {
            db.Wallets.Remove(await db.Wallets.SingleAsync(w => w.UserId == 2));
            await db.SaveChangesAsync();
        }
        Assert.Equal(400, await store.Join(2));
        await using var read = store.Open();
        Assert.Empty(await read.TournamentRegistrations.ToListAsync());
        Assert.Empty(await read.Transactions.ToListAsync());
        Assert.Equal(0, (await read.Tournaments.SingleAsync()).FilledSlots);
    }

    [Fact]
    public async Task DeleteAfterJoin_RefundsOnceAndRemovesMembership()
    {
        await using var store = await CreateStore(fee: 25);
        Assert.Equal(201, await store.Join(2));
        await using (var db = store.Open())
            Assert.Equal(200, Code(await Controller(db, 1).Delete(1)));
        await using var read = store.Open();
        Assert.Empty(await read.Tournaments.ToListAsync());
        Assert.Empty(await read.TournamentRegistrations.ToListAsync());
        Assert.Equal(100m, (await read.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
        Assert.Equal(2, await read.Transactions.CountAsync());
        Assert.Equal(1, await read.Transactions.CountAsync(t => t.Type == TransactionType.Refund));
    }

    [Fact]
    public async Task BracketFailure_RollsBackMembershipFreezeAndPartialBracket()
    {
        await using var store = await CreateStore();
        Assert.Equal(201, await store.Join(2));
        Assert.Equal(201, await store.Join(3));
        await using (var db = store.Open())
        {
            await db.Database.ExecuteSqlRawAsync(
                db.Database.IsNpgsql() ? PostgresTestDatabase.FailureTrigger("Tournaments", "UPDATE")
                : "CREATE TRIGGER FailBracket BEFORE UPDATE ON Tournaments BEGIN SELECT RAISE(ABORT, 'injected failure'); END;");
            await Assert.ThrowsAsync<DbUpdateException>(
                () => new BracketService(db).GenerateSingleEliminationBracket(1));
        }
        await using var read = store.Open();
        Assert.Empty(await read.Brackets.ToListAsync());
        Assert.Empty(await read.Matches.ToListAsync());
        Assert.Equal(TournamentStatus.Open, (await read.Tournaments.SingleAsync()).Status);
    }

    [Fact]
    public async Task ConcurrentBracketAndJoin_SeedExactlyTheCommittedMembership()
    {
        await using var store = await CreateStore(fileBacked: true);
        Assert.Equal(201, await store.Join(2));
        Assert.Equal(201, await store.Join(3));
        using var gate = new Barrier(3);
        var join = Task.Run(async () =>
        {
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            return await store.Join(4);
        });
        var bracket = Task.Run(async () =>
        {
            await using var db = store.Open();
            // Mirror the controller's entity tracking before the service takes its lock.
            await db.Tournaments.FindAsync(1);
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            await new BracketService(db).GenerateSingleEliminationBracket(1);
        });
        gate.SignalAndWait(TimeSpan.FromSeconds(20));
        await Task.WhenAll(join, bracket);
        Assert.Contains(await join, new[] { 201, 400 });
        await using var read = store.Open();
        var members = await read.TournamentRegistrations.OrderBy(r => r.UserId).Select(r => r.UserId).ToListAsync();
        var matches = await read.Matches.Where(m => m.Round == 1).ToListAsync();
        var seeded = matches.SelectMany(m => new[] { m.Player1Id, m.Player2Id }).OfType<int>().OrderBy(x => x);
        Assert.Equal(members, seeded);
        var tournament = await read.Tournaments.SingleAsync();
        Assert.Equal(members.Count, tournament.FilledSlots);
        Assert.Equal(TournamentStatus.InProgress, tournament.Status);
    }

    private static int Code(IActionResult result) => Assert.IsAssignableFrom<ObjectResult>(result).StatusCode!.Value;

    private static CreateTournamentDto Dto(int capacity, DateTime? startsAt = null) =>
        new() { Title = "Test tournament", GameTitle = "Valorant", GameTag = "FPS", City = "Islamabad",
            MaxSlots = capacity, StartsAt = startsAt };

    private static TournamentsController Controller(AppDbContext db, int user) => new(db)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.NameIdentifier, user.ToString()) }, "test"))
            }
        }
    };

    private sealed class TestStore : IAsyncDisposable
    {
        private readonly SqliteConnection? keeper;
        private readonly string connectionString;
        private readonly string? file;
        private PostgresTestDatabase? postgres;

        private TestStore(bool fileBacked)
        {
            if (fileBacked)
            {
                file = Path.Combine(Path.GetTempPath(), $"vault-registration-{Guid.NewGuid():N}.db");
                connectionString = $"Data Source={file};Pooling=False;Default Timeout=10";
            }
            else
            {
                keeper = new SqliteConnection("Data Source=:memory:");
                keeper.Open();
                connectionString = "";
            }
        }

        public AppDbContext Open() => postgres?.Open() ?? new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(keeper ?? new SqliteConnection(connectionString), contextOwnsConnection: keeper == null).Options);

        public static async Task<TestStore> Create(decimal fee = 0, int capacity = 4,
            TournamentStatus status = TournamentStatus.Open, string? institution = null, bool fileBacked = false, bool usePostgres = false)
        {
            var store = new TestStore(fileBacked);
            if (usePostgres) store.postgres = await PostgresTestDatabase.Create();
            await using var db = store.Open();
            await db.Database.MigrateAsync();
            for (var id = 1; id <= 6; id++)
                db.Users.Add(new User { UserId = id, Username = $"user{id}", Email = $"user{id}@test.local",
                    Wallet = new Wallet { Balance = 100 } });
            db.Tournaments.Add(new Tournament { TournamentId = 1, OrganizerId = 1, MaxSlots = capacity,
                EntryFee = fee, Status = status, TargetInstitution = institution });
            await db.SaveChangesAsync();
            if (usePostgres) await db.Database.ExecuteSqlRawAsync("""
                SELECT setval(pg_get_serial_sequence('vault_app."Tournaments"', 'TournamentId'), 1);
                SELECT setval(pg_get_serial_sequence('vault_app."Users"', 'UserId'), 6);
                """);
            return store;
        }

        public async Task<int> Join(int user)
        {
            await using var db = Open();
            return Code(await Controller(db, user).Join(1));
        }

        public async Task<(int Registrations, int Filled, TournamentStatus Status, decimal Balance, int Transactions)> Snapshot()
        {
            await using var db = Open();
            var tournament = await db.Tournaments.SingleAsync(t => t.TournamentId == 1);
            return (await db.TournamentRegistrations.CountAsync(), tournament.FilledSlots, tournament.Status,
                (await db.Wallets.SingleAsync(w => w.UserId == 2)).Balance, await db.Transactions.CountAsync());
        }

        public async ValueTask DisposeAsync()
        {
            if (postgres != null) await postgres.DisposeAsync();
            if (keeper != null) await keeper.DisposeAsync();
            if (file != null) File.Delete(file);
        }
    }
}

[Collection("PostgresContracts")]
public sealed class PostgresTournamentRegistrationTests : TournamentRegistrationTests
{
    protected override bool UsePostgres => true;
}
