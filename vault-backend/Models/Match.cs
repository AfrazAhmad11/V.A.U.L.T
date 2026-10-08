using System.ComponentModel.DataAnnotations;

namespace VaultBackend.Models
{
    public enum MatchStatus { Pending, InProgress, Completed, Disputed, AwaitingConfirmation }

    public class Match
    {
        [Key]
        public int MatchId { get; set; }
        public int BracketId { get; set; }
        public int Round { get; set; }          // 1 = first round, 2 = quarter, etc.
        public int MatchNumber { get; set; }    // Position within the round

        // Players (nullable — byes or not yet determined)
        public int? Player1Id { get; set; }
        public int? Player2Id { get; set; }
        public int? WinnerId { get; set; }

        // Scores
        public int? Player1Score { get; set; }
        public int? Player2Score { get; set; }

        // Pending claims are separate from authoritative scores.
        public int? ReportedByUserId { get; set; }
        public int? ProposedPlayer1Score { get; set; }
        public int? ProposedPlayer2Score { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public Guid? ProposalId { get; set; }
        public int? ConfirmedByUserId { get; set; }
        public DateTime? ConfirmedAt { get; set; }
        public int? RejectedByUserId { get; set; }
        public DateTime? RejectedAt { get; set; }
        public DateTime? FinalizedAt { get; set; }
        public int? Player1SourceMatchId { get; set; }
        public int? Player2SourceMatchId { get; set; }

        // Status
        public MatchStatus Status { get; set; } = MatchStatus.Pending;

        // Links to next match (for bracket progression)
        public int? NextMatchId { get; set; }

        // Navigation
        public Bracket Bracket { get; set; } = null!;
        public User? Player1 { get; set; }
        public User? Player2 { get; set; }
        public User? Winner { get; set; }
        public Match? NextMatch { get; set; }
        public ICollection<Dispute> Disputes { get; set; } = new List<Dispute>();
    }
}
