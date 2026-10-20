using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using VaultBackend.Data;
using VaultBackend.DTOs;
using VaultBackend.Hubs;
using VaultBackend.Models;

namespace VaultBackend.Services;

public sealed class MatchResultException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public record MatchResultOutcome(int MatchId, string Status, int? WinnerId,
    Guid? ProposalId, int? DisputeId = null);

public sealed class MatchResultService(AppDbContext db, IHubContext<TournamentHub> hub,
    ILogger<MatchResultService> logger)
{
    private static MatchResultException Invalid(string message) => new(400, message);
    private static MatchResultException Conflict(string message) => new(409, message);

    public Task<MatchResultOutcome> Report(int matchId, int userId, ReportMatchDto dto) =>
        Mutate(matchId, async match =>
        {
            Participant(match, userId);
            Scores(dto.Player1Score, dto.Player2Score);
            await Playable(match);
            if (match.Status == MatchStatus.AwaitingConfirmation)
            {
                var same = match.ProposedPlayer1Score == dto.Player1Score &&
                    match.ProposedPlayer2Score == dto.Player2Score;
                if (match.ReportedByUserId == userId)
                {
                    if (same) return (false, (Dispute?)null);
                    throw Conflict("A pending proposal cannot be rewritten.");
                }
                if (same) throw Conflict("Use Confirm Result to accept this proposal.");
                var dispute = await OpenDispute(match, userId, "Opponent submitted conflicting scores.");
                dispute.ConflictingPlayer1Score = dto.Player1Score;
                dispute.ConflictingPlayer2Score = dto.Player2Score;
                return (true, dispute);
            }
            if (match.Status != MatchStatus.InProgress)
                throw Conflict("Only an in-progress match can receive a result proposal.");
            match.ReportedByUserId = userId;
            match.ProposedPlayer1Score = dto.Player1Score;
            match.ProposedPlayer2Score = dto.Player2Score;
            match.SubmittedAt = DateTime.UtcNow;
            match.ProposalId = Guid.NewGuid();
            match.Status = MatchStatus.AwaitingConfirmation;
            return (true, (Dispute?)null);
        });

    public Task<MatchResultOutcome> Confirm(int matchId, int userId, Guid proposalId) =>
        Mutate(matchId, async match =>
        {
            Opponent(match, userId, proposalId);
            if (match.Status == MatchStatus.Completed && match.ConfirmedByUserId == userId)
                return (false, (Dispute?)null);
            if (match.Status != MatchStatus.AwaitingConfirmation)
                throw Conflict("This match is not awaiting confirmation.");
            await Playable(match);
            if (match.ProposedPlayer1Score == null || match.ProposedPlayer2Score == null)
                throw Conflict("Pending proposal scores are missing.");
            match.ConfirmedByUserId = userId;
            match.ConfirmedAt = DateTime.UtcNow;
            await Finalize(match, match.ProposedPlayer1Score!.Value, match.ProposedPlayer2Score!.Value);
            return (true, (Dispute?)null);
        });

    public Task<MatchResultOutcome> Reject(int matchId, int userId, RejectMatchDto dto) =>
        Mutate(matchId, async match =>
        {
            Opponent(match, userId, dto.ProposalId);
            Text(dto.Reason, 5, "Dispute reason");
            Evidence(dto.EvidenceUrl);
            if (match.Status == MatchStatus.Disputed && match.RejectedByUserId == userId)
                return (false, (Dispute?)null);
            if (match.Status != MatchStatus.AwaitingConfirmation)
                throw Conflict("This match is not awaiting confirmation.");
            await Playable(match);
            var dispute = await OpenDispute(match, userId, dto.Reason, dto.EvidenceUrl);
            return (true, dispute);
        });

    public Task<MatchResultOutcome> FileDispute(int userId, CreateDisputeDto dto) =>
        Mutate(dto.MatchId, async match =>
        {
            Participant(match, userId);
            Text(dto.Reason, 5, "Dispute reason");
            Evidence(dto.EvidenceUrl);
            if (await db.TournamentSettlements.AnyAsync(s => s.TournamentId == match.Bracket.TournamentId))
                throw Conflict("A settled tournament cannot be reopened.");
            if (match.Status == MatchStatus.Disputed)
                throw Conflict("This match already has an open dispute.");
            if (match.Status != MatchStatus.InProgress && match.Status != MatchStatus.AwaitingConfirmation &&
                match.Status != MatchStatus.Completed)
                throw Conflict("This match cannot be disputed.");
            // A proposal can only be rejected by its opponent; the reporter cannot freeze
            // their own pending result to bypass confirmation through organizer resolution.
            if (match.Status == MatchStatus.AwaitingConfirmation && match.ReportedByUserId == userId)
                throw Conflict("Only the opponent can reject a pending proposal.");
            await Playable(match);
            var dispute = await OpenDispute(match, userId, dto.Reason, dto.EvidenceUrl);
            return (true, dispute);
        });

    public async Task<MatchResultOutcome> Resolve(int disputeId, int userId,
        bool isOrganizer, bool isAdmin, ResolveDisputeDto dto)
    {
        // ID lookup is read-only; all mutable state and authorization are re-read under
        // the writer transaction in Mutate.
        var matchId = await db.Disputes.AsNoTracking().Where(d => d.DisputeId == disputeId)
            .Select(d => (int?)d.MatchId).SingleOrDefaultAsync();
        if (matchId == null) throw new MatchResultException(404, "Dispute not found.");
        return await Mutate(matchId.Value, async match =>
        {
            if (!isAdmin && (!isOrganizer || match.Bracket.Tournament.OrganizerId != userId))
                throw new MatchResultException(403, "Only the owning organizer or an admin can resolve this dispute.");
            Text(dto.Resolution, 3, "Resolution");
            if (dto.WinnerId == null || (dto.WinnerId != match.Player1Id && dto.WinnerId != match.Player2Id))
                throw Invalid("Winner must be one of the players in this match.");
            if (dto.Player1Score == null || dto.Player2Score == null)
                throw Invalid("Authoritative scores are required.");
            Scores(dto.Player1Score.Value, dto.Player2Score.Value);
            if (Winner(match, dto.Player1Score.Value, dto.Player2Score.Value) != dto.WinnerId)
                throw Invalid("Scores must agree with the selected winner.");
            var dispute = await db.Disputes.SingleAsync(d => d.DisputeId == disputeId);
            if (dispute.Status != DisputeStatus.Open && dispute.Status != DisputeStatus.Reviewing)
                throw Conflict("Dispute is already resolved or dismissed.");
            if (match.Status != MatchStatus.Disputed)
                throw Conflict("Match is not disputed.");
            await Playable(match);
            // A late challenge retains the previous authoritative result. Upholding
            // it must verify its owned downstream slot, but must not replay advancement
            // or touch an already pending downstream proposal (or settlement).
            var unchanged = match.WinnerId == dto.WinnerId &&
                match.Player1Score == dto.Player1Score && match.Player2Score == dto.Player2Score;
            if (unchanged && match.Round < match.Bracket.TotalRounds)
            {
                if (match.Player1Id == null || match.Player2Id == null || match.Player1Id == match.Player2Id ||
                    await db.TournamentSettlements.AnyAsync(s => s.TournamentId == match.Bracket.TournamentId))
                    throw Conflict("An invalid or settled result cannot be recovered.");
                await Advance(match, dto.WinnerId.Value, preserveExisting: true);
                match.Status = MatchStatus.Completed;
            }
            else
                await Finalize(match, dto.Player1Score.Value, dto.Player2Score.Value);
            // Resolve all legacy open disputes for this same result atomically.
            var open = await db.Disputes.Where(d => d.MatchId == match.MatchId &&
                (d.Status == DisputeStatus.Open || d.Status == DisputeStatus.Reviewing)).ToListAsync();
            foreach (var item in open)
            {
                item.Status = DisputeStatus.Resolved;
                item.Resolution = dto.Resolution.Trim();
                item.ResolvedAt = DateTime.UtcNow;
                item.ResolvedByUserId = userId;
            }
            return (true, dispute);
        });
    }

    private async Task<MatchResultOutcome> Mutate(int matchId,
        Func<Match, Task<(bool Changed, Dispute? Dispute)>> operation)
    {
        // Discover only the immutable owner before locking; reload all mutable state after.
        var tournamentId = await db.Matches.AsNoTracking().Where(m => m.MatchId == matchId)
            .Select(m => (int?)m.Bracket.TournamentId).SingleOrDefaultAsync()
            ?? throw new MatchResultException(404, "Match not found.");
        await using var transaction = await db.BeginTournamentTransactionAsync(tournamentId);
        Match match;
        (bool Changed, Dispute? Dispute) result;
        try
        {
            // Requests normally have a fresh scoped context. Clear any earlier lookup
            // state so retries and callers cannot validate a cached pre-lock snapshot.
            db.ChangeTracker.Clear();
            match = await db.Matches.Include(m => m.Bracket).ThenInclude(b => b.Tournament)
                .SingleOrDefaultAsync(m => m.MatchId == matchId)
                ?? throw new MatchResultException(404, "Match not found.");
            result = await operation(match);
            if (result.Changed) await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            db.ChangeTracker.Clear();
            throw;
        }
        if (result.Changed)
        {
            try
            {
                await hub.Clients.Group(match.Bracket.TournamentId.ToString())
                    .SendAsync("MatchUpdated", match.MatchId, match.WinnerId);
            }
            catch (Exception exception)
            {
                // A transport failure must not turn a committed operation into a failure.
                logger.LogWarning(exception, "Match {MatchId} committed; notification failed.", matchId);
            }
        }
        return new(match.MatchId, match.Status.ToString(), match.WinnerId, match.ProposalId,
            result.Dispute?.DisputeId);
    }

    private static void Participant(Match match, int userId)
    {
        if (match.Player1Id != userId && match.Player2Id != userId)
            throw new MatchResultException(403, "Only match participants can perform this action.");
        if (match.Player1Id == null || match.Player2Id == null || match.Player1Id == match.Player2Id)
            throw Conflict("A competitive match requires two distinct participants.");
    }

    private static void Opponent(Match match, int userId, Guid proposalId)
    {
        Participant(match, userId);
        if (match.ReportedByUserId == userId)
            throw new MatchResultException(403, "You cannot confirm or reject your own proposal.");
        if (proposalId == Guid.Empty || match.ProposalId != proposalId || (match.ReportedByUserId != match.Player1Id && match.ReportedByUserId != match.Player2Id))
            throw Conflict("Proposal has changed or does not exist. Refresh the match.");
    }

    private static void Scores(int score1, int score2)
    {
        if (score1 < 0 || score2 < 0) throw Invalid("Scores cannot be negative.");
        if (score1 == score2) throw Invalid("Draws are not supported; scores must differ.");
    }

    private static void Evidence(string? evidence)
    {
        if (!string.IsNullOrWhiteSpace(evidence) &&
            (evidence.Length > 2000 || !Uri.TryCreate(evidence, UriKind.Absolute, out var uri) ||
             (uri.Scheme != "https" && uri.Scheme != "http")))
            throw Invalid("Evidence must be an HTTP(S) URL.");
    }

    private static void Text(string? text, int minimum, string name)
    {
        if (text == null || text.Trim().Length < minimum || text.Length > 2000)
            throw Invalid($"{name} must contain {minimum}-2000 characters.");
    }

    private static int Winner(Match match, int score1, int score2) =>
        (score1 > score2 ? match.Player1Id : match.Player2Id)
        ?? throw Conflict("Both participants must be assigned.");

    private async Task Playable(Match match)
    {
        if (match.Bracket.Tournament.Status != TournamentStatus.InProgress)
            throw Conflict("Tournament is not in progress.");
        // Coordinates define the expected tree; links are evidence to validate, never
        // the means of discovering ancestors. Include foreign incoming links so extra
        // or ambiguous slot owners cannot hide outside this bracket.
        var bracketMatches = await db.Matches.Where(m => m.BracketId == match.BracketId).ToListAsync();
        var ids = bracketMatches.Select(m => m.MatchId).ToList();
        var incoming = (await db.Matches.Where(m => m.NextMatchId != null &&
            ids.Contains(m.NextMatchId.Value)).ToListAsync()).ToLookup(m => m.NextMatchId!.Value);
        var coordinates = bracketMatches.ToLookup(m => (m.Round, m.MatchNumber));
        var pending = new Stack<Match>();
        pending.Push(match);
        var seen = new HashSet<int>();
        while (pending.TryPop(out var target))
        {
            if (!seen.Add(target.MatchId) || match.Bracket.TotalRounds is < 1 or > 31 || target.Round < 1 ||
                target.Round > match.Bracket.TotalRounds || target.MatchNumber < 1 ||
                target.MatchNumber > (1L << (match.Bracket.TotalRounds - target.Round)) ||
                coordinates[(target.Round, target.MatchNumber)].Count() != 1)
                throw Conflict("Invalid bracket feeder topology.");
            if (target.Round == 1)
            {
                if (incoming[target.MatchId].Any() || target.Player1SourceMatchId != null ||
                    target.Player2SourceMatchId != null)
                    throw Conflict("Opening match has unexpected feeder provenance.");
                continue;
            }
            // Use long arithmetic so corrupt match numbers produce a defined 409.
            var firstNumber = 2L * target.MatchNumber - 1;
            if (firstNumber >= int.MaxValue)
                throw Conflict("Invalid bracket feeder topology.");
            var first = coordinates[(target.Round - 1, (int)firstNumber)].ToList();
            var second = coordinates[(target.Round - 1, (int)firstNumber + 1)].ToList();
            if (first.Count != 1 || second.Count != 1 || first[0].MatchId == second[0].MatchId)
                throw Conflict("Expected bracket feeders are missing or duplicated.");
            var feeder1 = first[0];
            var feeder2 = second[0];
            if (feeder1.NextMatchId != target.MatchId || feeder2.NextMatchId != target.MatchId ||
                incoming[target.MatchId].Count() != 2 ||
                target.Player1SourceMatchId != feeder1.MatchId || target.Player2SourceMatchId != feeder2.MatchId)
                throw Conflict("Bracket feeder links or slot ownership are invalid.");
            foreach (var (feeder, occupant) in new[] { (feeder1, target.Player1Id), (feeder2, target.Player2Id) })
            {
                if (feeder.Status != MatchStatus.Completed)
                    throw Conflict("An upstream result is unresolved. Downstream play is frozen.");
                if (!Authoritative(feeder) || occupant != feeder.WinnerId)
                    throw Conflict("Upstream slot provenance does not match the authoritative winner.");
                pending.Push(feeder);
            }
        }
    }

    private static bool Authoritative(Match match)
    {
        if (match.WinnerId == null) return false;
        // Generated opening byes have no scores or confirmation metadata. Preserve
        // that representation, but never accept a fabricated intermediate-round bye.
        if (match.Player1Id == null || match.Player2Id == null)
            return match.Round == 1 && (match.Player1Id != null || match.Player2Id != null) &&
                match.WinnerId == (match.Player1Id ?? match.Player2Id) &&
                match.Player1Score == null && match.Player2Score == null;
        return match.Player1Id != match.Player2Id &&
            match.Player1Score is >= 0 && match.Player2Score is >= 0 &&
            match.Player1Score != match.Player2Score &&
            match.WinnerId == (match.Player1Score > match.Player2Score ? match.Player1Id : match.Player2Id);
    }

    private async Task<Dispute> OpenDispute(Match match, int userId, string reason, string? evidenceUrl = null)
    {
        // Keep adjudication durable across all participant dispute entry points.
        // This runs under the writer lock, including concurrent reopening attempts.
        if (await db.Disputes.AnyAsync(d => d.MatchId == match.MatchId &&
            (d.Status == DisputeStatus.Resolved || d.Status == DisputeStatus.Dismissed)))
            throw Conflict("This result has been adjudicated. Participant appeals are not supported.");
        var dispute = new Dispute { MatchId = match.MatchId, FiledByUserId = userId,
            Reason = reason.Trim(), EvidenceUrl = string.IsNullOrWhiteSpace(evidenceUrl) ? null : evidenceUrl.Trim() };
        db.Disputes.Add(dispute);
        match.Status = MatchStatus.Disputed;
        match.RejectedByUserId = userId;
        match.RejectedAt = DateTime.UtcNow;
        return dispute;
    }

    private async Task Finalize(Match match, int score1, int score2)
    {
        Scores(score1, score2);
        if (match.Player1Id == null || match.Player2Id == null || match.Player1Id == match.Player2Id)
            throw Conflict("A competitive result requires two distinct participants.");
        var winnerId = Winner(match, score1, score2);
        if (await db.TournamentSettlements.AnyAsync(s => s.TournamentId == match.Bracket.TournamentId))
            throw Conflict("Tournament has already settled.");

        if (match.Round < match.Bracket.TotalRounds)
            await Advance(match, winnerId);
        else
        {
            if (match.Round != match.Bracket.TotalRounds || match.MatchNumber != 1 || match.NextMatchId != null ||
                await db.Matches.CountAsync(m => m.BracketId == match.BracketId && m.Round == match.Round) != 1 ||
                await db.Brackets.CountAsync(b => b.TournamentId == match.Bracket.TournamentId) != 1)
                throw Conflict("Invalid tournament final topology.");
            // Final settlement is forbidden while another branch has an open dispute.
            if (await db.Disputes.AnyAsync(d => d.Match.BracketId == match.BracketId &&
                d.MatchId != match.MatchId && (d.Status == DisputeStatus.Open || d.Status == DisputeStatus.Reviewing)))
                throw Conflict("Tournament has unresolved disputes.");
            await Settle(match, winnerId);
        }
        match.Player1Score = score1;
        match.Player2Score = score2;
        match.WinnerId = winnerId;
        match.Status = MatchStatus.Completed;
        match.FinalizedAt = DateTime.UtcNow;
    }

    private async Task Advance(Match match, int winnerId, bool preserveExisting = false)
    {
        if (match.NextMatchId == null) throw Conflict("Non-final match has no downstream match.");
        var next = await db.Matches.SingleOrDefaultAsync(m => m.MatchId == match.NextMatchId)
            ?? throw Conflict("Downstream match is missing.");
        if (next.BracketId != match.BracketId || next.Round != match.Round + 1 ||
            next.MatchNumber != (match.MatchNumber + 1) / 2)
            throw Conflict("Invalid downstream bracket topology.");
        var slot1 = match.MatchNumber % 2 == 1;
        var feeders = await db.Matches.Where(m => m.NextMatchId == next.MatchId).ToListAsync();
        if (feeders.Count(m => m.MatchNumber % 2 == match.MatchNumber % 2) != 1)
            throw Conflict("Downstream slot has ambiguous provenance.");
        var source = slot1 ? next.Player1SourceMatchId : next.Player2SourceMatchId;
        var current = slot1 ? next.Player1Id : next.Player2Id;
        var other = slot1 ? next.Player2Id : next.Player1Id;
        if (source != match.MatchId || (current != null && current != match.WinnerId && current != winnerId))
            throw Conflict("Downstream slot does not belong to this result.");
        if (other == winnerId) throw Conflict("Winner cannot occupy both downstream slots.");
        if (preserveExisting)
        {
            if (current != winnerId)
                throw Conflict("Downstream slot does not contain the authoritative winner.");
            return;
        }
        if (next.Status != MatchStatus.Pending && next.Status != MatchStatus.InProgress ||
            next.ProposalId != null || next.Player1Score != null || next.Player2Score != null ||
            next.WinnerId != null || next.FinalizedAt != null ||
            await db.Disputes.AnyAsync(d => d.MatchId == next.MatchId))
            throw Conflict("Downstream play has progressed; automatic correction is unsafe.");
        if (slot1) next.Player1Id = winnerId;
        else next.Player2Id = winnerId;
        if (next.Player1Id != null && next.Player2Id != null) next.Status = MatchStatus.InProgress;
    }

    private async Task Settle(Match match, int winnerId)
    {
        var tournament = match.Bracket.Tournament;
        if (tournament.PrizePool < 0) throw Conflict("Prize pool cannot be negative.");
        var settlement = new TournamentSettlement { TournamentId = tournament.TournamentId,
            MatchId = match.MatchId, WinnerId = winnerId, Amount = tournament.PrizePool, SettledAt = DateTime.UtcNow };
        if (tournament.PrizePool > 0)
        {
            await db.LockWalletAsync(winnerId);
            var wallet = await db.Wallets.SingleOrDefaultAsync(w => w.UserId == winnerId)
                ?? throw Conflict("Winner wallet is missing; settlement cannot complete.");
            wallet.Balance += tournament.PrizePool;
            settlement.Transaction = new Transaction { WalletId = wallet.WalletId,
                Amount = tournament.PrizePool, Unit = TransactionUnit.Pkr, Type = TransactionType.PrizePayout,
                Description = $"Won {tournament.Title} — Prize Pool Payout" };
        }
        if (!string.IsNullOrEmpty(tournament.TargetInstitution))
        {
            await db.LockUserAsync(winnerId);
            var winner = await db.Users.SingleAsync(u => u.UserId == winnerId);
            winner.CampusChampionCount++;
        }
        db.TournamentSettlements.Add(settlement);
        tournament.Status = TournamentStatus.Completed;
    }
}
