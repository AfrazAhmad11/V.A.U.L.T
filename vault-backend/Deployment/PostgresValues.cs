using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace VaultBackend.Deployment;

public static class PostgresValues
{
    public static void Validate(DbContext db)
    {
        db.ChangeTracker.DetectChanges();
        foreach (var entry in db.ChangeTracker.Entries().Where(e =>
            e.State is EntityState.Added or EntityState.Modified))
        foreach (var property in entry.Properties.Where(p => entry.State == EntityState.Added || p.IsModified))
        {
            // PostgreSQL numeric(18,2) otherwise rounds extra fractional digits silently.
            if (property.CurrentValue is decimal amount &&
                (decimal.Round(amount, 2) != amount || amount >= 10000000000000000m || amount <= -10000000000000000m))
                throw new ValidationException("Money values must fit numeric(18,2) without rounding.");
            if (property.CurrentValue is DateTime timestamp)
            {
                if (timestamp.Kind == DateTimeKind.Unspecified)
                    throw new ValidationException("Timestamps require UTC or an explicit offset.");
                property.CurrentValue = timestamp.ToUniversalTime();
            }
        }
    }
}
