using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace VaultBackend.Data;

public sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(Environment.GetEnvironmentVariable("VAULT_SQLITE_CONNECTION")
                ?? "Data Source=vault.db").Options);
}

public sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<PostgresDbContext>
{
    public PostgresDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<PostgresDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("VAULT_MIGRATION_CONNECTION")
                ?? "Host=localhost;Database=vault_design_only;Username=postgres",
                pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "vault_app")).Options);
}
