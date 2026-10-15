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

public partial class MatchResultTests
{
    protected virtual bool UsePostgres => false;
    private Task<Store> CreateStore(bool final = false, bool fileBacked = false) =>
        Store.Create(final, fileBacked, UsePostgres);

    [Fact]
    public async Task ConcurrentFinalsAcrossTournaments_PreserveSharedWalletAndCampusCounters()
    {
        await using var store = await CreateStore(final: true, fileBacked: true);
        int otherMatch;
        await using (var db = store.Open())
        {
            var tournament = new Tournament { OrganizerId = 1, MaxSlots = 2, PrizePool = 50,
                Status = TournamentStatus.InProgress, TargetInstitution = "Test university" };
            var bracket = new Bracket { Tournament = tournament, TotalRounds = 1 };
            var match = new Match { Bracket = bracket, Round = 1, MatchNumber = 1,
                Player1Id = 2, Player2Id = 3, Status = MatchStatus.InProgress };
            db.Matches.Add(match); await db.SaveChangesAsync(); otherMatch = match.MatchId;
        }
        var firstProposal = await store.Report();
        var otherProposal = await store.Report(match: otherMatch);
        using var gate = new Barrier(3);
        Task Run(int match, Guid proposal) => Task.Run(async () => {
            gate.SignalAndWait(TimeSpan.FromSeconds(20)); await store.Confirm(3, proposal, match);
        });
        var first = Run(1, firstProposal.ProposalId!.Value);
        var second = Run(otherMatch, otherProposal.ProposalId!.Value);
        gate.SignalAndWait(TimeSpan.FromSeconds(20)); await Task.WhenAll(first, second);
        await using var read = store.Open();
        Assert.Equal(200, (await read.Wallets.SingleAsync(w => w.UserId == 2)).Balance);
        Assert.Equal(2, (await read.Users.SingleAsync(u => u.UserId == 2)).CampusChampionCount);
        Assert.Equal(2, await read.TournamentSettlements.CountAsync()); Assert.Equal(2, await read.Transactions.CountAsync());
    }
    // Independent review reproduction P1-1: a completed semifinal is challenged
    // after the final already has a proposal. Upholding must recover without replay.
    [Theory]
    [InlineData(1, true, false)]
    [InlineData(1, false, false)]
    [InlineData(2, true, false)]
    [InlineData(2, false, false)]
    [InlineData(1, true, true)]
    [InlineData(2, false, true)]
    public async Task LateDispute_UnchangedResult_PreservesDownstreamProposal(int semi, bool firstWins, bool admin)
    {
        await using var store = await CreateStore();
        var score1 = firstWins ? 3 : 1;
        var score2 = firstWins ? 1 : 3;
        var reporter = semi == 1 ? 2 : 4;
        var opponent = reporter + 1;
        var report = await store.Report(reporter, score1, score2, semi);
        await store.Confirm(opponent, report.ProposalId!.Value, semi);
        var other = semi == 1 ? 2 : 1;
        var otherReporter = other == 1 ? 2 : 4;
        var otherReport = await store.Report(otherReporter, 3, 1, other);
        await store.Confirm(otherReporter + 1, otherReport.ProposalId!.Value, other);
        var final = await store.Match(3);
        await store.Report(final.Player1Id!.Value, 5, 2, 3);
        var before = System.Text.Json.JsonSerializer.Serialize(await store.Match(3));
        var authoritative = await store.Match(semi);
        await using var db = store.Open();
        var dispute = await store.Service(db).FileDispute(opponent,
            new() { MatchId = semi, Reason = "Late evidence review" });
        var pendingFinal = await store.Match(3);
        await Error(409, () => store.Confirm(final.Player2Id!.Value, pendingFinal.ProposalId!.Value, 3));
        var dto = new ResolveDisputeDto { WinnerId = authoritative.WinnerId,
            Player1Score = score1, Player2Score = score2, Resolution = "Original result upheld" };
        await Error(403, () => store.Resolve(dispute.DisputeId!.Value, 6, true, false, dto));
        await store.Resolve(dispute.DisputeId!.Value, admin ? 6 : 1, !admin, admin, dto);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(await store.Match(3)));
        Assert.Equal(authoritative.FinalizedAt, (await store.Match(semi)).FinalizedAt);
        Assert.Equal(MatchStatus.Completed, (await store.Match(semi)).Status);
        db.ChangeTracker.Clear();
        var audit = await db.Disputes.SingleAsync();
        Assert.Equal(DisputeStatus.Resolved, audit.Status);
        Assert.Equal(admin ? 6 : 1, audit.ResolvedByUserId);
        Assert.NotNull(audit.ResolvedAt);
        Assert.Empty(await db.TournamentSettlements.ToListAsync());
        Assert.Empty(await db.Transactions.ToListAsync());
        Assert.All(await db.Wallets.ToListAsync(), wallet => Assert.Equal(100, wallet.Balance));
        Assert.All(await db.Users.ToListAsync(), user => Assert.Equal(0, user.CampusChampionCount));
        // Recovery unfreezes the original final proposal and it can settle once.
        var proposal = await store.Match(3);
        await store.Confirm(final.Player2Id!.Value, proposal.ProposalId!.Value, 3);
        db.ChangeTracker.Clear();
        Assert.Single(await db.TournamentSettlements.ToListAsync());
    }

    [Theory]
    [InlineData(1, "overturn")]
    [InlineData(2, "overturn")]
    [InlineData(1, "score-change")]
    [InlineData(1, "missing-source")]
    [InlineData(2, "missing-source")]
    [InlineData(1, "wrong-occupant")]
    [InlineData(2, "wrong-source")]
    public async Task LateDispute_UnsafeOrUnprovenRecovery_IsAtomic(int semi, string problem)
    {
        await using var store = await CreateStore();
        var first = await store.Report();
        await store.Confirm(3, first.ProposalId!.Value);
        await store.CompleteOtherSemi();
        await store.Report(2, 5, 2, 3);
        await using var db = store.Open();
        var dispute = await store.Service(db).FileDispute(semi == 1 ? 3 : 5,
            new() { MatchId = semi, Reason = "Late evidence review" });
        var final = await db.Matches.SingleAsync(m => m.MatchId == 3);
        if (problem == "missing-source")
        {
            if (semi == 1) final.Player1SourceMatchId = null;
            else final.Player2SourceMatchId = null;
        }
        if (problem == "wrong-source") final.Player2SourceMatchId = 1;
        if (problem == "wrong-occupant") final.Player1Id = 6;
        await db.SaveChangesAsync();
        var before = System.Text.Json.JsonSerializer.Serialize(await store.Match(3));
        var overturn = problem == "overturn";
        await Error(409, () => store.Resolve(dispute.DisputeId!.Value, 1, true, false,
            new() { WinnerId = semi == 1 ? (overturn ? 3 : 2) : (overturn ? 5 : 4),
                Player1Score = overturn ? 1 : (problem == "score-change" ? 4 : 3),
                Player2Score = overturn ? 3 : 1, Resolution = "Reviewed evidence" }));
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(await store.Match(3)));
        Assert.Equal(MatchStatus.Disputed, (await store.Match(semi)).Status);
        db.ChangeTracker.Clear();
        Assert.Equal(DisputeStatus.Open, (await db.Disputes.SingleAsync()).Status);
        Assert.Empty(await db.TournamentSettlements.ToListAsync());
    }

    // Independent review reproduction P1-2, including distinct SQLite writers.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdjudicatedResult_CannotBeReopenedRepeatedlyOrConcurrently(bool dismissed)
    {
        await using var store = await CreateStore(fileBacked: true);
        var dispute = await store.Dispute();
        await store.Resolve(dispute, 1, true, false);
        await using var db = store.Open();
        if (dismissed)
        {
            (await db.Disputes.SingleAsync()).Status = DisputeStatus.Dismissed;
            await db.SaveChangesAsync();
        }
        var before = System.Text.Json.JsonSerializer.Serialize(await store.Match());
        var auditBefore = System.Text.Json.JsonSerializer.Serialize(await db.Disputes.AsNoTracking().SingleAsync());
        await Error(409, () => store.FileDispute(2));
        await Error(409, () => store.FileDispute(3));
        using var gate = new Barrier(3);
        Task<int> Run(int actor) => Task.Run(async () =>
        {
            gate.SignalAndWait(TimeSpan.FromSeconds(20));
            try { await store.FileDispute(actor); return 201; }
            catch (MatchResultException error) { return error.StatusCode; }
        });
        var first = Run(2); var second = Run(3);
        gate.SignalAndWait(TimeSpan.FromSeconds(20));
        Assert.Equal(new[] { 409, 409 }, await Task.WhenAll(first, second));
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(await store.Match()));
        Assert.Equal(auditBefore, System.Text.Json.JsonSerializer.Serialize(await db.Disputes.AsNoTracking().SingleAsync()));
        Assert.Single(await db.Disputes.ToListAsync());
        Assert.Empty(await db.TournamentSettlements.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdjudicationGuard_AlsoProtectsRejectionAndConflictingReport(bool conflictingReport)
    {
        await using var store = await CreateStore();
        var dispute = await store.Dispute();
        await store.Resolve(dispute, 1, true, false);
        // Legacy/inconsistent lifecycle state must not bypass the shared guard.
        await using var db = store.Open();
        (await db.Matches.SingleAsync(m => m.MatchId == 1)).Status = MatchStatus.AwaitingConfirmation;
        await db.SaveChangesAsync();
        var before = await store.Match();
        if (conflictingReport) await Error(409, () => store.Report(3, 1, 3));
        else await Error(409, () => store.Reject(3, before.ProposalId!.Value));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(before),
            System.Text.Json.JsonSerializer.Serialize(await store.Match()));
        db.ChangeTracker.Clear();
        Assert.Single(await db.Disputes.ToListAsync());
        Assert.Equal(DisputeStatus.Resolved, (await db.Disputes.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task EitherParticipant_ProposesWithoutAdvancementOrPayment(int reporter)
    {
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
        var report = await store.Report();
        await Error(status, () => store.Confirm(actor, report.ProposalId!.Value));
        Assert.Equal(MatchStatus.AwaitingConfirmation, (await store.Match()).Status);
    }

    [Fact]
    public async Task UnrelatedPlayer_CannotReport()
    {
        await using var store = await CreateStore();
        await Error(403, () => store.Report(6));
        Assert.Equal(MatchStatus.InProgress, (await store.Match()).Status);
    }

    [Theory]
    [InlineData(-1, 2)]
    [InlineData(2, -1)]
    [InlineData(2, 2)]
    public async Task InvalidScores_AreRejected(int score1, int score2)
    {
        await using var store = await CreateStore();
        await Error(400, () => store.Report(2, score1, score2));
        Assert.Null((await store.Match()).ProposalId);
    }

    [Theory]
    [InlineData(3, 1, 2)]
    [InlineData(1, 3, 3)]
    public async Task OpponentConfirms_FinalizesCorrectWinner_AdvancesExactlyOnce(int score1, int score2, int winner)
    {
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
        var report = await store.Report();
        await Error(status, () => store.Reject(actor, report.ProposalId!.Value));
    }

    [Fact]
    public async Task Rejection_IsIdempotent_AndStaleConfirmationIsRejected()
    {
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
        var disputeId = await store.Dispute();
        await Error(status, () => store.Resolve(disputeId, actor, organizer, admin));
        Assert.Equal(MatchStatus.Disputed, (await store.Match()).Status);
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(6, false, true)]
    public async Task OwnerOrAdmin_ResolvesAndAdvancesExactlyOnce(int actor, bool organizer, bool admin)
    {
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
        var disputeId = await store.Dispute();
        await Error(400, () => store.Resolve(disputeId, 1, true, false,
            new() { WinnerId = winner, Player1Score = score1, Player2Score = score2, Resolution = text }));
        Assert.Equal(MatchStatus.Disputed, (await store.Match()).Status);
    }

    [Fact]
    public async Task Resolution_SafelyReplacesItsPreviousImmediateWinner()
    {
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore(final: true);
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
        await using var store = await CreateStore(final: true);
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
        await using var store = await CreateStore(final: true);
        var report = await store.Report();
        var trigger = $"CREATE TRIGGER fail_write BEFORE {(table is "Transactions" or "TournamentSettlements" ? "INSERT" : "UPDATE")} ON {table} BEGIN SELECT RAISE(ABORT, 'injected'); END;";
        await using (var db = store.Open())
            await db.Database.ExecuteSqlRawAsync(db.Database.IsNpgsql()
                ? PostgresTestDatabase.FailureTrigger(table, table is "Transactions" or "TournamentSettlements" ? "INSERT" : "UPDATE")
                : trigger);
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
        await using var store = await CreateStore(final: final);
        var disputeId = await store.Dispute();
        await using (var db = store.Open())
            await db.Database.ExecuteSqlRawAsync(db.Database.IsNpgsql()
                ? PostgresTestDatabase.FailureTrigger("Disputes", "UPDATE")
                : "CREATE TRIGGER fail_dispute BEFORE UPDATE ON Disputes BEGIN SELECT RAISE(ABORT, 'injected'); END;");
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
        await using var store = await CreateStore(final: true);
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
        await using var store = await CreateStore(final: true);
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
        await using var store = await CreateStore(final: true);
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
        await using var store = await CreateStore(final: true, fileBacked: true);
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
        await using var store = await CreateStore();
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
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task GeneratedBracket_WithByes_PlaysThroughToOneSettlement(int players)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var postgres = UsePostgres ? await PostgresTestDatabase.Create() : null;
        await using var db = postgres?.Open() ?? new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore(final: true, fileBacked: true);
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore(final: true);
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
        await using var store = await CreateStore();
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
        await using var store = await CreateStore(final: true, fileBacked: true);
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
        public PostgresTestDatabase? postgres;
        public RecordingHub Hub { get; } = new();
        public Store(bool fileBacked)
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
        public AppDbContext Open() => postgres?.Open() ?? new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(keeper ?? new SqliteConnection(connection), contextOwnsConnection: keeper == null).Options);
        public MatchResultService Service(AppDbContext db) => new(db, Hub, NullLogger<MatchResultService>.Instance);
        public static async Task<Store> Create(bool final = false, bool fileBacked = false, bool usePostgres = false)
        {
            var store = new Store(fileBacked);
            if (usePostgres) store.postgres = await PostgresTestDatabase.Create();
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
            if (usePostgres) await db.Database.ExecuteSqlRawAsync("""
                SELECT setval(pg_get_serial_sequence('vault_app."Matches"', 'MatchId'), (SELECT MAX("MatchId") FROM vault_app."Matches"));
                SELECT setval(pg_get_serial_sequence('vault_app."Brackets"', 'BracketId'), 1);
                SELECT setval(pg_get_serial_sequence('vault_app."Tournaments"', 'TournamentId'), 1);
                SELECT setval(pg_get_serial_sequence('vault_app."Users"', 'UserId'), 6);
                """);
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
            if (postgres != null) await postgres.DisposeAsync();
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

// Run the identical integrity contract on the real server, including independent
// connections, injected server failures and the entire feeder corruption matrix.
[Collection("PostgresContracts")]
public sealed class PostgresMatchResultTests : MatchResultTests
{
    protected override bool UsePostgres => true;
}
