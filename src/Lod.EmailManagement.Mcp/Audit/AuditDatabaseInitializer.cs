using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Ensures the SQLite database directory exists and optionally applies pending EF Core migrations at startup.
/// </summary>
public sealed class AuditDatabaseInitializer(
    IDbContextFactory<AuditLogDbContext> dbContextFactory,
    IOptionsMonitor<AuditLoggingOptions> auditOptions,
    IConfiguration configuration,
    ILogger<AuditDatabaseInitializer> logger)
{
    public static void EnsureDirectoryExists(string connectionString, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        SqliteConnectionStringBuilder builder = new(connectionString);
        if (builder.Mode == SqliteOpenMode.Memory)
        {
            return;
        }

        string dataSource = builder.DataSource;
        if (string.IsNullOrWhiteSpace(dataSource)
            || string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase)
            || dataSource.StartsWith("file::memory:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string fullPath = Path.GetFullPath(dataSource);
        string? directory = Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
            logger.LogInformation("Created audit database directory '{Directory}'.", directory);
        }
    }

    public async Task Initialize(CancellationToken cancellationToken = default)
    {
        AuditLoggingOptions options = auditOptions.CurrentValue;
        if (!options.Enabled)
        {
            logger.LogDebug("Audit database initialization skipped because AuditLogging:Enabled is false.");
            return;
        }

        string? connectionString = options.ResolveConnectionString(configuration);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogWarning("AuditLogging:Enabled is true, but no connection string is configured under AuditLogging:ConnectionString or ConnectionStrings:AuditLog.");
            return;
        }

        EnsureDirectoryExists(connectionString, logger);

        if (!options.AutoMigrate)
        {
            logger.LogInformation("Audit database directory ensured; skipping automatic migration because AuditLogging:AutoMigrate is false.");
            return;
        }

        await using AuditLogDbContext dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await dbContext.Database.MigrateAsync(cancellationToken);
        logger.LogInformation("Audit database migrations applied successfully.");
    }
}
