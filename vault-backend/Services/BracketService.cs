using Microsoft.EntityFrameworkCore;
using VaultBackend.Data;
using VaultBackend.Models;

namespace VaultBackend.Services
{
    /// <summary>
    /// Builds deterministic single-elimination brackets using competitive seeding.
    /// Higher-ranked players are placed in opposite sections of the bracket so
    /// the strongest seeds cannot meet in the opening round.
    /// </summary>
    public class BracketService
    {
        private readonly AppDbContext _db;

        public BracketService(AppDbContext db)
        {
            _db = db;
        }

        public async Task<Bracket> GenerateSingleEliminationBracket(int tournamentId)
        {
            // Freeze membership while taking the seeding snapshot and starting play.
            await using var transaction = await _db.BeginTournamentTransactionAsync(tournamentId);
            var tournament = await _db.Tournaments
                .FirstOrDefaultAsync(t => t.TournamentId == tournamentId);

            if (tournament == null)
                throw new InvalidOperationException("Tournament not found");

            // The controller may have tracked this entity before the writer lock.
            await _db.Entry(tournament).ReloadAsync();
            if (tournament.Status == TournamentStatus.InProgress ||
                tournament.Status == TournamentStatus.Completed ||
                await _db.Brackets.AnyAsync(b => b.TournamentId == tournamentId))
            {
                throw new InvalidOperationException("Tournament bracket already generated");
            }

            var registrations = await _db.TournamentRegistrations
                .Include(r => r.User)
                .Where(r => r.TournamentId == tournamentId)
                .OrderByDescending(r => r.User.Rank)
                .ThenBy(r => r.RegisteredAt)
                .ThenBy(r => r.UserId)
                .ToListAsync();

            if (registrations.Count < 2)
                throw new InvalidOperationException("Minimum 2 players required for competitive seeding.");

            var players = registrations.Select(r => r.User).ToList();
            var playerCount = players.Count;

            var bracketSize = 1;
            while (bracketSize < playerCount)
                bracketSize *= 2;

            var totalRounds = (int)Math.Log2(bracketSize);

            var bracket = new Bracket
            {
                TournamentId = tournamentId,
                TotalRounds = totalRounds,
            };

            _db.Brackets.Add(bracket);
            await _db.SaveChangesAsync();

            var allMatches = new Dictionary<(int round, int matchNum), Match>();

            for (var round = totalRounds; round >= 1; round--)
            {
                var matchesInRound = (int)Math.Pow(2, totalRounds - round);
                for (var matchNumber = 1; matchNumber <= matchesInRound; matchNumber++)
                {
                    var match = new Match
                    {
                        BracketId = bracket.BracketId,
                        Round = round,
                        MatchNumber = matchNumber,
                        Status = MatchStatus.Pending,
                    };

                    allMatches[(round, matchNumber)] = match;
                    _db.Matches.Add(match);
                }
            }

            await _db.SaveChangesAsync();

            foreach (var ((round, matchNumber), match) in allMatches)
            {
                if (round >= totalRounds)
                    continue;

                var nextMatchNumber = (int)Math.Ceiling(matchNumber / 2.0);
                var next = allMatches[(round + 1, nextMatchNumber)];
                match.NextMatchId = next.MatchId;
                if (matchNumber % 2 == 1) next.Player1SourceMatchId = match.MatchId;
                else next.Player2SourceMatchId = match.MatchId;
            }

            await _db.SaveChangesAsync();

            // Convert seed numbers into bracket slots. For an eight-player field:
            // 1,8,4,5,2,7,3,6 -> opening matches 1v8, 4v5, 2v7, 3v6.
            // Missing seeds become byes, naturally awarding them to the strongest seeds.
            var seedOrder = BuildSeedOrder(bracketSize);
            var seededPlayers = seedOrder
                .Select(seed => seed <= playerCount ? (int?)players[seed - 1].UserId : null)
                .ToArray();

            var matchesInFirstRound = bracketSize / 2;
            for (var matchNumber = 1; matchNumber <= matchesInFirstRound; matchNumber++)
            {
                var match = allMatches[(1, matchNumber)];
                var slot1 = (matchNumber - 1) * 2;
                var slot2 = slot1 + 1;

                match.Player1Id = seededPlayers[slot1];
                match.Player2Id = seededPlayers[slot2];

                if (match.Player1Id != null && match.Player2Id == null)
                {
                    AutoAdvanceBye(match, allMatches, totalRounds, match.Player1Id.Value);
                }
                else if (match.Player1Id == null && match.Player2Id != null)
                {
                    AutoAdvanceBye(match, allMatches, totalRounds, match.Player2Id.Value);
                }
                else if (match.Player1Id != null && match.Player2Id != null)
                {
                    match.Status = MatchStatus.InProgress;
                }
                else
                {
                    // This should be impossible for a field normalized to the next
                    // power of two, but fail loudly if bracket construction regresses.
                    throw new InvalidOperationException("Invalid bracket: opening match contains two empty seeds.");
                }
            }

            tournament.Status = TournamentStatus.InProgress;
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();

            return bracket;
        }

        private static IReadOnlyList<int> BuildSeedOrder(int bracketSize)
        {
            if (bracketSize < 2 || (bracketSize & (bracketSize - 1)) != 0)
                throw new ArgumentOutOfRangeException(nameof(bracketSize), "Bracket size must be a power of two.");

            var order = new List<int> { 1, 2 };

            for (var size = 2; size < bracketSize; size *= 2)
            {
                var mirror = size * 2 + 1;
                order = order
                    .SelectMany(seed => new[] { seed, mirror - seed })
                    .ToList();
            }

            return order;
        }

        private static void AutoAdvanceBye(
            Match match,
            Dictionary<(int round, int matchNum), Match> allMatches,
            int totalRounds,
            int winnerId)
        {
            match.WinnerId = winnerId;
            match.Status = MatchStatus.Completed;
            AdvanceWinnerToNextRound(match, allMatches, totalRounds);
        }

        private static void AdvanceWinnerToNextRound(
            Match match,
            Dictionary<(int round, int matchNum), Match> allMatches,
            int totalRounds)
        {
            if (match.Round >= totalRounds || match.WinnerId == null)
                return;

            var nextMatchNumber = (int)Math.Ceiling(match.MatchNumber / 2.0);
            if (!allMatches.TryGetValue((match.Round + 1, nextMatchNumber), out var nextMatch))
                return;

            if (match.MatchNumber % 2 == 1)
                nextMatch.Player1Id = match.WinnerId;
            else
                nextMatch.Player2Id = match.WinnerId;

            if (nextMatch.Player1Id != null && nextMatch.Player2Id != null)
                nextMatch.Status = MatchStatus.InProgress;
        }
    }
}
