using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace VaultBackend.Data;

public static class TournamentTransactions
{
    public static async Task<IDbContextTransaction> BeginTournamentTransactionAsync(
        this AppDbContext db, int tournamentId)
    {
        var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            // SQLite already acquires its writer lock. PostgreSQL needs a row lock
            // shared by join, capacity edit, cancellation and bracket generation.
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM vault.\"Tournaments\" WHERE \"TournamentId\" = {tournamentId} FOR UPDATE");
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}
