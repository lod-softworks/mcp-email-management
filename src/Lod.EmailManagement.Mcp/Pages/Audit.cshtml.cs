using Lod.EmailManagement.Mcp.Audit;
using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Lod.EmailManagement.Mcp.Pages;

/// <summary>
/// Read-only viewer for MCP tool call and console UI access audit logs stored in SQLite.
/// </summary>
[Authorize(Policy = MicrosoftAuthConstants.OwnerPolicy)]
public sealed class AuditModel(
    IAuditLogService auditLogService,
    IOptionsMonitor<AuditLoggingOptions> auditOptions) : PageModel
{
    public const string ToolsTab = "tools";
    public const string UiTab = "ui";

    [BindProperty(SupportsGet = true)]
    public string Tab { get; set; } = ToolsTab;

    [BindProperty(SupportsGet = true)]
    public string? ClientId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ToolName { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? UserEmail { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ActionFilter { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Outcome { get; set; }

    [BindProperty(SupportsGet = true)]
    public int Limit { get; set; } = 50;

    public bool IsAuditLoggingEnabled { get; private set; }

    public bool LogToolCalls { get; private set; }

    public bool LogUiAccess { get; private set; }

    public bool IsToolsTab => !string.Equals(Tab, UiTab, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ToolAuditLogEntry> ToolLogs { get; private set; } = [];

    public IReadOnlyList<UiAuditLogEntry> UiLogs { get; private set; } = [];

    public async Task OnGet(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers.Pragma = "no-cache";

        AuditLoggingOptions options = auditOptions.CurrentValue;
        IsAuditLoggingEnabled = auditLogService.IsEnabled;
        LogToolCalls = options.LogToolCalls;
        LogUiAccess = options.LogUiAccess;
        Limit = Math.Clamp(Limit, 1, 200);
        Tab = IsToolsTab ? ToolsTab : UiTab;

        if (!IsAuditLoggingEnabled)
        {
            return;
        }

        if (IsToolsTab)
        {
            ToolLogs = await auditLogService.GetRecentToolLogs(
                ClientId,
                ToolName,
                Outcome,
                Limit,
                cancellationToken);
        }
        else
        {
            UiLogs = await auditLogService.GetRecentUiLogs(
                UserEmail,
                ActionFilter,
                Outcome,
                Limit,
                cancellationToken);
        }
    }
}
