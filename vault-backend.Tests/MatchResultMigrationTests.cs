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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upgrade_PreservesResults_BackfillsOnlySafeProvenance_AndGuardsHistoricalSettlement(bool mismatchedSlot)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261007225451_TournamentRegistrationIntegrity");
        await db.Database.ExecuteSqlRawAsync("""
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
            await db.Database.ExecuteSqlRawAsync("UPDATE Matches SET Player1Id = 1 WHERE MatchId = 3;");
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
        await using (var command = connection.CreateCommand())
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
        await migrator.MigrateAsync("20261007225451_TournamentRegistrationIntegrity");
        await db.Database.MigrateAsync();
        Assert.Single(await db.TournamentSettlements.ToListAsync());
        Assert.Equal(3, await db.Matches.CountAsync());
    }
}
