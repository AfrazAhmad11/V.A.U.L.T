using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using VaultBackend.Models;

namespace VaultBackend.Deployment;

public sealed class PublicDemoViolationException : Exception;

public sealed class PublicDemoSaveGuard(IConfiguration configuration) : SaveChangesInterceptor
{
    private void Validate(DbContext? db)
    {
        if (db == null || !configuration.GetValue<bool>("Demo:Public")) return;
        db.ChangeTracker.DetectChanges();
        foreach (var entry in db.ChangeTracker.Entries().Where(e =>
            e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            if (entry.Entity is User user && entry.State == EntityState.Added)
            {
                user.IsInstitutionVerified = false;
                if (user.Role != UserRole.Player) throw new PublicDemoViolationException();
            }
            if (entry.Entity is Transaction ||
                entry.Entity is Wallet w && (w.Balance != 0 || w.VaultPoints != 0 ||
                    entry.State == EntityState.Deleted ||
                    entry.State == EntityState.Modified &&
                    (entry.Property(nameof(Wallet.Balance)).IsModified ||
                     entry.Property(nameof(Wallet.VaultPoints)).IsModified)) ||
                entry.Entity is Tournament t && (t.EntryFee != 0 || t.PrizePool != 0))
                throw new PublicDemoViolationException();
        }
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        Validate(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Validate(eventData.Context);
        return ValueTask.FromResult(result);
    }
}
