namespace VaultBackend.Models;

// One durable settlement identity per tournament, including zero-prize tournaments.
public class TournamentSettlement
{
    public int TournamentId { get; set; }
    public int? MatchId { get; set; }
    public int? WinnerId { get; set; }
    public decimal? Amount { get; set; }
    public DateTime SettledAt { get; set; }
    public bool IsLegacy { get; set; }
    public int? TransactionId { get; set; }
    public Transaction? Transaction { get; set; }
}
