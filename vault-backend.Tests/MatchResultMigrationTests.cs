using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VaultBackend.Data;
using VaultBackend.Models;
using Xunit;

namespace VaultBackend.Tests;

public class MatchResultMigrationTests
{
    protected virtual bool UsePostgres => false;
    private static Task<int> ExecuteSql(AppDbContext db, string sql)
    {
        if (db.Database.IsNpgsql())
        {
            sql = sql.Replace("CURRENT_TIMESTAMP, 0, 0)", "CURRENT_TIMESTAMP, 0, false)")
                .Replace("CURRENT_TIMESTAMP, 1, 0, CURRENT_TIMESTAMP", "CURRENT_TIMESTAMP, 1, false, CURRENT_TIMESTAMP")
                .Replace("CURRENT_TIMESTAMP, 1)", "CURRENT_TIMESTAMP, true)");
            sql = PostgresTestDatabase.QuoteSql(sql);
        }
        return db.Database.ExecuteSqlRawAsync(sql);
    }
    // Independent review reproduction P1-3. Exercise both a direct legacy upgrade
    // and databases on the already-shipped integrity migration.
    [Theory]
    [InlineData("valid-fresh", true)]
    [InlineData("valid-upgraded", true)]
    [InlineData("missing-player", false)]
    [InlineData("same-player", false)]
    [InlineData("unfinished-feeder", false)]
    [InlineData("missing-winner", false)]
    [InlineData("wrong-winner", false)]
    [InlineData("contradictory-score", false)]
    [InlineData("missing-score", false)]
    [InlineData("tied-score", false)]
    [InlineData("valid-bye", true)]
    [InlineData("wrong-source", false)]
    [InlineData("missing-source", false)]
    [InlineData("wrong-round", false)]
    [InlineData("wrong-number", false)]
    [InlineData("duplicate-feeder", false)]
    [InlineData("missing-feeder-link", false)]
    [InlineData("open-dispute", false)]
    [InlineData("reviewing-dispute", false)]
    [InlineData("target-dispute-history", false)]
    [InlineData("proposal", false)]
    [InlineData("scores", false)]
    [InlineData("confirmation", false)]
    [InlineData("settled", false)]
    [InlineData("extra-bracket", false)]
    [InlineData("foreign-feeder", false)]
    public async Task LegacyFinal_ActivatesOnlyUnambiguousCompletedBracket(string state, bool activates)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var postgres = UsePostgres ? await PostgresTestDatabase.Create(migrate: false) : null;
        await using var db = postgres?.Open() ?? new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(UsePostgres ? "20261008231309_InitialPostgres" : "20261007225451_TournamentRegistrationIntegrity");
        await ExecuteSql(db, """
            INSERT INTO Users (UserId, Username, Email, PasswordHash, GameTag, City, Rank, Role, Bio, CreatedAt,
                               CampusChampionCount, IsInstitutionVerified)
            VALUES (1, 'owner', 'owner@test', '', '', '', 3, 1, '', CURRENT_TIMESTAMP, 0, 0),
                   (2, 'p2', 'p2@test', '', '', '', 3, 0, '', CURRENT_TIMESTAMP, 0, 0),
                   (3, 'p3', 'p3@test', '', '', '', 3, 0, '', CURRENT_TIMESTAMP, 0, 0),
                   (4, 'p4', 'p4@test', '', '', '', 3, 0, '', CURRENT_TIMESTAMP, 0, 0),
                   (5, 'p5', 'p5@test', '', '', '', 3, 0, '', CURRENT_TIMESTAMP, 0, 0);
            INSERT INTO Tournaments (TournamentId, Title, GameTitle, GameTag, PrizePool, EntryFee, MaxSlots, FilledSlots,
                                     City, Status, Rules, AccentColor, CreatedAt, OrganizerId, IsVerifiedCafe, StartsAt)
            VALUES (1, 'Legacy', '', '', '50', '0', 4, 4, '', 3, '', '', CURRENT_TIMESTAMP, 1, 0, CURRENT_TIMESTAMP);
            INSERT INTO Brackets (BracketId, TournamentId, TotalRounds, CreatedAt)
            VALUES (1, 1, 2, CURRENT_TIMESTAMP);
            INSERT INTO Matches (MatchId, BracketId, Round, MatchNumber, Player1Id, Player2Id, WinnerId, Player1Score, Player2Score, Status, NextMatchId)
            VALUES (3, 1, 2, 1, 2, 4, NULL, NULL, NULL, 0, NULL),
                   (1, 1, 1, 1, 2, 3, 2, 3, 1, 2, 3),
                   (2, 1, 1, 2, 4, 5, 4, 3, 1, 2, 3);
            """);
        if (state != "valid-fresh")
            await migrator.MigrateAsync(UsePostgres ? "20261011220437_PostgresMatchIntegrity" : "20261008230525_MatchResultIntegrity");
        var sql = state switch
        {
            "missing-player" => "UPDATE Matches SET Player2Id = NULL WHERE MatchId = 3",
            "same-player" => "UPDATE Matches SET Player2Id = 2 WHERE MatchId = 3",
            "unfinished-feeder" => "UPDATE Matches SET Status = 1 WHERE MatchId = 2",
            "missing-winner" => "UPDATE Matches SET WinnerId = NULL WHERE MatchId = 2",
            "wrong-winner" => "UPDATE Matches SET WinnerId = 3 WHERE MatchId = 2",
            "contradictory-score" => "UPDATE Matches SET Player1Score = 0 WHERE MatchId = 2",
            "missing-score" => "UPDATE Matches SET Player2Score = NULL WHERE MatchId = 2",
            "tied-score" => "UPDATE Matches SET Player2Score = 3 WHERE MatchId = 2",
            "valid-bye" => "UPDATE Matches SET Player2Id = NULL, Player1Score = NULL, Player2Score = NULL WHERE MatchId = 2",
            "wrong-source" => "UPDATE Matches SET Player2SourceMatchId = 1 WHERE MatchId = 3",
            "missing-source" => "UPDATE Matches SET Player1SourceMatchId = NULL WHERE MatchId = 3",
            "wrong-round" => "UPDATE Matches SET Round = 3 WHERE MatchId = 2",
            "wrong-number" => "UPDATE Matches SET MatchNumber = 4 WHERE MatchId = 2",
            "duplicate-feeder" => "INSERT INTO Matches (BracketId, Round, MatchNumber, Status, NextMatchId) VALUES (1, 1, 1, 2, 3)",
            "missing-feeder-link" => "UPDATE Matches SET NextMatchId = NULL WHERE MatchId = 2",
            "open-dispute" => "INSERT INTO Disputes (MatchId, FiledByUserId, Reason, Status, CreatedAt) VALUES (1, 2, 'Legacy dispute', 0, CURRENT_TIMESTAMP)",
            "reviewing-dispute" => "INSERT INTO Disputes (MatchId, FiledByUserId, Reason, Status, CreatedAt) VALUES (2, 4, 'Legacy dispute', 1, CURRENT_TIMESTAMP)",
            "target-dispute-history" => "INSERT INTO Disputes (MatchId, FiledByUserId, Reason, Status, CreatedAt) VALUES (3, 2, 'Adjudicated', 2, CURRENT_TIMESTAMP)",
            "proposal" => "UPDATE Matches SET ProposalId = '00000000-0000-0000-0000-000000000001' WHERE MatchId = 3",
            "scores" => "UPDATE Matches SET Player1Score = 3 WHERE MatchId = 3",
            "confirmation" => "UPDATE Matches SET ConfirmedByUserId = 4 WHERE MatchId = 3",
            "settled" => "INSERT INTO TournamentSettlements (TournamentId, SettledAt, IsLegacy) VALUES (1, CURRENT_TIMESTAMP, 1)",
            "extra-bracket" => "INSERT INTO Brackets (BracketId, TournamentId, TotalRounds, CreatedAt) VALUES (2, 1, 1, CURRENT_TIMESTAMP)",
            "foreign-feeder" => """
                INSERT INTO Tournaments (TournamentId, Title, GameTitle, GameTag, PrizePool, EntryFee, MaxSlots, FilledSlots,
                                         City, Status, Rules, AccentColor, CreatedAt, OrganizerId, IsVerifiedCafe, StartsAt)
                SELECT 2, 'Foreign', GameTitle, GameTag, PrizePool, EntryFee, MaxSlots, FilledSlots,
                       City, Status, Rules, AccentColor, CreatedAt, OrganizerId, IsVerifiedCafe, StartsAt
                FROM Tournaments WHERE TournamentId = 1;
                INSERT INTO Brackets (BracketId, TournamentId, TotalRounds, CreatedAt) VALUES (2, 2, 1, CURRENT_TIMESTAMP);
                INSERT INTO Matches (BracketId, Round, MatchNumber, Status, NextMatchId) VALUES (2, 1, 1, 2, 3);
                """,
            _ => "SELECT 1"
        };
        if (UsePostgres) await db.Database.ExecuteSqlRawAsync("""
            SELECT setval(pg_get_serial_sequence('vault_app."Matches"', 'MatchId'), 3);
            """);
        await ExecuteSql(db, sql);
        await db.Database.MigrateAsync();
        var matches = await db.Matches.AsNoTracking().OrderBy(m => m.MatchId).ToListAsync();
        var target = matches.Single(m => m.MatchId == 3);
        Assert.Equal(activates ? MatchStatus.InProgress : MatchStatus.Pending, target.Status);
        Assert.Null(target.WinnerId);
        Assert.Null(target.FinalizedAt);
        Assert.Null(target.ProposedPlayer1Score);
        Assert.Null(target.ProposedPlayer2Score);
        Assert.Null(target.ConfirmedAt);
        Assert.Equal(state == "confirmation" ? 4 : (int?)null, target.ConfirmedByUserId);
        Assert.Equal(state == "scores" ? 3 : (int?)null, target.Player1Score);
        Assert.Null(target.Player2Score);
        Assert.Equal(3, matches.Single(m => m.MatchId == 1).Player1Score);
        Assert.Equal(1, matches.Single(m => m.MatchId == 1).Player2Score);
        Assert.Empty(await db.Transactions.ToListAsync());
        Assert.Equal(state == "settled" ? 1 : 0, await db.TournamentSettlements.CountAsync());
        Assert.All(await db.Users.ToListAsync(), user => Assert.Equal(0, user.CampusChampionCount));
        Assert.False(db.Database.HasPendingModelChanges());
        // Running migrations again must not change any persisted match data.
        var snapshot = System.Text.Json.JsonSerializer.Serialize(matches);
        await db.Database.MigrateAsync();
        Assert.Equal(snapshot, System.Text.Json.JsonSerializer.Serialize(
            await db.Matches.AsNoTracking().OrderBy(m => m.MatchId).ToListAsync()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upgrade_PreservesResults_BackfillsOnlySafeProvenance_AndGuardsHistoricalSettlement(bool mismatchedSlot)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var postgres = UsePostgres ? await PostgresTestDatabase.Create(migrate: false) : null;
        await using var db = postgres?.Open() ?? new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(UsePostgres ? "20261008231309_InitialPostgres" : "20261007225451_TournamentRegistrationIntegrity");
        await ExecuteSql(db, """
            INSERT INTO Users (UserId, Username, Email, PasswordHash, GameTag, City, Rank, Role, Bio, CreatedAt,
                               CampusChampionCount, IsInstitutionVerified)
            VALUES (1, 'owner', 'owner@test', '', '', '', 3, 1, '', CURRENT_TIMESTAMP, 0, 0),
                   (2, 'player', 'player@test', '', '', '', 3, 0, '', CURRENT_TIMESTAMP, 0, 0),
                   (3, 'other', 'other@test', '', '', '', 3, 0, '', CURRENT_TIMESTAMP, 0, 0);
            INSERT INTO Tournaments (TournamentId, Title, GameTitle, GameTag, PrizePool, EntryFee, MaxSlots, FilledSlots,
                                     City, Status, Rules, AccentColor, CreatedAt, OrganizerId, IsVerifiedCafe, StartsAt)
            VALUES (1, 'Finished', '', '', '50', '0', 4, 0, '', 4, '', '', CURRENT_TIMESTAMP, 1, 0, CURRENT_TIMESTAMP),
                   (2, 'Playing', '', '', '50', '0', 4, 0, '', 3, '', '', CURRENT_TIMESTAMP, 1, 0, CURRENT_TIMESTAMP);
            INSERT INTO Brackets (BracketId, TournamentId, TotalRounds, CreatedAt)
            VALUES (1, 1, 1, CURRENT_TIMESTAMP), (2, 2, 2, CURRENT_TIMESTAMP);
            INSERT INTO Matches (MatchId, BracketId, Round, MatchNumber, Player1Id, Player2Id, WinnerId, Player1Score, Player2Score, Status, NextMatchId)
            VALUES (1, 1, 1, 1, 2, 3, 2, 3, 1, 2, NULL),
                   (3, 2, 2, 1, 2, NULL, NULL, NULL, NULL, 0, NULL),
                   (2, 2, 1, 1, 2, 3, 2, 3, 1, 3, 3);
            """);
        if (mismatchedSlot)
            await ExecuteSql(db, "UPDATE Matches SET Player1Id = 1 WHERE MatchId = 3;");
        await db.Database.MigrateAsync();

        var settlement = await db.TournamentSettlements.SingleAsync();
        Assert.Equal(1, settlement.TournamentId);
        Assert.True(settlement.IsLegacy);
        Assert.Null(settlement.Amount);
        Assert.Null(settlement.WinnerId);
        Assert.Null(settlement.TransactionId);
        Assert.Empty(await db.Transactions.ToListAsync());
        var target = await db.Matches.SingleAsync(m => m.MatchId == 3);
        Assert.Equal(mismatchedSlot ? null : (int?)2, target.Player1SourceMatchId);
        Assert.Equal(MatchStatus.Disputed, (await db.Matches.SingleAsync(m => m.MatchId == 2)).Status);
        Assert.Equal(MatchStatus.Completed, (await db.Matches.SingleAsync(m => m.MatchId == 1)).Status);
        Assert.Equal(3, (await db.Matches.SingleAsync(m => m.MatchId == 1)).Player1Score);
        Assert.False(db.Database.HasPendingModelChanges());
        if (!UsePostgres) await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.False(await reader.ReadAsync());
        }
        // The durable database key itself rejects a second marker.
        db.ChangeTracker.Clear();
        db.TournamentSettlements.Add(new() { TournamentId = 1, SettledAt = DateTime.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        await migrator.MigrateAsync(UsePostgres ? "20261008231309_InitialPostgres" : "20261007225451_TournamentRegistrationIntegrity");
        await db.Database.MigrateAsync();
        Assert.Single(await db.TournamentSettlements.ToListAsync());
        Assert.Equal(3, await db.Matches.CountAsync());
    }
}

[Collection("PostgresContracts")]
public sealed class PostgresMatchResultMigrationTests : MatchResultMigrationTests
{
    protected override bool UsePostgres => true;
}
