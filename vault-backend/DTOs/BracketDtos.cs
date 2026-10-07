namespace VaultBackend.DTOs
{
    public class BracketResponseDto
    {
        public int BracketId { get; set; }
        public int TournamentId { get; set; }
        public string TournamentTitle { get; set; } = string.Empty;
        public int TotalRounds { get; set; }
        public DateTime CreatedAt { get; set; }
        public List<MatchResponseDto> Matches { get; set; } = new();
        public List<TournamentPlayerDto> Players { get; set; } = new();
    }

    public class TournamentPlayerDto
    {
        public int UserId { get; set; }
        public string Username { get; set; } = string.Empty;
        public string GameTag { get; set; } = string.Empty;
        public string Rank { get; set; } = string.Empty;
        public string? Institution { get; set; }
        public string City { get; set; } = string.Empty;
    }

    public class MatchResponseDto
    {
        public int MatchId { get; set; }
        public int Round { get; set; }
        public int MatchNumber { get; set; }
        public int? Player1Id { get; set; }
        public string? Player1Name { get; set; }
        public int? Player2Id { get; set; }
        public string? Player2Name { get; set; }
        public int? WinnerId { get; set; }
        public string? WinnerName { get; set; }
        public int? Player1Score { get; set; }
        public int? Player2Score { get; set; }
        public string Status { get; set; } = string.Empty;
        public int? NextMatchId { get; set; }
    }

    public class ReportMatchDto
    {
        [System.ComponentModel.DataAnnotations.Range(0, int.MaxValue)]
        public int Player1Score { get; set; }

        [System.ComponentModel.DataAnnotations.Range(0, int.MaxValue)]
        public int Player2Score { get; set; }
    }

    public class CreateDisputeDto
    {
        [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)]
        public int MatchId { get; set; }

        [System.ComponentModel.DataAnnotations.Required]
        [System.ComponentModel.DataAnnotations.StringLength(2000, MinimumLength = 5)]
        public string Reason { get; set; } = string.Empty;

        [System.ComponentModel.DataAnnotations.Url]
        [System.ComponentModel.DataAnnotations.StringLength(2000)]
        public string? EvidenceUrl { get; set; }
    }

    public class DisputeResponseDto
    {
        public int DisputeId { get; set; }
        public int MatchId { get; set; }
        public int FiledByUserId { get; set; }
        public string FiledByUsername { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public string? EvidenceUrl { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? Resolution { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ResolvedAt { get; set; }
    }

    public class ResolveDisputeDto
    {
        [System.ComponentModel.DataAnnotations.Required]
        [System.ComponentModel.DataAnnotations.StringLength(2000, MinimumLength = 3)]
        public string Resolution { get; set; } = string.Empty;

        public int? WinnerId { get; set; }
    }
}
