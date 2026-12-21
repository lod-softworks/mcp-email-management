using Lod.EmailManagement.Mcp.Audit;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class AuditDatabaseInitializerTests
{
    [Fact]
    public async Task Initialize_CreatesNestedDirectoryAndAppliesMigrationsCleanly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lod-email-audit-init-{Guid.NewGuid():N}");
        string nestedDir = Path.Combine(tempRoot, "level1", "level2", "db");
        string dbPath = Path.Combine(nestedDir, "audit.db");
        string connectionString = $"Data Source={dbPath}";

        try
        {
            Assert.False(Directory.Exists(nestedDir));

            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuditLogging:Enabled"] = "true",
                    ["AuditLogging:ConnectionString"] = connectionString,
                    ["AuditLogging:AutoMigrate"] = "true"
                })
                .Build();

            ServiceCollection services = new();
            services.AddLogging();
            services.AddSingleton(configuration);
            services.AddConfiguredAuditLogging(configuration);

            await using ServiceProvider provider = services.BuildServiceProvider();
            AuditDatabaseInitializer initializer = provider.GetRequiredService<AuditDatabaseInitializer>();

            await initializer.Initialize();

            Assert.True(Directory.Exists(nestedDir));
            Assert.True(File.Exists(dbPath));

            IDbContextFactory<AuditLogDbContext> factory = provider.GetRequiredService<IDbContextFactory<AuditLogDbContext>>();
            await using AuditLogDbContext dbContext = await factory.CreateDbContextAsync();
            IEnumerable<string> pendingMigrations = await dbContext.Database.GetPendingMigrationsAsync();
            Assert.Empty(pendingMigrations);
            Assert.False(dbContext.Database.HasPendingModelChanges());

            dbContext.ToolAuditLogs.Add(new ToolAuditLogEntry
            {
                TimestampUtc = DateTime.UtcNow,
                ToolName = "list_mailboxes",
                Outcome = AuditConstants.Outcomes.Allowed,
                DurationMs = 5
            });
            await dbContext.SaveChangesAsync();
            Assert.Equal(1, await dbContext.ToolAuditLogs.CountAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void EnsureDirectoryExists_SkipsInMemoryConnections()
    {
        AuditDatabaseInitializer.EnsureDirectoryExists("Data Source=:memory:", NullLogger.Instance);
        AuditDatabaseInitializer.EnsureDirectoryExists("Data Source=file::memory:?cache=shared", NullLogger.Instance);
        AuditDatabaseInitializer.EnsureDirectoryExists("Data Source=mem;Mode=Memory", NullLogger.Instance);
    }
}
