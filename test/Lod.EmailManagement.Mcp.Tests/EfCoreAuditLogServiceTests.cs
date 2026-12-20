using Lod.EmailManagement.Mcp.Audit;
using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class EfCoreAuditLogServiceTests
{
    [Fact]
    public async Task RecordAndQuery_FiltersAndOrdersDescending_AndRespectsToggles()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lod-email-audit-svc-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempRoot, "nested", "audit.db");
        string connectionString = $"Data Source={dbPath}";

        try
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AuditLogging:Enabled"] = "true",
                    ["AuditLogging:ConnectionString"] = connectionString,
                    ["AuditLogging:LogToolCalls"] = "true",
                    ["AuditLogging:LogUiAccess"] = "true",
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

            IAuditLogService auditService = provider.GetRequiredService<IAuditLogService>();
            Assert.True(auditService.IsEnabled);

            DateTime baseTime = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            await auditService.RecordToolCall(new ToolAuditLogEntry
            {
                TimestampUtc = baseTime,
                ClientId = "mcp_a",
                ClientName = "Client A",
                ToolName = "list_mailboxes",
                Outcome = AuditConstants.Outcomes.Allowed,
                DurationMs = 12
            });
            await auditService.RecordToolCall(new ToolAuditLogEntry
            {
                TimestampUtc = baseTime.AddSeconds(10),
                ClientId = "mcp_b",
                ClientName = "Client B",
                ToolName = "send_email",
                MailboxId = "work",
                Outcome = AuditConstants.Outcomes.DeniedMailbox,
                DurationMs = 3,
                ErrorMessage = "Denied"
            });

            IReadOnlyList<ToolAuditLogEntry> allTools = await auditService.GetRecentToolLogs();
            Assert.Equal(2, allTools.Count);
            Assert.Equal("send_email", allTools[0].ToolName);
            Assert.Equal("list_mailboxes", allTools[1].ToolName);

            IReadOnlyList<ToolAuditLogEntry> filteredTools = await auditService.GetRecentToolLogs(
                clientId: "mcp_b",
                outcome: AuditConstants.Outcomes.DeniedMailbox);
            Assert.Single(filteredTools);
            Assert.Equal("work", filteredTools[0].MailboxId);

            await auditService.RecordUiAccess(new UiAuditLogEntry
            {
                TimestampUtc = baseTime,
                UserEmail = "owner@outlook.com",
                Action = AuditConstants.UiActions.PageView,
                Path = "/clients",
                HttpMethod = "GET",
                StatusCode = 200,
                Outcome = AuditConstants.Outcomes.Allowed
            });
            await auditService.RecordUiAccess(new UiAuditLogEntry
            {
                TimestampUtc = baseTime.AddSeconds(5),
                UserEmail = "owner@outlook.com",
                Action = AuditConstants.UiActions.ClientDeleted,
                Path = "/clients",
                HttpMethod = "POST",
                StatusCode = 302,
                Outcome = AuditConstants.Outcomes.Allowed,
                TargetClientId = "mcp_a"
            });

            IReadOnlyList<UiAuditLogEntry> allUi = await auditService.GetRecentUiLogs();
            Assert.Equal(2, allUi.Count);
            Assert.Equal(AuditConstants.UiActions.ClientDeleted, allUi[0].Action);

            IReadOnlyList<UiAuditLogEntry> filteredUi = await auditService.GetRecentUiLogs(
                userEmail: "owner@outlook.com",
                action: AuditConstants.UiActions.PageView);
            Assert.Single(filteredUi);
            Assert.Equal("/clients", filteredUi[0].Path);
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
    public async Task AddConfiguredAuditLogging_UsesNoOpWhenDisabledOrMissingConnectionString()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AuditLogging:Enabled"] = "false",
                ["AuditLogging:ConnectionString"] = ""
            })
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddConfiguredAuditLogging(configuration);

        await using ServiceProvider provider = services.BuildServiceProvider();
        IAuditLogService auditService = provider.GetRequiredService<IAuditLogService>();

        Assert.False(auditService.IsEnabled);
        await auditService.RecordToolCall(new ToolAuditLogEntry
        {
            TimestampUtc = DateTime.UtcNow,
            ToolName = "list_mailboxes",
            Outcome = AuditConstants.Outcomes.Allowed
        });
        Assert.Empty(await auditService.GetRecentToolLogs());
        Assert.Empty(await auditService.GetRecentUiLogs());
    }

    [Fact]
    public void AuditLoggingOptions_FallsBackToNamedConnectionString()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:AuditLog"] = "Data Source=fallback.db"
            })
            .Build();

        AuditLoggingOptions options = new() { Enabled = true };
        Assert.Equal("Data Source=fallback.db", options.ResolveConnectionString(configuration));
        Assert.True(options.IsEffectivelyEnabled(configuration));
    }
}
