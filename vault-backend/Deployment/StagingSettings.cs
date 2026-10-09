using Npgsql;

namespace VaultBackend.Deployment;

public static class StagingSettings
{
    public static string PostgresConnection(string value, bool publicDemo)
    {
        var connection = new NpgsqlConnectionStringBuilder(value);
        if (publicDemo && (connection.SslMode != SslMode.VerifyFull ||
            connection.IncludeErrorDetail || connection.LogParameters))
            throw new InvalidOperationException(
                "Public demo PostgreSQL requires SSL Mode=VerifyFull and disabled error detail/parameter logging.");
        connection.MaxPoolSize = 5;
        connection.MinPoolSize = 0;
        connection.Pooling = true;
        connection.Timeout = 10;
        connection.CommandTimeout = 20;
        connection.ConnectionIdleLifetime = 60;
        connection.ConnectionPruningInterval = 10;
        connection.MaxAutoPrepare = 0;
        return connection.ConnectionString;
    }

    public static string FrontendOrigin(string? value, bool development)
    {
        value ??= development ? "http://localhost:5173" : null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "" ||
            uri.UserInfo != "" ||
            (development ? uri.Scheme is not ("http" or "https") :
                uri.Scheme != "https" || uri.IsLoopback))
            throw new InvalidOperationException("Frontend:Origin must be an exact HTTPS origin outside Development.");
        return uri.GetLeftPart(UriPartial.Authority);
    }
}
