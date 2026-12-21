namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Persists and queries audit log records for MCP tool calls and console UI access.
/// </summary>
public interface IAuditLogService
{
    bool IsEnabled { get; }

    Task RecordToolCall(ToolAuditLogEntry entry, CancellationToken cancellationToken = default);

    Task RecordUiAccess(UiAuditLogEntry entry, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ToolAuditLogEntry>> GetRecentToolLogs(
        string? clientId = null,
        string? toolName = null,
        string? outcome = null,
        int limit = 100,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UiAuditLogEntry>> GetRecentUiLogs(
        string? userEmail = null,
        string? action = null,
        string? outcome = null,
        int limit = 100,
        CancellationToken cancellationToken = default);
}
