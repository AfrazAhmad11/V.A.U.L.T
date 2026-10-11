using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace VaultBackend.Deployment;

public sealed class DatabaseErrorsMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try { await next(context); }
        catch (System.ComponentModel.DataAnnotations.ValidationException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new { code = "invalid_persisted_value" });
        }
        catch (PublicDemoViolationException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 403;
            await context.Response.WriteAsJsonAsync(new { code = "demo_money_disabled" });
        }
        catch (DbUpdateConcurrencyException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 409;
            await context.Response.WriteAsJsonAsync(new { code = "stale_state", message = "Refresh before trying again." });
        }
        catch (DbUpdateException e) when (!context.Response.HasStarted &&
            e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            context.Response.StatusCode = 409;
            await context.Response.WriteAsJsonAsync(new { code = "duplicate_record" });
        }
        catch (Exception e) when (!context.Response.HasStarted && IsTransient(e))
        {
            // Never automatically retry commands: a disconnected commit may have succeeded.
            context.Response.StatusCode = 503;
            context.Response.Headers.RetryAfter = "10";
            await context.Response.WriteAsJsonAsync(new
            {
                code = "database_unavailable",
                message = "Database temporarily unavailable. Refresh to check the outcome before retrying a change."
            });
        }
    }

    private static bool IsTransient(Exception e) =>
        e is NpgsqlException { IsTransient: true } || e is TimeoutException ||
        e is DbUpdateException { InnerException: NpgsqlException { IsTransient: true } } ||
        e is InvalidOperationException { InnerException: not null } && IsTransient(e.InnerException);
}
