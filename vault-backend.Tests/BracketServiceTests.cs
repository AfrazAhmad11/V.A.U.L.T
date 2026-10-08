using Xunit;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VaultBackend.Data;
using VaultBackend.Models;
using VaultBackend.Services;

namespace VaultBackend.Tests;

public class BracketServiceTests
{
    [Fact]
    public async Task EightPlayers_UsesCompetitiveSeedPlacement()
    {
        await using var db = CreateDb();
        var (tournament, players) = await SeedTournamentAsync(
            db,
            PlayerRank.Radiant,
            PlayerRank.Immortal,
            PlayerRank.Ascendant,
            PlayerRank.Diamond,
            PlayerRank.Platinum,
            PlayerRank.Gold,
            PlayerRank.Silver,
            PlayerRank.Bronze);

        var service = new BracketService(db);
        await service.GenerateSingleEliminationBracket(tournament.TournamentId);

        var matches = await db.Matches
            .Where(m => m.Bracket.TournamentId == tournament.TournamentId && m.Round == 1)
            .OrderBy(m => m.MatchNumber)
            .ToListAsync();

        Assert.Equal(4, matches.Count);

        var expectedSeedPairs = new[]
        {
            (1, 8),
            (4, 5),
            (2, 7),
            (3, 6)
        };

        for (var i = 0; i < expectedSeedPairs.Length; i++)
        {
            var (seed1, seed2) = expectedSeedPairs[i];
            Assert.Equal(players[seed1 - 1].UserId, matches[i].Player1Id);
            Assert.Equal(players[seed2 - 1].UserId, matches[i].Player2Id);
            Assert.Equal(MatchStatus.InProgress, matches[i].Status);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task NonPowerOfTwoFields_NeverCreateEmptyOpeningMatch(int playerCount)
    {
        await using var db = CreateDb();
        var ranks = new[]
        {
            PlayerRank.Radiant,
            PlayerRank.Immortal,
            PlayerRank.Ascendant,
            PlayerRank.Diamond,
            PlayerRank.Platinum,
            PlayerRank.Gold,
            PlayerRank.Silver
        }.Take(playerCount).ToArray();

        var (tournament, _) = await SeedTournamentAsync(db, ranks);

        var service = new BracketService(db);
        await service.GenerateSingleEliminationBracket(tournament.TournamentId);

        var firstRound = await db.Matches
            .Where(m => m.Bracket.TournamentId == tournament.TournamentId && m.Round == 1)
            .ToListAsync();

        Assert.NotEmpty(firstRound);
        Assert.DoesNotContain(firstRound, m => m.Player1Id == null && m.Player2Id == null);
    }

    [Fact]
    public async Task SixPlayers_AwardsByesToTopTwoSeeds()
    {
        await using var db = CreateDb();
        var (tournament, players) = await SeedTournamentAsync(
            db,
            PlayerRank.Radiant,
            PlayerRank.Immortal,
            PlayerRank.Ascendant,
            PlayerRank.Diamond,
            PlayerRank.Platinum,
            PlayerRank.Gold);

        var service = new BracketService(db);
        await service.GenerateSingleEliminationBracket(tournament.TournamentId);

        var completedByes = await db.Matches
            .Where(m => m.Bracket.TournamentId == tournament.TournamentId &&
                        m.Round == 1 &&
                        m.Status == MatchStatus.Completed)
            .ToListAsync();

        Assert.Equal(2, completedByes.Count);

        var byeWinners = completedByes
            .Select(m => m.WinnerId)
            .OfType<int>()
            .ToHashSet();

        Assert.Contains(players[0].UserId, byeWinners);
        Assert.Contains(players[1].UserId, byeWinners);
    }

    [Fact]
    public async Task GeneratingBracketTwice_IsRejected()
    {
        await using var db = CreateDb();
        var (tournament, _) = await SeedTournamentAsync(
            db,
            PlayerRank.Radiant,
            PlayerRank.Immortal);

        var service = new BracketService(db);
        await service.GenerateSingleEliminationBracket(tournament.TournamentId);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.GenerateSingleEliminationBracket(tournament.TournamentId));

        Assert.Contains("already generated", error.Message);
    }

    private static AppDbContext CreateDb()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection, contextOwnsConnection: true)
            .Options;

        var db = new AppDbContext(options);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task<(Tournament Tournament, List<User> Players)> SeedTournamentAsync(
        AppDbContext db,
        params PlayerRank[] ranks)
    {
        var organizer = new User
        {
            Username = "organizer",
            Email = "organizer@test.local",
            PasswordHash = "test",
            GameTag = "ORG",
            City = "Islamabad",
            Role = UserRole.Organizer,
            Rank = PlayerRank.Radiant
        };

        db.Users.Add(organizer);
        await db.SaveChangesAsync();

        var tournament = new Tournament
        {
            Title = "Bracket Test",
            GameTitle = "Valorant",
            GameTag = "FPS",
            City = "Islamabad",
            MaxSlots = Math.Max(2, ranks.Length),
            OrganizerId = organizer.UserId,
            Status = TournamentStatus.Open
        };

        db.Tournaments.Add(tournament);
        await db.SaveChangesAsync();

        var players = new List<User>();

        for (var i = 0; i < ranks.Length; i++)
        {
            var player = new User
            {
                Username = $"player-{i + 1}",
                Email = $"player-{i + 1}@test.local",
                PasswordHash = "test",
                GameTag = $"P{i + 1}",
                City = "Islamabad",
                Rank = ranks[i]
            };

            db.Users.Add(player);
            players.Add(player);
        }

        await db.SaveChangesAsync();

        for (var i = 0; i < players.Count; i++)
        {
            db.TournamentRegistrations.Add(new TournamentRegistration
            {
                TournamentId = tournament.TournamentId,
                UserId = players[i].UserId,
                RankAtRegistration = players[i].Rank.ToString(),
                RegisteredAt = DateTime.UtcNow.AddSeconds(i)
            });
        }

        await db.SaveChangesAsync();

        return (tournament, players);
    }
}
