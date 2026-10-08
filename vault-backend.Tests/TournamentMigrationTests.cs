using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VaultBackend.Data;
using Xunit;

namespace VaultBackend.Tests;

public class TournamentMigrationTests
{
    private const string Previous = "20260429204001_CampusWars";

    [Fact]
    public async Task Upgrade_BackfillsStartAndCounts_PreservesTerminalStates_AndCanDowngrade()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = Create(connection);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        await SeedLegacy(db);
        await db.Database.MigrateAsync();

        var tournaments = await db.Tournaments.OrderBy(t => t.TournamentId).ToListAsync();
        Assert.All(tournaments, t => Assert.Equal(
            new DateTime(2026, 1, 8, 12, 0, 0, DateTimeKind.Utc), t.StartsAt));
        Assert.Equal(new[] { 1, 1, 1 }, tournaments.Select(t => t.FilledSlots));
        Assert.Equal(new[] { Models.TournamentStatus.Open, Models.TournamentStatus.InProgress,
            Models.TournamentStatus.Completed }, tournaments.Select(t => t.Status));
        Assert.False(db.Database.HasPendingModelChanges());

        await db.GetService<IMigrator>().MigrateAsync(Previous);
        await db.Database.MigrateAsync();
        Assert.Equal(3, await db.TournamentRegistrations.CountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidLegacyData_AbortsMigrationWithoutRemovingRegistrations(bool duplicates)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = Create(connection);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        await SeedLegacy(db);
        if (duplicates)
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO TournamentRegistrations (TournamentId, UserId, RegisteredAt, RankAtRegistration)
                VALUES (1, 1, '2026-01-01 12:00:00', 'Gold');
                """);
        else
            await db.Database.ExecuteSqlRawAsync("UPDATE Tournaments SET MaxSlots = 0 WHERE TournamentId = 1;");

        await Assert.ThrowsAsync<SqliteException>(() => db.Database.MigrateAsync());
        Assert.Equal(duplicates ? 4 : 3, await db.TournamentRegistrations.CountAsync());
        Assert.DoesNotContain(await db.Database.GetAppliedMigrationsAsync(),
            migration => migration.EndsWith("_TournamentRegistrationIntegrity"));
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Tournaments') WHERE name = 'StartsAt';";
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    private static AppDbContext Create(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    private static Task SeedLegacy(AppDbContext db) => db.Database.ExecuteSqlRawAsync("""
        INSERT INTO Users (UserId, Username, Email, PasswordHash, GameTag, City, Rank, Role, Bio, CreatedAt,
                           CampusChampionCount, IsInstitutionVerified)
        VALUES (1, 'organizer', 'organizer@test.local', '', '', '', 3, 1, '', '2026-01-01 12:00:00', 0, 0);
        INSERT INTO Tournaments (TournamentId, Title, GameTitle, GameTag, PrizePool, EntryFee, MaxSlots,
                                 FilledSlots, City, Status, Rules, AccentColor, CreatedAt, OrganizerId, IsVerifiedCafe)
        VALUES (1, 'Open', '', '', '0', '0', 4, 99, '', 2, '', '', '2026-01-01 12:00:00', 1, 0),
               (2, 'Playing', '', '', '0', '0', 4, 99, '', 3, '', '', '2026-01-01 12:00:00', 1, 0),
               (3, 'Completed', '', '', '0', '0', 4, 99, '', 4, '', '', '2026-01-01 12:00:00', 1, 0);
        INSERT INTO TournamentRegistrations (TournamentId, UserId, RegisteredAt, RankAtRegistration)
        VALUES (1, 1, '2026-01-01 12:00:00', 'Gold'), (2, 1, '2026-01-01 12:00:00', 'Gold'),
               (3, 1, '2026-01-01 12:00:00', 'Gold');
        """);
}
