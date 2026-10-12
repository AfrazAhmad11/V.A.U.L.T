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
                    $"SELECT 1 FROM vault_app.\"Tournaments\" WHERE \"TournamentId\" = {tournamentId} FOR UPDATE");
            db.ChangeTracker.Clear();
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    // Lock order: tournament, wallets in ascending UserId, then users. These must
    // run inside the caller's transaction; xmin also protects unrelated stale writers.
    public static Task LockWalletAsync(this AppDbContext db, int userId) =>
        LockAsync(db, "Wallets", userId);

    public static Task LockUserAsync(this AppDbContext db, int userId) =>
        LockAsync(db, "Users", userId);

    private static async Task LockAsync(AppDbContext db, string table, int userId)
    {
        if (!db.Database.IsNpgsql()) return;
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Row locks require an explicit transaction.");
        // Table is an internal constant; user IDs are parameters.
        if (table == "Wallets")
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM vault_app.\"Wallets\" WHERE \"UserId\" = {userId} FOR UPDATE");
        else
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM vault_app.\"Users\" WHERE \"UserId\" = {userId} FOR UPDATE");
    }
}
