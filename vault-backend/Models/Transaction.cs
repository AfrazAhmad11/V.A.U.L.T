using System.ComponentModel.DataAnnotations;

namespace VaultBackend.Models
{
    public enum TransactionUnit { Pkr, VaultPoints }
    public enum TransactionType { EntryFee, PrizePayout, Refund, Deposit, Convert, Purchase }

    public class Transaction
    {
        [Key]
        public int TransactionId { get; set; }
        public int WalletId { get; set; }
        // Amount is always interpreted according to Unit. Legacy Deposit, EntryFee, Refund,
        // and PrizePayout rows are Pkr; legacy Purchase rows are VaultPoints. Convert rows
        // record the PKR amount spent.
        public decimal Amount { get; set; }
        public TransactionUnit Unit { get; set; } = TransactionUnit.Pkr;
        public TransactionType Type { get; set; }
        public string Description { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public Wallet Wallet { get; set; } = null!;
    }
}
