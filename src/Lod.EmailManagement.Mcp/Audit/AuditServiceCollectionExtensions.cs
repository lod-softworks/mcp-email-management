using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Service registration and startup initialization helpers for configurable SQLite EF Core audit logging.
/// </summary>
public static class AuditServiceCollectionExtensions
{
    public static IServiceCollection AddConfiguredAuditLogging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<AuditLoggingOptions>(configuration.GetSection(AuditLoggingOptions.SectionName));

        services.AddDbContextFactory<AuditLogDbContext>((serviceProvider, dbOptions) =>
        {
            IConfiguration currentConfig = serviceProvider.GetRequiredService<IConfiguration>();
            AuditLoggingOptions options = serviceProvider
                .GetRequiredService<IOptionsMonitor<AuditLoggingOptions>>()
                .CurrentValue;

            string? connectionString = options.ResolveConnectionString(currentConfig);
            dbOptions.UseSqlite(string.IsNullOrWhiteSpace(connectionString)
                ? "Data Source=:memory:"
                : connectionString);
        });

        services.AddSingleton<AuditDatabaseInitializer>();
        services.AddSingleton<IAuditLogService, EfCoreAuditLogService>();
        return services;
    }

    public static async Task InitializeAuditDatabase(
        this WebApplication app,
        CancellationToken cancellationToken = default)
    {
        AuditDatabaseInitializer initializer = app.Services.GetRequiredService<AuditDatabaseInitializer>();
        await initializer.Initialize(cancellationToken);
    }
}
