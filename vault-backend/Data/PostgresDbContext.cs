using Microsoft.EntityFrameworkCore;
using VaultBackend.Models;

namespace VaultBackend.Data;

// Separate context identity keeps SQLite migrations out of PostgreSQL.
public sealed class PostgresDbContext(DbContextOptions<PostgresDbContext> options)
    : AppDbContext(options)
{
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Deployment.PostgresValues.Validate(this);
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Deployment.PostgresValues.Validate(this);
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        // Never expose password hashes/ledger tables through Supabase's public Data API.
        modelBuilder.HasDefaultSchema("vault_app");
        modelBuilder.Entity<Wallet>().Property<uint>("xmin").IsRowVersion();
    }
}
