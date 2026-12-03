using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using VaultBackend.Data;
using VaultBackend.Services;
using VaultBackend.Hubs;
using VaultBackend.Deployment;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
var publicDemo = builder.Configuration.GetValue<bool>("Demo:Public");
var development = builder.Environment.IsDevelopment();
var provider = builder.Configuration["Database:Provider"] ?? "Sqlite";
var frontendOrigin = StagingSettings.FrontendOrigin(builder.Configuration["Frontend:Origin"], development);
if (!development && (!publicDemo || !provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Hosted environments require Demo:Public=true and Database:Provider=Postgres.");
if (publicDemo && (builder.Configuration.GetValue<bool>("Payments:EnableMockMode") ||
    !string.IsNullOrWhiteSpace(builder.Configuration["Stripe:SecretKey"])))
    throw new InvalidOperationException("Public demo must not configure Stripe or mock payments.");
if (Environment.GetEnvironmentVariable("PORT") is { } renderPort)
{
    if (!int.TryParse(renderPort, out var port) || port is < 1024 or > 65535)
        throw new InvalidOperationException("PORT must be an unprivileged TCP port.");
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

var jwtKey = builder.Configuration["Jwt:Key"];
if (string.IsNullOrWhiteSpace(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < 32 ||
    jwtKey.StartsWith("VaultSuperSecret", StringComparison.Ordinal))
{
    throw new InvalidOperationException(
        "JWT signing key is not configured. Set Jwt:Key with .NET User Secrets or the Jwt__Key environment variable (minimum 32 characters).");
}

builder.Services.AddSingleton<PublicDemoSaveGuard>();
if (provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
{
    var connection = StagingSettings.PostgresConnection(
        builder.Configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Database connection is required."), publicDemo);
    if (publicDemo)
    {
        var certificateBase64 = builder.Configuration["Database:RootCertificateBase64"];
        if (string.IsNullOrWhiteSpace(certificateBase64))
            throw new InvalidOperationException("The PostgreSQL root certificate is required for a public deployment.");
        byte[] certificateBytes;
        try { certificateBytes = Convert.FromBase64String(certificateBase64); }
        catch (FormatException) { throw new InvalidOperationException("The PostgreSQL root certificate is invalid."); }
        var expectedHash = builder.Configuration["Database:RootCertificateSha256"];
        var actualHash = Convert.ToHexString(SHA256.HashData(certificateBytes));
        if (string.IsNullOrWhiteSpace(expectedHash) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(actualHash.ToUpperInvariant()),
                Encoding.ASCII.GetBytes(expectedHash.ToUpperInvariant())))
            throw new InvalidOperationException("The PostgreSQL root certificate fingerprint is invalid.");
        var certificatePem = Encoding.UTF8.GetString(certificateBytes);
        using var certificate = X509Certificate2.CreateFromPem(certificatePem);
        if (certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow ||
            certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
            throw new InvalidOperationException("The PostgreSQL root certificate is outside its validity period.");
        var certificatePath = Path.Combine(Path.GetTempPath(), "vault-supabase-root-ca.pem");
        File.WriteAllBytes(certificatePath, certificateBytes);
        var connectionBuilder = new Npgsql.NpgsqlConnectionStringBuilder(connection)
        {
            RootCertificate = certificatePath
        };
        connection = connectionBuilder.ConnectionString;
    }
    builder.Services.AddDbContext<PostgresDbContext>((services, options) => options
        .UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "vault_app"))
        .AddInterceptors(services.GetRequiredService<PublicDemoSaveGuard>()));
    builder.Services.AddScoped<AppDbContext>(services => services.GetRequiredService<PostgresDbContext>());
}
else if (provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddDbContext<AppDbContext>((services, options) => options
        .UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection"))
        .AddInterceptors(services.GetRequiredService<PublicDemoSaveGuard>()));
else
    throw new InvalidOperationException("Unknown Database:Provider.");

// ─── JWT Authentication ───────────────────────────────────────
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtKey))
        };
    });

// ─── Services ─────────────────────────────────────────────────
builder.Services.AddScoped<JwtService>();
builder.Services.AddScoped<BracketService>();
builder.Services.AddScoped<MatchResultService>();
builder.Services.AddMemoryCache();
builder.Services.AddControllers(options => options.Filters.Add<PublicDemoFilter>());
builder.Services.AddSignalR();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    // A bounded instance-wide budget avoids trusting arbitrary forwarded IP headers.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        context.Request.Path == "/health/live"
        ? RateLimitPartition.GetNoLimiter<string>("liveness")
        :
        RateLimitPartition.GetFixedWindowLimiter(
            context.Request.Path.StartsWithSegments("/api/auth") ? "auth" : "api",
            partition => new FixedWindowRateLimiterOptions
            {
                PermitLimit = partition == "auth" ? 12 : 240,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

// ─── CORS (allow React dev server) ────────────────────────────
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins(frontendOrigin)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

var app = builder.Build();

if (!development)
    app.UseExceptionHandler(handler => handler.Run(async context =>
    {
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new { code = "internal_error" });
    }));
app.UseMiddleware<DatabaseErrorsMiddleware>();

// ─── Middleware Pipeline ──────────────────────────────────────
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("AllowFrontend");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHub<TournamentHub>("/tournamentHub");
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" }));
app.MapGet("/health/ready", async (AppDbContext db, CancellationToken ct) =>
{
    try
    {
        // Also verifies schema/role permissions, not merely TCP connectivity.
        if ((await db.Database.GetPendingMigrationsAsync(ct)).Any())
            return Results.Json(new { status = "unavailable" }, statusCode: 503);
        await db.Tournaments.AsNoTracking().Select(t => t.TournamentId).Take(1).ToListAsync(ct);
        return Results.Ok(new { status = "ready" }) as IResult;
    }
    catch
    {
        return Results.Json(new { status = "unavailable" }, statusCode: 503);
    }
});
app.MapGet("/api/deployment", () => new { publicDemo, moneyEnabled = !publicDemo });

app.Run();

public partial class Program;
