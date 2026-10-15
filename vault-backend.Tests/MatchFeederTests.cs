using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VaultBackend.Controllers;
using VaultBackend.Data;
using VaultBackend.DTOs;
using VaultBackend.Models;
using VaultBackend.Services;
using Xunit;

namespace VaultBackend.Tests;

public partial class MatchResultTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MissingFeeder_PopulatedFinalCannotCommitResultOrPrize(int feederId)
    {
        await using var store = await CreateStore();
        var semi = await store.Report();
        await store.Confirm(3, semi.ProposalId!.Value);
        await store.CompleteOtherSemi();
        var final = await store.Report(2, 3, 1, 3);
        await using var db = store.Open();
        var feeder = await db.Matches.SingleAsync(m => m.MatchId == feederId);
        feeder.NextMatchId = null;
        await db.SaveChangesAsync();
        var before = await DatabaseSnapshot(db);
        var error = await Record.ExceptionAsync(() => store.Confirm(4, final.ProposalId!.Value, 3));
        // Check the exploit's financial effect even when vulnerable code returns success.
        Assert.Empty(await db.TournamentSettlements.AsNoTracking().ToListAsync());
        Assert.Empty(await db.Transactions.AsNoTracking().ToListAsync());
        Assert.Null((await store.Match(3)).WinnerId);
        Assert.Equal(before, await DatabaseSnapshot(db));
        Assert.Equal(409, Assert.IsType<MatchResultException>(error).StatusCode);
    }

    public static IEnumerable<object[]> FeederCorruptions()
    {
        foreach (var corruption in new[] { "missing-first-link", "missing-second-link", "both-links",
            "wrong-link", "missing-row", "duplicate-coordinate", "duplicate-incoming", "foreign", "foreign-incoming",
            "wrong-round", "wrong-number", "missing-source", "duplicate-source", "swapped-sources",
            "wrong-occupant", "wrong-winner", "missing-score", "tied-score", "negative-score",
            "contradictory-score", "unfinished", "fake-bye", "opening-source", "opening-incoming" })
        foreach (var entry in new[] { "report", "conflicting-report", "confirm", "reject", "file", "resolve-owner", "resolve-admin" })
            yield return new object[] { corruption, entry };
    }

    // Reproduction: the final is fully populated (and normally already proposed)
    // before provenance is corrupted. Exercise the public controller entry points.
    [Theory]
    [MemberData(nameof(FeederCorruptions))]
    public async Task CorruptExpectedFeeders_AllEndpointsConflictWithoutAnyWrites(string corruption, string entry)
    {
        await using var store = await CreateStore();
        var semi = await store.Report();
        await store.Confirm(3, semi.ProposalId!.Value);
        await store.CompleteOtherSemi();
        MatchResultOutcome? proposal = null;
        int? disputeId = null;
        if (entry != "report") proposal = await store.Report(2, 3, 1, 3);
        await using var db = store.Open();
        var service = store.Service(db);
        if (entry.StartsWith("resolve"))
            disputeId = (await service.Reject(3, 4,
                new() { ProposalId = proposal!.ProposalId!.Value, Reason = "Review this result" })).DisputeId;

        // Existing money/audit from an unrelated settled tournament must survive,
        // as must all wallets, campus counts, proposals and dispute audit records.
        db.Tournaments.Add(new Tournament { TournamentId = 2, OrganizerId = 1,
            Title = "Already settled", Status = TournamentStatus.Completed, MaxSlots = 2 });
        await db.SaveChangesAsync();
        var wallet = await db.Wallets.SingleAsync(w => w.UserId == 6);
        wallet.Balance = 123;
        db.TournamentSettlements.Add(new() { TournamentId = 2, WinnerId = 6, Amount = 23,
            Transaction = new Transaction { WalletId = wallet.WalletId, Amount = 23,
                Type = TransactionType.PrizePayout, Description = "Existing payout" }, SettledAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        await CorruptFeeder(db, corruption);
        var before = await DatabaseSnapshot(db);
        var notifications = store.Hub.Events.Count;
        var corruptedFinal = await store.Match(3);
        var actor = entry == "report" ? corruptedFinal.Player1Id!.Value : corruptedFinal.Player2Id!.Value;
        var matches = new MatchController(db, service) { ControllerContext = Context(actor, "Player") };
        var disputes = new DisputeController(db, service)
        {
            ControllerContext = Context(entry == "resolve-admin" ? 6 : entry == "resolve-owner" ? 1 : actor,
                entry == "resolve-admin" ? "Admin" : entry == "resolve-owner" ? "Organizer" : "Player")
        };
        IActionResult result = entry switch
        {
            "report" => await matches.ReportScore(3, new() { Player1Score = 3, Player2Score = 1 }),
            "conflicting-report" => await matches.ReportScore(3, new() { Player1Score = 1, Player2Score = 3 }),
            "confirm" => await matches.Confirm(3, new() { ProposalId = proposal!.ProposalId!.Value }),
            "reject" => await matches.Reject(3, new() { ProposalId = proposal!.ProposalId!.Value, Reason = "Incorrect result" }),
            "file" => await disputes.FileDispute(new() { MatchId = 3, Reason = "Incorrect result" }),
            _ => await disputes.ResolveDispute(disputeId!.Value, new() { WinnerId = 2,
                Player1Score = 3, Player2Score = 1, Resolution = "Evidence reviewed" })
        };
        Assert.Equal(409, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal(before, await DatabaseSnapshot(db));
        Assert.Equal(notifications, store.Hub.Events.Count);
        Assert.False(await db.TournamentSettlements.AnyAsync(s => s.TournamentId == 1));
    }

    private static async Task CorruptFeeder(AppDbContext db, string corruption)
    {
        var sql = corruption switch
        {
            "missing-first-link" => "UPDATE Matches SET NextMatchId = NULL WHERE MatchId = 1",
            "missing-second-link" => "UPDATE Matches SET NextMatchId = NULL WHERE MatchId = 2",
            "both-links" => "UPDATE Matches SET NextMatchId = NULL WHERE Round = 1",
            "wrong-link" => "UPDATE Matches SET NextMatchId = 1 WHERE MatchId = 2",
            "missing-row" => "UPDATE Matches SET Player2SourceMatchId = NULL WHERE MatchId = 3; DELETE FROM Matches WHERE MatchId = 2",
            "duplicate-coordinate" => "INSERT INTO Matches (BracketId, Round, MatchNumber, Status) VALUES (1, 1, 2, 2)",
            "duplicate-incoming" => "INSERT INTO Matches (BracketId, Round, MatchNumber, Status, NextMatchId) VALUES (1, 1, 2, 2, 3)",
            "foreign" => "INSERT INTO Brackets (BracketId, TournamentId, TotalRounds, CreatedAt) VALUES (2, 2, 1, CURRENT_TIMESTAMP); UPDATE Matches SET BracketId = 2 WHERE MatchId = 2",
            "foreign-incoming" => "INSERT INTO Brackets (BracketId, TournamentId, TotalRounds, CreatedAt) VALUES (2, 2, 1, CURRENT_TIMESTAMP); INSERT INTO Matches (BracketId, Round, MatchNumber, Status, NextMatchId) VALUES (2, 1, 1, 2, 3)",
            "wrong-round" => "UPDATE Matches SET Round = 2 WHERE MatchId = 2",
            "wrong-number" => "UPDATE Matches SET MatchNumber = 4 WHERE MatchId = 2",
            "missing-source" => "UPDATE Matches SET Player1SourceMatchId = NULL WHERE MatchId = 3",
            "duplicate-source" => "UPDATE Matches SET Player2SourceMatchId = 1 WHERE MatchId = 3",
            "swapped-sources" => "UPDATE Matches SET Player1SourceMatchId = 2, Player2SourceMatchId = 1 WHERE MatchId = 3",
            "wrong-occupant" => "UPDATE Matches SET Player2Id = 3 WHERE MatchId = 3",
            "wrong-winner" => "UPDATE Matches SET WinnerId = 6 WHERE MatchId = 2; UPDATE Matches SET Player2Id = 6 WHERE MatchId = 3",
            "missing-score" => "UPDATE Matches SET Player2Score = NULL WHERE MatchId = 2",
            "tied-score" => "UPDATE Matches SET Player2Score = 3 WHERE MatchId = 2",
            "negative-score" => "UPDATE Matches SET Player2Score = -1 WHERE MatchId = 2",
            "contradictory-score" => "UPDATE Matches SET Player2Score = 4 WHERE MatchId = 2",
            "unfinished" => "UPDATE Matches SET Status = 1 WHERE MatchId = 2",
            "fake-bye" => "UPDATE Matches SET Player2Id = NULL WHERE MatchId = 2",
            "opening-source" => "UPDATE Matches SET Player1SourceMatchId = 2 WHERE MatchId = 1",
            "opening-incoming" => "INSERT INTO Matches (BracketId, Round, MatchNumber, Status, NextMatchId) VALUES (1, 0, 1, 2, 1)",
            _ => throw new ArgumentException(corruption)
        };
        await db.Database.ExecuteSqlRawAsync(db.Database.IsNpgsql() ? PostgresTestDatabase.QuoteSql(sql) : sql);
    }

    private static async Task<string> DatabaseSnapshot(AppDbContext db)
    {
        // Read every persisted column, including timestamps and audit attribution.
        var rows = new List<object>();
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        foreach (var table in new[] { "Matches", "Brackets", "Tournaments", "Disputes",
            "Wallets", "Transactions", "TournamentSettlements", "Users" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = db.Database.IsNpgsql()
                ? $"SELECT * FROM vault_app.\"{table}\" ORDER BY 1"
                : $"SELECT * FROM {table} ORDER BY 1";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(new { table, values });
            }
        }
        return JsonSerializer.Serialize(rows);
    }

    [Theory]
    [InlineData(8, 1, false)]
    [InlineData(8, 2, false)]
    [InlineData(5, 1, true)]
    [InlineData(5, 2, false)]
    public async Task PopulatedDeepFinal_CorruptAncestorIncludingBye_CannotReportConfirmOrSettle(
        int players, int corruptRound, bool corruptBye)
    {
        await using var store = new Store(false);
        if (UsePostgres) store.postgres = await PostgresTestDatabase.Create();
        await using var db = store.Open();
        await db.Database.MigrateAsync();
        for (var id = 1; id <= players; id++)
            db.Users.Add(new User { UserId = id, Username = $"deep{id}", Email = $"deep{id}@test",
                Wallet = new Wallet { Balance = 100 } });
        db.Tournaments.Add(new Tournament { TournamentId = 1, OrganizerId = 1, MaxSlots = players, PrizePool = 50 });
        await db.SaveChangesAsync();
        for (var id = 1; id <= players; id++)
            db.TournamentRegistrations.Add(new() { TournamentId = 1, UserId = id });
        await db.SaveChangesAsync();
        await new BracketService(db).GenerateSingleEliminationBracket(1);
        var service = store.Service(db);
        var matches = await db.Matches.AsNoTracking().OrderBy(m => m.Round).ThenBy(m => m.MatchNumber).ToListAsync();
        foreach (var item in matches.Where(m => m.Round < 3))
        {
            var current = await db.Matches.AsNoTracking().SingleAsync(m => m.MatchId == item.MatchId);
            if (current.Status == MatchStatus.Completed) continue;
            var proposal = await service.Report(current.MatchId, current.Player1Id!.Value,
                new() { Player1Score = 3, Player2Score = 1 });
            await service.Confirm(current.MatchId, current.Player2Id!.Value, proposal.ProposalId!.Value);
        }
        var final = await db.Matches.AsNoTracking().SingleAsync(m => m.Round == 3);
        var pending = await service.Report(final.MatchId, final.Player1Id!.Value,
            new() { Player1Score = 3, Player2Score = 1 });
        db.ChangeTracker.Clear();
        var ancestor = await db.Matches.Where(m => m.Round == corruptRound &&
            (!corruptBye || m.Player1Id == null || m.Player2Id == null)).FirstAsync();
        ancestor.NextMatchId = null;
        await db.SaveChangesAsync();
        var before = await DatabaseSnapshot(db);
        await Error(409, () => service.Report(final.MatchId, final.Player1Id!.Value,
            new() { Player1Score = 3, Player2Score = 1 }));
        await Error(409, () => service.Confirm(final.MatchId, final.Player2Id!.Value, pending.ProposalId!.Value));
        Assert.Equal(before, await DatabaseSnapshot(db));
        Assert.Empty(await db.TournamentSettlements.ToListAsync());
        Assert.Empty(await db.Transactions.ToListAsync());
    }
}
