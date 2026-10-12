using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using VaultBackend.Data;
using VaultBackend.Models;
using Xunit;

namespace VaultBackend.Tests;

public sealed class PostgresSchemaIsolationTests
{
    private static readonly string[] MigrationIds =
    [
        "20261008231309_InitialPostgres",
        "20261011220437_PostgresMatchIntegrity",
        "20261011230000_PostgresActivateSafeLegacyFinals"
    ];

    [Fact]
    public void MigrationSql_UsesOnlyApplicationSchema_IncludingHistoryAndRollback()
    {
        using var db = new PostgresDesignTimeFactory().CreateDbContext([]);
        Assert.Equal(MigrationIds, db.Database.GetMigrations());
        Assert.Equal("vault_app", db.Model.GetDefaultSchema());
        Assert.All(db.Model.GetEntityTypes(), entity => Assert.Equal("vault_app", entity.GetSchema()));
        var migrator = db.GetService<IMigrator>();
        var up = migrator.GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        var down = migrator.GenerateScript(MigrationIds[^1], "0");
        Assert.Contains("vault_app.\"__EFMigrationsHistory\"", up);
        Assert.Contains("vault_app.\"__EFMigrationsHistory\"", down);
        foreach (var sql in new[] { up, down })
            Assert.DoesNotMatch("(?i)\\bvault\\b", sql);
    }

    [Fact]
    public async Task DeploymentScripts_ReferenceOnlyApplicationSchema()
    {
        foreach (var name in new[] { "demo-database-guard.sql", "runtime-role.sql" })
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "deployment", name));
            Assert.Contains("vault_app", sql);
            Assert.DoesNotMatch("(?i)\\bvault\\b", sql);
        }
    }

    // All managed-looking objects below are synthetic fixtures in a newly created local
    // database. Never point VAULT_TEST_POSTGRES at a hosted project.
    [PostgresFact]
    public async Task FreshInstall_PreservesProtectedVaultObjectsAndPermissions()
    {
        var adminString = Environment.GetEnvironmentVariable("VAULT_TEST_POSTGRES")!;
        var suffix = Guid.NewGuid().ToString("N");
        var database = "vault_test_schema_" + suffix;
        var managed = "managed_" + suffix;
        var owner = "owner_" + suffix;
        var runtime = "runtime_" + suffix;
        await using var admin = new NpgsqlConnection(adminString);
        await admin.OpenAsync();
        await Execute(admin, $"CREATE DATABASE \"{database}\"");
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(adminString)
                { Database = database, Pooling = false }.ConnectionString;
            await using var setup = new NpgsqlConnection(connectionString);
            await setup.OpenAsync();
            await Execute(setup, $"""
                CREATE ROLE {managed} NOLOGIN;
                CREATE ROLE {owner} NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
                CREATE SCHEMA vault AUTHORIZATION {managed};
                SET ROLE {managed};
                REVOKE ALL ON SCHEMA vault FROM PUBLIC;
                CREATE TABLE vault.secrets (id integer PRIMARY KEY, secret text NOT NULL);
                INSERT INTO vault.secrets VALUES (1, 'synthetic sentinel');
                CREATE VIEW vault.decrypted_secrets AS SELECT id, secret FROM vault.secrets;
                GRANT USAGE ON SCHEMA vault TO {managed};
                GRANT SELECT ON vault.secrets, vault.decrypted_secrets TO {managed};
                RESET ROLE;
                GRANT CREATE ON DATABASE "{database}" TO {owner};
                """);
            var before = await Snapshot(setup);
            Assert.Equal(false, await Scalar(setup,
                $"SELECT has_schema_privilege('{owner}', 'vault', 'CREATE')"));
            Assert.Equal(false, await Scalar(setup,
                $"SELECT has_schema_privilege('{owner}', 'vault', 'USAGE')"));

            await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>()
                .UseNpgsql(connectionString, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "vault_app"))
                .Options);
            await db.Database.OpenConnectionAsync();
#pragma warning disable EF1002 // Generated role identifier; confined to the disposable test database.
            await db.Database.ExecuteSqlRawAsync($"SET ROLE {owner}");
#pragma warning restore EF1002
            Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
            await db.Database.MigrateAsync();
            await db.Database.MigrateAsync(); // A second application must be a no-op.
            Assert.Equal(MigrationIds, await db.Database.GetAppliedMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal("vault_app", await Scalar(setup, """
                SELECT string_agg(n.nspname, ',' ORDER BY n.nspname)
                FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relname = '__EFMigrationsHistory'
                """));

            var deployment = Path.Combine(AppContext.BaseDirectory, "deployment");
            var guards = await File.ReadAllTextAsync(Path.Combine(deployment, "demo-database-guard.sql"));
            await db.Database.ExecuteSqlRawAsync(guards);
            await db.Database.ExecuteSqlRawAsync(guards);
            var grants = (await File.ReadAllTextAsync(Path.Combine(deployment, "runtime-role.sql")))
                .Replace("vault_demo", runtime).Replace("DATABASE postgres", $"DATABASE \"{database}\"");
            await Execute(setup, grants);
            await Execute(setup, grants);
            Assert.Equal(before, await Snapshot(setup));

            // Use the restricted identity on the same physical connection, without
            // granting it membership in the migration or managed-object owner roles.
            await db.Database.ExecuteSqlRawAsync("RESET ROLE");
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"SET ROLE {runtime}");
#pragma warning restore EF1002
            db.Users.Add(new User { Username = "schema-test", Email = "schema@example.invalid", Wallet = new Wallet() });
            await db.SaveChangesAsync();
            Assert.Single(await db.Users.ToListAsync());
            Assert.Single(await db.Wallets.ToListAsync());
            var denied = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE vault_app.\"Wallets\" SET \"Balance\" = 1"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
            Assert.Equal(false, await Scalar(setup,
                $"SELECT has_schema_privilege('{runtime}', 'vault', 'USAGE')"));
            Assert.Equal(before, await Snapshot(setup));
        }
        finally
        {
            // This random database was created above by this test; no schema cleanup
            // or privilege changes are ever sent to an existing database.
            await Execute(admin, $"DROP DATABASE \"{database}\" WITH (FORCE)");
            await Execute(admin, $"DROP ROLE IF EXISTS {runtime}, {owner}, {managed}");
        }
    }

    private static async Task Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> Scalar(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<string> Snapshot(NpgsqlConnection connection) =>
        (string)(await Scalar(connection, """
            SELECT jsonb_build_object(
                'schema', (SELECT to_jsonb(n) FROM pg_namespace n WHERE nspname = 'vault'),
                'objects', (SELECT jsonb_agg(to_jsonb(c) ORDER BY c.oid)
                    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'vault'),
                'columns', (SELECT jsonb_agg(to_jsonb(a) ORDER BY a.attrelid, a.attnum)
                    FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid
                    JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'vault'),
                'view', pg_get_viewdef('vault.decrypted_secrets'::regclass),
                'indexes', (SELECT jsonb_agg(indexdef ORDER BY indexname) FROM pg_indexes WHERE schemaname = 'vault'),
                'data', (SELECT jsonb_agg(to_jsonb(s) ORDER BY id) FROM vault.secrets s)
            )::text
            """))!;
}
