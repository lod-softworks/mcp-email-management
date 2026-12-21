using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// EF Core SQLite-backed implementation of <see cref="IAuditLogService"/>.
/// </summary>
public sealed class EfCoreAuditLogService(
    IDbContextFactory<AuditLogDbContext> dbContextFactory,
    IOptionsMonitor<AuditLoggingOptions> auditOptions,
    IConfiguration configuration,
    ILogger<EfCoreAuditLogService> logger) : IAuditLogService
{
    private const int MinLimit = 1;
    private const int MaxLimit = 500;

    public bool IsEnabled => auditOptions.CurrentValue.IsEffectivelyEnabled(configuration);

    public async Task RecordToolCall(ToolAuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        AuditLoggingOptions options = auditOptions.CurrentValue;
        if (!options.IsEffectivelyEnabled(configuration) || !options.LogToolCalls)
        {
            return;
        }

        ToolAuditLogEntry normalized = entry with
        {
            TimestampUtc = NormalizeUtc(entry.TimestampUtc),
            ClientId = Truncate(entry.ClientId, ToolAuditLogEntry.MaxClientIdLength),
            ClientName = Truncate(entry.ClientName, ToolAuditLogEntry.MaxClientNameLength),
            ToolName = TruncateRequired(entry.ToolName, ToolAuditLogEntry.MaxToolNameLength),
            MailboxId = Truncate(entry.MailboxId, ToolAuditLogEntry.MaxMailboxIdLength),
            Outcome = TruncateRequired(entry.Outcome, ToolAuditLogEntry.MaxOutcomeLength),
            RemoteIp = Truncate(entry.RemoteIp, ToolAuditLogEntry.MaxRemoteIpLength),
            ArgumentsJson = Truncate(entry.ArgumentsJson, ToolAuditLogEntry.MaxArgumentsJsonLength),
            ErrorMessage = Truncate(entry.ErrorMessage, ToolAuditLogEntry.MaxErrorMessageLength)
        };

        try
        {
            await using AuditLogDbContext dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            dbContext.ToolAuditLogs.Add(normalized);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to persist tool audit log entry for tool '{ToolName}' (ClientId={ClientId}, Outcome={Outcome}).",
                normalized.ToolName,
                normalized.ClientId ?? "<unknown>",
                normalized.Outcome);
        }
    }

    public async Task RecordUiAccess(UiAuditLogEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        AuditLoggingOptions options = auditOptions.CurrentValue;
        if (!options.IsEffectivelyEnabled(configuration) || !options.LogUiAccess)
        {
            return;
        }

        UiAuditLogEntry normalized = entry with
        {
            TimestampUtc = NormalizeUtc(entry.TimestampUtc),
            UserEmail = Truncate(entry.UserEmail, UiAuditLogEntry.MaxUserEmailLength),
            Action = TruncateRequired(entry.Action, UiAuditLogEntry.MaxActionLength),
            Path = TruncateRequired(entry.Path, UiAuditLogEntry.MaxPathLength),
            HttpMethod = TruncateRequired(entry.HttpMethod, UiAuditLogEntry.MaxHttpMethodLength),
            Outcome = TruncateRequired(entry.Outcome, UiAuditLogEntry.MaxOutcomeLength),
            TargetClientId = Truncate(entry.TargetClientId, UiAuditLogEntry.MaxTargetClientIdLength),
            Detail = Truncate(entry.Detail, UiAuditLogEntry.MaxDetailLength),
            RemoteIp = Truncate(entry.RemoteIp, UiAuditLogEntry.MaxRemoteIpLength)
        };

        try
        {
            await using AuditLogDbContext dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            dbContext.UiAuditLogs.Add(normalized);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to persist UI audit log entry for action '{Action}' on path '{Path}' (Outcome={Outcome}).",
                normalized.Action,
                normalized.Path,
                normalized.Outcome);
        }
    }

    public async Task<IReadOnlyList<ToolAuditLogEntry>> GetRecentToolLogs(
        string? clientId = null,
        string? toolName = null,
        string? outcome = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return [];
        }

        int clampedLimit = Math.Clamp(limit, MinLimit, MaxLimit);

        await using AuditLogDbContext dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<ToolAuditLogEntry> query = dbContext.ToolAuditLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(clientId))
        {
            string trimmedClientId = clientId.Trim();
            query = query.Where(entry => entry.ClientId == trimmedClientId);
        }

        if (!string.IsNullOrWhiteSpace(toolName))
        {
            string trimmedToolName = toolName.Trim();
            query = query.Where(entry => entry.ToolName == trimmedToolName);
        }

        if (!string.IsNullOrWhiteSpace(outcome))
        {
            string trimmedOutcome = outcome.Trim();
            query = query.Where(entry => entry.Outcome == trimmedOutcome);
        }

        return await query
            .OrderByDescending(static entry => entry.TimestampUtc)
            .ThenByDescending(static entry => entry.Id)
            .Take(clampedLimit)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<UiAuditLogEntry>> GetRecentUiLogs(
        string? userEmail = null,
        string? action = null,
        string? outcome = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return [];
        }

        int clampedLimit = Math.Clamp(limit, MinLimit, MaxLimit);

        await using AuditLogDbContext dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<UiAuditLogEntry> query = dbContext.UiAuditLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(userEmail))
        {
            string trimmedUserEmail = userEmail.Trim();
            query = query.Where(entry => entry.UserEmail == trimmedUserEmail);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            string trimmedAction = action.Trim();
            query = query.Where(entry => entry.Action == trimmedAction);
        }

        if (!string.IsNullOrWhiteSpace(outcome))
        {
            string trimmedOutcome = outcome.Trim();
            query = query.Where(entry => entry.Outcome == trimmedOutcome);
        }

        return await query
            .OrderByDescending(static entry => entry.TimestampUtc)
            .ThenByDescending(static entry => entry.Id)
            .Take(clampedLimit)
            .ToListAsync(cancellationToken);
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc);

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength];
    }

    private static string TruncateRequired(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
