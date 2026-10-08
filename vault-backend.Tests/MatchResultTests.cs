using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Claims;
using VaultBackend.Controllers;
using VaultBackend.Data;
using VaultBackend.DTOs;
using VaultBackend.Hubs;
using VaultBackend.Models;
using VaultBackend.Services;
using Xunit;

namespace VaultBackend.Tests;

public class MatchResultTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task EitherParticipant_ProposesWithoutAdvancementOrPayment(int reporter)
    {
        await using var store = await Store.Create();
        var outcome = await store.Report(reporter);
        Assert.Equal("AwaitingConfirmation", outcome.Status);
        await using var db = store.Open();
        var match = await db.Matches.SingleAsync(m => m.MatchId == 1);
        Assert.Equal(reporter, match.ReportedByUserId);
        Assert.Equal(3, match.ProposedPlayer1Score);
        Assert.Equal(1, match.ProposedPlayer2Score);
        Assert.NotNull(match.SubmittedAt);
        Assert.NotNull(match.ProposalId);
        Assert.Null(match.WinnerId);
        Assert.Null(match.Player1Score);
        Assert.Null((await db.Matches.SingleAsync(m => m.MatchId == 3)).Player1Id);
        Assert.Empty(await db.TournamentSettlements.ToListAsync());
        Assert.Empty(await db.Transactions.ToListAsync());
    }

    [Theory]
    [InlineData(2, 403)]
    [InlineData(6, 403)]
    public async Task ReporterAndUnrelatedUser_CannotConfirm(int actor, int status)
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await Error(status, () => store.Confirm(actor, report.ProposalId!.Value));
        Assert.Equal(MatchStatus.AwaitingConfirmation, (await store.Match()).Status);
    }

    [Fact]
    public async Task UnrelatedPlayer_CannotReport()
    {
        await using var store = await Store.Create();
        await Error(403, () => store.Report(6));
        Assert.Equal(MatchStatus.InProgress, (await store.Match()).Status);
    }

    [Theory]
    [InlineData(-1, 2)]
    [InlineData(2, -1)]
    [InlineData(2, 2)]
    public async Task InvalidScores_AreRejected(int score1, int score2)
    {
        await using var store = await Store.Create();
        await Error(400, () => store.Report(2, score1, score2));
        Assert.Null((await store.Match()).ProposalId);
    }

    [Theory]
    [InlineData(3, 1, 2)]
    [InlineData(1, 3, 3)]
    public async Task OpponentConfirms_FinalizesCorrectWinner_AdvancesExactlyOnce(int score1, int score2, int winner)
    {
        await using var store = await Store.Create();
        var report = await store.Report(2, score1, score2);
        var outcome = await store.Confirm(3, report.ProposalId!.Value);
        var repeated = await store.Confirm(3, report.ProposalId.Value);
        Assert.Equal(outcome, repeated);
        var match = await store.Match();
        Assert.Equal(MatchStatus.Completed, match.Status);
        Assert.Equal(winner, match.WinnerId);
        Assert.Equal(score1, match.Player1Score);
        Assert.Equal(score2, match.Player2Score);
        Assert.Equal(3, match.ConfirmedByUserId);
        Assert.NotNull(match.FinalizedAt);
        var next = await store.Match(3);
        Assert.Equal(winner, next.Player1Id);
        Assert.Null(next.Player2Id);
        Assert.Equal(2, store.Hub.Events.Count); // report and first confirmation only
    }

    [Fact]
    public async Task IdenticalReportRetry_PreservesProposalAndDoesNotNotifyAgain()
    {
        await using var store = await Store.Create();
        var first = await store.Report();
        var before = await store.Match();
        Assert.Equal(first, await store.Report());
        Assert.Equal(before.SubmittedAt, (await store.Match()).SubmittedAt);
        Assert.Single(store.Hub.Events);
        await Error(409, () => store.Report(2, 1, 3));
        await Error(409, () => store.Report(3));
    }

    [Fact]
    public async Task ConflictingOpponentReport_FreezesMatchAndRecordsConflict()
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        var conflict = await store.Report(3, 1, 3);
        Assert.Equal("Disputed", conflict.Status);
        await Error(409, () => store.Confirm(3, report.ProposalId!.Value));
        await Error(409, () => store.Report());
        await using var db = store.Open();
        var dispute = await db.Disputes.SingleAsync();
        Assert.Equal(3, dispute.FiledByUserId);
        Assert.Equal(1, dispute.ConflictingPlayer1Score);
        Assert.Equal(3, dispute.ConflictingPlayer2Score);
        Assert.Equal(dispute.DisputeId, conflict.DisputeId);
        Assert.Null((await store.Match(3)).Player1Id);
        Assert.Empty(await db.TournamentSettlements.ToListAsync());
    }

    [Theory]
    [InlineData(2, 403)]
    [InlineData(6, 403)]
    public async Task OnlyOpponent_CanReject(int actor, int status)
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await Error(status, () => store.Reject(actor, report.ProposalId!.Value));
    }

    [Fact]
    public async Task Rejection_IsIdempotent_AndStaleConfirmationIsRejected()
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await Error(409, () => store.Confirm(3, Guid.NewGuid()));
        await Error(409, () => store.Reject(3, Guid.NewGuid()));
        await store.Reject(3, report.ProposalId!.Value);
        await store.Reject(3, report.ProposalId.Value);
        await using var db = store.Open();
        Assert.Single(await db.Disputes.ToListAsync());
        Assert.Equal(3, (await store.Match()).RejectedByUserId);
        Assert.Equal(2, store.Hub.Events.Count);
    }

    [Theory]
    [InlineData(6, true, false, 403)]
    [InlineData(1, false, false, 403)]
    public async Task ForeignOrganizerAndNonOrganizer_CannotResolve(int actor, bool organizer, bool admin, int status)
    {
        await using var store = await Store.Create();
        var disputeId = await store.Dispute();
        await Error(status, () => store.Resolve(disputeId, actor, organizer, admin));
        Assert.Equal(MatchStatus.Disputed, (await store.Match()).Status);
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(6, false, true)]
    public async Task OwnerOrAdmin_ResolvesAndAdvancesExactlyOnce(int actor, bool organizer, bool admin)
    {
        await using var store = await Store.Create();
        var disputeId = await store.Dispute();
        await store.Resolve(disputeId, actor, organizer, admin);
        await Error(409, () => store.Resolve(disputeId, actor, organizer, admin));
        var match = await store.Match();
        Assert.Equal(3, match.WinnerId);
        Assert.Equal(1, match.Player1Score);
        Assert.Equal(3, match.Player2Score);
        Assert.Equal(3, (await store.Match(3)).Player1Id);
        await using var db = store.Open();
        var dispute = await db.Disputes.SingleAsync();
        Assert.Equal(DisputeStatus.Resolved, dispute.Status);
        Assert.Equal(actor, dispute.ResolvedByUserId);
        Assert.NotNull(dispute.ResolvedAt);
    }

    [Theory]
    [InlineData(6, 1, 3, "Reviewed evidence")]
    [InlineData(3, 3, 1, "Reviewed evidence")]
    [InlineData(3, -1, 3, "Reviewed evidence")]
    [InlineData(3, 3, 3, "Reviewed evidence")]
    [InlineData(3, 1, 3, "   ")]
    public async Task InvalidResolutions_AreRejected(int winner, int score1, int score2, string text)
    {
        await using var store = await Store.Create();
        var disputeId = await store.Dispute();
        await Error(400, () => store.Resolve(disputeId, 1, true, false,
            new() { WinnerId = winner, Player1Score = score1, Player2Score = score2, Resolution = text }));
        Assert.Equal(MatchStatus.Disputed, (await store.Match()).Status);
    }

    [Fact]
    public async Task Resolution_SafelyReplacesItsPreviousImmediateWinner()
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await store.Confirm(3, report.ProposalId!.Value);
        var dispute = await store.FileDispute(3);
        await store.Resolve(dispute.DisputeId!.Value, 1, true, false);
        Assert.Equal(3, (await store.Match(3)).Player1Id);
        Assert.Equal(3, (await store.Match()).WinnerId);
    }

    [Theory]
    [InlineData("proposal")]
    [InlineData("completed")]
    [InlineData("disputed")]
    [InlineData("score")]
    public async Task CorrectionAfterDownstreamProgress_IsRejectedAtomically(string progress)
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await store.Confirm(3, report.ProposalId!.Value);
        await store.CompleteOtherSemi();
        await using (var db = store.Open())
        {
            var next = await db.Matches.SingleAsync(m => m.MatchId == 3);
            if (progress == "proposal") { next.Status = MatchStatus.AwaitingConfirmation; next.ProposalId = Guid.NewGuid(); }
            if (progress == "completed") { next.Status = MatchStatus.Completed; next.WinnerId = 2; }
            if (progress == "disputed") next.Status = MatchStatus.Disputed;
            if (progress == "score") next.Player1Score = 1;
            await db.SaveChangesAsync();
        }
        var dispute = await store.FileDispute(3);
        await Error(409, () => store.Resolve(dispute.DisputeId!.Value, 1, true, false));
        Assert.Equal(2, (await store.Match(3)).Player1Id);
        Assert.Equal(2, (await store.Match()).WinnerId);
        Assert.Equal(MatchStatus.Disputed, (await store.Match()).Status);
        await using var read = store.Open();
        Assert.Equal(DisputeStatus.Open, (await read.Disputes.SingleAsync()).Status);
    }

    [Theory]
    [InlineData("occupied")]
    [InlineData("provenance")]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("wrong-round")]
    public async Task InvalidDownstreamAssignment_IsNeverOverwritten(string problem)
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await using (var db = store.Open())
        {
            var next = await db.Matches.SingleAsync(m => m.MatchId == 3);
            if (problem == "occupied") next.Player1Id = 6;
            if (problem == "provenance") next.Player1SourceMatchId = 2;
            if (problem == "duplicate") next.Player2Id = 2;
            if (problem == "wrong-round") next.Round = 3;
            if (problem == "missing") (await db.Matches.SingleAsync(m => m.MatchId == 1)).NextMatchId = null;
            await db.SaveChangesAsync();
        }
        await Error(409, () => store.Confirm(3, report.ProposalId!.Value));
        Assert.Equal(MatchStatus.AwaitingConfirmation, (await store.Match()).Status);
        if (problem == "occupied") Assert.Equal(6, (await store.Match(3)).Player1Id);
    }

    [Fact]
    public async Task BothConfirmedSemis_ActivateFinal_AndReopenedFeederFreezesIt()
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await store.Confirm(3, report.ProposalId!.Value);
        await store.CompleteOtherSemi();
        Assert.Equal(MatchStatus.InProgress, (await store.Match(3)).Status);
        await store.FileDispute(3);
        await Error(409, () => store.Report(2, 3, 1, 3));
        Assert.Null((await store.Match(3)).ProposalId);
    }

    [Fact]
    public async Task NormalFinal_PaysExactlyOnce_AndCannotBeReopenedOrRewritten()
    {
        await using var store = await Store.Create(final: true);
        var report = await store.Report();
        await store.Confirm(3, report.ProposalId!.Value);
        await store.Confirm(3, report.ProposalId.Value);
        await Error(409, () => store.Report());
        await Error(409, () => store.FileDispute(3));
        await using var db = store.Open();
        Assert.Equal(TournamentStatus.Completed, (await db.Tournaments.SingleAsync()).Status);
        Assert.Equal(150, (await db.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
        Assert.Equal(1, (await db.Users.SingleAsync(u => u.UserId == 2)).CampusChampionCount);
        var settlement = await db.TournamentSettlements.SingleAsync();
        Assert.Equal(2, settlement.WinnerId);
        Assert.Equal(1, settlement.MatchId);
        Assert.Equal(50, settlement.Amount);
        Assert.False(settlement.IsLegacy);
        var ledger = await db.Transactions.SingleAsync();
        Assert.Equal(ledger.TransactionId, settlement.TransactionId);
        Assert.Equal(TransactionType.PrizePayout, ledger.Type);
        Assert.Null((await store.Match()).NextMatchId);
    }

    [Fact]
    public async Task DisputedFinal_CannotPayUntilResolution_AndResolutionCannotRepay()
    {
        await using var store = await Store.Create(final: true);
        var report = await store.Report();
        var disputed = await store.Report(3, 1, 3);
        await Error(409, () => store.Confirm(3, report.ProposalId!.Value));
        await using (var read = store.Open())
        {
            Assert.Empty(await read.TournamentSettlements.ToListAsync());
            Assert.Empty(await read.Transactions.ToListAsync());
            Assert.Equal(100, (await read.Wallets.SingleAsync(w => w.UserId == 3)).Balance);
        }
        await store.Resolve(disputed.DisputeId!.Value, 1, true, false);
        await Error(409, () => store.Resolve(disputed.DisputeId.Value, 1, true, false));
        await using var db = store.Open();
        Assert.Single(await db.Transactions.ToListAsync());
        Assert.Single(await db.TournamentSettlements.ToListAsync());
        Assert.Equal(150, (await db.Wallets.SingleAsync(w => w.UserId == 3)).Balance);
    }

    [Theory]
    [InlineData("Matches")]
    [InlineData("Wallets")]
    [InlineData("Transactions")]
    [InlineData("TournamentSettlements")]
    [InlineData("Tournaments")]
    [InlineData("Users")]
    public async Task InjectedFinalWriteFailure_RollsBackAllDomainState_AndEmitsNothing(string table)
    {
        await using var store = await Store.Create(final: true);
        var report = await store.Report();
        var trigger = $"CREATE TRIGGER fail_write BEFORE {(table is "Transactions" or "TournamentSettlements" ? "INSERT" : "UPDATE")} ON {table} BEGIN SELECT RAISE(ABORT, 'injected'); END;";
        await using (var db = store.Open())
            await db.Database.ExecuteSqlRawAsync(trigger);
        await Assert.ThrowsAsync<DbUpdateException>(() => store.Confirm(3, report.ProposalId!.Value));
        await using var read = store.Open();
        var match = await store.Match();
        Assert.Equal(MatchStatus.AwaitingConfirmation, match.Status);
        Assert.Null(match.WinnerId);
        Assert.Null(match.Player1Score);
        Assert.Null(match.ConfirmedByUserId);
        Assert.Null(match.FinalizedAt);
        Assert.Equal(TournamentStatus.InProgress, (await read.Tournaments.SingleAsync()).Status);
        Assert.Equal(100, (await read.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
        Assert.Equal(0, (await read.Users.SingleAsync(u => u.UserId == 2)).CampusChampionCount);
        Assert.Empty(await read.Transactions.ToListAsync());
        Assert.Empty(await read.TournamentSettlements.ToListAsync());
        Assert.Single(store.Hub.Events); // only original proposal
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InjectedResolutionFailure_RollsBackDisputeAndBracketOrFinal(bool final)
    {
        await using var store = await Store.Create(final: final);
        var disputeId = await store.Dispute();
        await using (var db = store.Open())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_dispute BEFORE UPDATE ON Disputes BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => store.Resolve(disputeId, 1, true, false));
        await using var read = store.Open();
        Assert.Equal(DisputeStatus.Open, (await read.Disputes.SingleAsync()).Status);
        Assert.Equal(MatchStatus.Disputed, (await store.Match()).Status);
        Assert.Null((await store.Match()).WinnerId);
        if (!final) Assert.Null((await store.Match(3)).Player1Id);
        Assert.Equal(100, (await read.Wallets.SingleAsync(w => w.UserId == 3)).Balance);
        Assert.Empty(await read.TournamentSettlements.ToListAsync());
        Assert.Empty(await read.Transactions.ToListAsync());
        Assert.Equal(2, store.Hub.Events.Count); // proposal and conflicting report
    }

    [Fact]
    public async Task MissingWallet_FinalizationFailsWithoutPartialCompletion()
    {
        await using var store = await Store.Create(final: true);
        var report = await store.Report();
        await using (var db = store.Open())
        {
            db.Wallets.Remove(await db.Wallets.SingleAsync(w => w.UserId == 2));
            await db.SaveChangesAsync();
        }
        await Error(409, () => store.Confirm(3, report.ProposalId!.Value));
        Assert.Equal(MatchStatus.AwaitingConfirmation, (await store.Match()).Status);
    }

    [Fact]
    public async Task ZeroPrize_StillSettlesAndIncrementsCampusOnlyOnce()
    {
        await using var store = await Store.Create(final: true);
        await using (var db = store.Open())
        {
            (await db.Tournaments.SingleAsync()).PrizePool = 0;
            await db.SaveChangesAsync();
        }
        var report = await store.Report();
        await store.Confirm(3, report.ProposalId!.Value);
        await store.Confirm(3, report.ProposalId.Value);
        await using var read = store.Open();
        Assert.Single(await read.TournamentSettlements.ToListAsync());
        Assert.Empty(await read.Transactions.ToListAsync());
        Assert.Equal(1, (await read.Users.SingleAsync(u => u.UserId == 2)).CampusChampionCount);
    }

    [Fact]
    public async Task NotificationFailure_DoesNotUndoCommitOrCauseRepayment()
    {
        await using var store = await Store.Create(final: true);
        var report = await store.Report();
        store.Hub.Fail = true;
        await store.Confirm(3, report.ProposalId!.Value);
        await store.Confirm(3, report.ProposalId.Value);
        await using var read = store.Open();
        Assert.Single(await read.Transactions.ToListAsync());
        Assert.Equal(MatchStatus.Completed, (await store.Match()).Status);
    }

    [Fact]
    public async Task IndependentConcurrentFinalConfirmations_PayOnce()
    {
        await using var store = await Store.Create(final: true, fileBacked: true);
        var report = await store.Report();
        using var gate = new Barrier(3);
        Task<MatchResultOutcome> Run() => Task.Run(async () =>
        {
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            return await store.Confirm(3, report.ProposalId!.Value);
        });
        var first = Run();
        var second = Run();
        gate.SignalAndWait(TimeSpan.FromSeconds(20));
        await Task.WhenAll(first, second);
        Assert.Equal(await first, await second);
        await using var db = store.Open();
        Assert.Single(await db.TournamentSettlements.ToListAsync());
        Assert.Single(await db.Transactions.ToListAsync());
        Assert.Equal(150, (await db.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
    }

    [Fact]
    public async Task OrganizerList_IsOwnershipScoped_AdminSeesAll_AndControllersEnforceActions()
    {
        await using var store = await Store.Create();
        await store.Dispute();
        await using var db = store.Open();
        DisputeController Controller(int actor, string role) => new(db, store.Service(db))
        { ControllerContext = Context(actor, role) };
        var owner = Assert.IsType<OkObjectResult>(await Controller(1, "Organizer").GetAll());
        Assert.Single(Assert.IsType<List<DisputeResponseDto>>(owner.Value));
        var foreign = Assert.IsType<OkObjectResult>(await Controller(6, "Organizer").GetAll());
        Assert.Empty(Assert.IsType<List<DisputeResponseDto>>(foreign.Value));
        var admin = Assert.IsType<OkObjectResult>(await Controller(6, "Admin").GetAll());
        Assert.Single(Assert.IsType<List<DisputeResponseDto>>(admin.Value));
        var denied = Assert.IsType<ObjectResult>(await Controller(6, "Organizer").ResolveDispute(1,
            new() { WinnerId = 3, Player1Score = 1, Player2Score = 3, Resolution = "Reviewed evidence" }));
        Assert.Equal(403, denied.StatusCode);
        var matches = new MatchController(db, store.Service(db)) { ControllerContext = Context(6, "Player") };
        Assert.Equal(403, Assert.IsType<ObjectResult>(await matches.ReportScore(1,
            new() { Player1Score = 3, Player2Score = 1 })).StatusCode);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task GeneratedBracket_WithByes_PlaysThroughToOneSettlement(int players)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        for (var id = 1; id <= players; id++)
            db.Users.Add(new User { UserId = id, Username = $"seed{id}", Email = $"seed{id}@test",
                Wallet = new Wallet { Balance = 100 } });
        db.Tournaments.Add(new Tournament { TournamentId = 1, OrganizerId = 1, MaxSlots = players, PrizePool = 50 });
        await db.SaveChangesAsync();
        for (var id = 1; id <= players; id++)
            db.TournamentRegistrations.Add(new TournamentRegistration { TournamentId = 1, UserId = id });
        await db.SaveChangesAsync();
        await new BracketService(db).GenerateSingleEliminationBracket(1);
        var hub = new RecordingHub();
        var service = new MatchResultService(db, hub, NullLogger<MatchResultService>.Instance);
        var matches = await db.Matches.AsNoTracking().OrderBy(m => m.Round).ThenBy(m => m.MatchNumber).ToListAsync();
        foreach (var item in matches)
        {
            var match = await db.Matches.AsNoTracking().SingleAsync(m => m.MatchId == item.MatchId);
            if (match.Status == MatchStatus.Completed) continue; // opening bye
            Assert.Equal(MatchStatus.InProgress, match.Status);
            var proposal = await service.Report(match.MatchId, match.Player1Id!.Value,
                new() { Player1Score = 3, Player2Score = 1 });
            await service.Confirm(match.MatchId, match.Player2Id!.Value, proposal.ProposalId!.Value);
        }
        Assert.Equal(TournamentStatus.Completed, (await db.Tournaments.SingleAsync()).Status);
        Assert.Single(await db.TournamentSettlements.ToListAsync());
        Assert.Single(await db.Transactions.ToListAsync());
        Assert.All(await db.Matches.ToListAsync(), m => Assert.Equal(MatchStatus.Completed, m.Status));
    }

    [Theory]
    [InlineData(MatchStatus.Pending)]
    [InlineData(MatchStatus.Disputed)]
    [InlineData(MatchStatus.Completed)]
    public async Task NonPlayingMatches_CannotReceiveNormalReports(MatchStatus status)
    {
        await using var store = await Store.Create();
        await using (var db = store.Open())
        {
            (await db.Matches.SingleAsync(m => m.MatchId == 1)).Status = status;
            await db.SaveChangesAsync();
        }
        await Error(409, () => store.Report());
        Assert.Null((await store.Match()).ProposalId);
    }

    [Fact]
    public async Task UnassignedAndSamePlayerMatches_CannotBeReported()
    {
        await using var store = await Store.Create();
        foreach (int? player2 in new int?[] { null, 2 })
        {
            await using (var db = store.Open())
            {
                (await db.Matches.SingleAsync(m => m.MatchId == 1)).Player2Id = player2;
                await db.SaveChangesAsync();
            }
            await Error(409, () => store.Report());
        }
    }

    [Fact]
    public async Task ConcurrentFinalResolutions_SettleOnce()
    {
        await using var store = await Store.Create(final: true, fileBacked: true);
        var dispute = await store.Dispute();
        using var gate = new Barrier(3);
        Task<int> Run() => Task.Run(async () =>
        {
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            try { await store.Resolve(dispute, 1, true, false); return 200; }
            catch (MatchResultException error) { return error.StatusCode; }
        });
        var first = Run(); var second = Run();
        gate.SignalAndWait(TimeSpan.FromSeconds(20));
        Assert.Equal(new[] { 200, 409 }, (await Task.WhenAll(first, second)).OrderBy(x => x));
        await using var db = store.Open();
        Assert.Single(await db.TournamentSettlements.ToListAsync());
        Assert.Single(await db.Transactions.ToListAsync());
        Assert.Equal(150, (await db.Wallets.SingleAsync(w => w.UserId == 3)).Balance);
    }

    [Fact]
    public async Task CorruptLegacyDownstreamSlot_CannotBeReportedOrSettled()
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await store.Confirm(3, report.ProposalId!.Value);
        await store.CompleteOtherSemi();
        await using (var db = store.Open())
        {
            (await db.Matches.SingleAsync(m => m.MatchId == 3)).Player1Id = 6;
            await db.SaveChangesAsync();
        }
        await Error(409, () => store.Report(6, 3, 1, 3));
        await using var read = store.Open();
        Assert.Empty(await read.TournamentSettlements.ToListAsync());
        Assert.Empty(await read.Transactions.ToListAsync());
    }

    [Theory]
    [InlineData("round")]
    [InlineData("number")]
    [InlineData("downstream")]
    public async Task InvalidFinalTopology_DoesNotSettle(string problem)
    {
        await using var store = await Store.Create(final: true);
        var report = await store.Report();
        await using (var db = store.Open())
        {
            var match = await db.Matches.SingleAsync();
            if (problem == "round") match.Round = 2;
            if (problem == "number") match.MatchNumber = 2;
            if (problem == "downstream") match.NextMatchId = match.MatchId;
            await db.SaveChangesAsync();
        }
        await Error(409, () => store.Confirm(3, report.ProposalId!.Value));
        await using var read = store.Open();
        Assert.Empty(await read.TournamentSettlements.ToListAsync());
        Assert.Null((await store.Match()).WinnerId);
    }

    [Fact]
    public async Task ContextWithStaleTrackedMatch_CannotFinalizeOldSnapshot()
    {
        await using var store = await Store.Create();
        var report = await store.Report();
        await using var stale = store.Open();
        await stale.Matches.SingleAsync(m => m.MatchId == 1);
        await store.Reject(3, report.ProposalId!.Value);
        await Error(409, () => store.Service(stale).Confirm(1, 3, report.ProposalId.Value));
        Assert.Equal(MatchStatus.Disputed, (await store.Match()).Status);
    }

    [Fact]
    public async Task ConcurrentFinalConfirmAndReject_ProduceOneCoherentOutcome()
    {
        await using var store = await Store.Create(final: true, fileBacked: true);
        var report = await store.Report();
        using var gate = new Barrier(3);
        Task<int> Run(bool reject) => Task.Run(async () =>
        {
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            try
            {
                if (reject) await store.Reject(3, report.ProposalId!.Value);
                else await store.Confirm(3, report.ProposalId!.Value);
                return 200;
            }
            catch (MatchResultException error) { return error.StatusCode; }
        });
        var first = Run(false); var second = Run(true);
        gate.SignalAndWait(TimeSpan.FromSeconds(20));
        Assert.Equal(new[] { 200, 409 }, (await Task.WhenAll(first, second)).OrderBy(x => x));
        await using var db = store.Open();
        var completed = (await store.Match()).Status == MatchStatus.Completed;
        Assert.Equal(completed ? 1 : 0, await db.TournamentSettlements.CountAsync());
        Assert.Equal(completed ? 1 : 0, await db.Transactions.CountAsync());
        Assert.Equal(completed ? 0 : 1, await db.Disputes.CountAsync());
    }

    private static ControllerContext Context(int actor, string role) => new()
    {
        HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, actor.ToString()), new Claim(ClaimTypes.Role, role) }, "test")) }
    };

    private static async Task Error(int status, Func<Task<MatchResultOutcome>> action) =>
        Assert.Equal(status, (await Assert.ThrowsAsync<MatchResultException>(action)).StatusCode);

    private sealed class Store : IAsyncDisposable
    {
        private readonly SqliteConnection? keeper;
        private readonly string? file;
        private readonly string connection;
        public RecordingHub Hub { get; } = new();
        private Store(bool fileBacked)
        {
            if (fileBacked)
            {
                file = Path.Combine(Path.GetTempPath(), $"vault-match-{Guid.NewGuid():N}.db");
                connection = $"Data Source={file};Pooling=False;Default Timeout=10";
            }
            else
            {
                keeper = new SqliteConnection("Data Source=:memory:");
                keeper.Open();
                connection = "";
            }
        }
        public AppDbContext Open() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(keeper ?? new SqliteConnection(connection), contextOwnsConnection: keeper == null).Options);
        public MatchResultService Service(AppDbContext db) => new(db, Hub, NullLogger<MatchResultService>.Instance);
        public static async Task<Store> Create(bool final = false, bool fileBacked = false)
        {
            var store = new Store(fileBacked);
            await using var db = store.Open();
            await db.Database.MigrateAsync();
            for (var id = 1; id <= 6; id++)
                db.Users.Add(new User { UserId = id, Username = $"user{id}", Email = $"user{id}@test.local",
                    Wallet = new Wallet { Balance = 100 } });
            db.Tournaments.Add(new Tournament { TournamentId = 1, OrganizerId = 1,
                Title = "Test", Status = TournamentStatus.InProgress, MaxSlots = 4, PrizePool = 50,
                TargetInstitution = "Test university" });
            db.Brackets.Add(new Bracket { BracketId = 1, TournamentId = 1, TotalRounds = final ? 1 : 2 });
            await db.SaveChangesAsync();
            if (!final)
            {
                db.Matches.Add(new Match { MatchId = 3, BracketId = 1, Round = 2, MatchNumber = 1 });
                await db.SaveChangesAsync();
            }
            db.Matches.Add(new Match { MatchId = 1, BracketId = 1, Round = 1, MatchNumber = 1,
                Player1Id = 2, Player2Id = 3, Status = MatchStatus.InProgress, NextMatchId = final ? null : 3 });
            if (!final) db.Matches.Add(new Match { MatchId = 2, BracketId = 1, Round = 1, MatchNumber = 2,
                Player1Id = 4, Player2Id = 5, Status = MatchStatus.InProgress, NextMatchId = 3 });
            await db.SaveChangesAsync();
            if (!final)
            {
                var next = await db.Matches.SingleAsync(m => m.MatchId == 3);
                next.Player1SourceMatchId = 1;
                next.Player2SourceMatchId = 2;
                await db.SaveChangesAsync();
            }
            return store;
        }
        public async Task<Match> Match(int id = 1)
        {
            await using var db = Open();
            return await db.Matches.AsNoTracking().SingleAsync(m => m.MatchId == id);
        }
        public async Task<MatchResultOutcome> Report(int actor = 2, int score1 = 3, int score2 = 1, int match = 1)
        {
            await using var db = Open();
            return await Service(db).Report(match, actor, new() { Player1Score = score1, Player2Score = score2 });
        }
        public async Task<MatchResultOutcome> Confirm(int actor, Guid proposal, int match = 1)
        {
            await using var db = Open();
            return await Service(db).Confirm(match, actor, proposal);
        }
        public async Task<MatchResultOutcome> Reject(int actor, Guid proposal)
        {
            await using var db = Open();
            return await Service(db).Reject(1, actor, new() { ProposalId = proposal, Reason = "Incorrect scores" });
        }
        public async Task<MatchResultOutcome> FileDispute(int actor)
        {
            await using var db = Open();
            return await Service(db).FileDispute(actor, new() { MatchId = 1, Reason = "Incorrect match result" });
        }
        public async Task<int> Dispute()
        {
            await Report();
            return (await Report(3, 1, 3)).DisputeId!.Value;
        }
        public async Task<MatchResultOutcome> Resolve(int dispute, int actor, bool organizer, bool admin, ResolveDisputeDto? dto = null)
        {
            await using var db = Open();
            return await Service(db).Resolve(dispute, actor, organizer, admin,
                dto ?? new() { WinnerId = 3, Player1Score = 1, Player2Score = 3, Resolution = "Reviewed evidence" });
        }
        public async Task CompleteOtherSemi()
        {
            var report = await Report(4, 3, 1, 2);
            await Confirm(5, report.ProposalId!.Value, 2);
        }
        public async ValueTask DisposeAsync()
        {
            if (keeper != null) await keeper.DisposeAsync();
            if (file != null) File.Delete(file);
        }
    }

    private sealed class RecordingHub : IHubContext<TournamentHub>, IHubClients, IClientProxy
    {
        public bool Fail { get; set; }
        public System.Collections.Concurrent.ConcurrentBag<(string Method, object?[] Args)> Events { get; } = new();
        public IHubClients Clients => this;
        public IGroupManager Groups => throw new NotSupportedException();
        public IClientProxy All => this;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Client(string connectionId) => this;
        IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => this;
        public IClientProxy Group(string groupName) => this;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => this;
        IClientProxy IHubClients<IClientProxy>.Groups(IReadOnlyList<string> groupNames) => this;
        public IClientProxy User(string userId) => this;
        public IClientProxy Users(IReadOnlyList<string> userIds) => this;
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new IOException("Injected hub transport failure");
            Assert.Equal("MatchUpdated", method);
            Assert.Equal(2, args.Length);
            Events.Add((method, args));
            return Task.CompletedTask;
        }
    }
}
