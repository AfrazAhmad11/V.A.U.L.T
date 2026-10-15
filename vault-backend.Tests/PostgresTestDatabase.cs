using Microsoft.EntityFrameworkCore;
using Npgsql;
using VaultBackend.Data;

namespace VaultBackend.Tests;

internal sealed class PostgresTestDatabase : IAsyncDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentBag<string> available = new();
    private static readonly System.Collections.Concurrent.ConcurrentBag<string> created = new();
    private readonly string database;
    private readonly bool needsCreate;
    private PostgresTestDatabase()
    {
        needsCreate = !available.TryTake(out var existing);
        database = existing ?? "vault_test_" + Guid.NewGuid().ToString("N");
    }
    private readonly string admin = Environment.GetEnvironmentVariable("VAULT_TEST_POSTGRES")
        ?? throw new InvalidOperationException("The complete suite requires VAULT_TEST_POSTGRES pointing at a disposable local PostgreSQL server.");
    public string ConnectionString => new NpgsqlConnectionStringBuilder(admin) { Database = database, Pooling = false }.ConnectionString;
    public PostgresDbContext Open() => new(new DbContextOptionsBuilder<PostgresDbContext>()
        .UseNpgsql(ConnectionString, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "vault_app")).Options);
    public static async Task<PostgresTestDatabase> Create(bool migrate = true)
    {
        var store = new PostgresTestDatabase();
        await using var connection = new NpgsqlConnection(store.admin);
        await connection.OpenAsync();
        if (store.needsCreate)
        {
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{store.database}\"", connection);
            await command.ExecuteNonQueryAsync();
            created.Add(store.database);
        }
        if (migrate)
        {
            await using var db = store.Open();
            await db.Database.MigrateAsync();
        }
        return store;
    }
    // Port test-only legacy SQL to quoted identifiers in the private schema.
    public static string QuoteSql(string sql)
    {
        sql = System.Text.RegularExpressions.Regex.Replace(sql, @"\b[A-Z][a-z][A-Za-z0-9]*\b", m => $"\"{m.Value}\"");
        foreach (var table in new[] { "Matches", "Brackets", "Tournaments", "Disputes", "TournamentSettlements", "Users", "Wallets", "Transactions", "TournamentRegistrations" })
            sql = sql.Replace($"\"{table}\"", $"vault_app.\"{table}\"");
        return sql;
    }
    public static string FailureTrigger(string table, string operation) => $"""
        CREATE FUNCTION vault_app.fail_write() RETURNS trigger LANGUAGE plpgsql AS
        $$ BEGIN RAISE EXCEPTION 'injected failure'; END $$;
        CREATE TRIGGER fail_write BEFORE {operation} ON vault_app."{table}"
        FOR EACH ROW EXECUTE FUNCTION vault_app.fail_write();
        """;
    public async ValueTask DisposeAsync()
    {
        await using var db = Open();
        await db.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS vault_app CASCADE");
        available.Add(database);
    }
    public static async Task Cleanup()
    {
        var admin = Environment.GetEnvironmentVariable("VAULT_TEST_POSTGRES")!;
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        while (created.TryTake(out var database))
        {
            await using var command = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", connection);
            await command.ExecuteNonQueryAsync();
        }
        available.Clear();
    }
}

[Xunit.CollectionDefinition("PostgresContracts")]
public sealed class PostgresContracts : Xunit.ICollectionFixture<PostgresCleanup> { }
public sealed class PostgresCleanup : Xunit.IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => PostgresTestDatabase.Cleanup();
}
