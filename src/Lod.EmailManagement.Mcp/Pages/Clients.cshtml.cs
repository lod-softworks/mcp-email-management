using Lod.EmailManagement.Mcp.Audit;
using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.Mcp;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Lod.EmailManagement.Mcp.Pages;

/// <summary>
/// Management page for viewing dynamically registered OAuth clients, updating tool and mailbox permissions, and deleting registrations.
/// </summary>
[Authorize(Policy = MicrosoftAuthConstants.OwnerPolicy)]
public sealed class ClientsModel(
    IOAuthClientStore clientStore,
    IOAuthStore oauthStore,
    IMcpToolCatalog toolCatalog,
    IMailboxCatalog mailboxCatalog,
    IAuditLogService auditLogService,
    TimeProvider timeProvider,
    ILogger<ClientsModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? EditClient { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    public IReadOnlyList<ApprovedClientView> ApprovedClients { get; private set; } = [];

    public IReadOnlyList<PendingClientView> PendingClients { get; private set; } = [];

    public IReadOnlyList<McpToolDescriptor> AvailableTools { get; private set; } = [];

    public IReadOnlyList<MailboxAccountOptions> AvailableMailboxes { get; private set; } = [];

    public ApprovedClientView? EditingClient { get; private set; }

    public HashSet<string> SelectedToolNames { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> SelectedMailboxIds { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public void OnGet()
    {
        ApplyNoCacheHeaders();
        LoadState();
    }

    public async Task<IActionResult> OnPostUpdatePermissions(
        string? clientId,
        List<string>? selectedTools,
        List<string>? selectedMailboxes)
    {
        ApplyNoCacheHeaders();

        string trimmedClientId = clientId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedClientId))
        {
            ErrorMessage = "Client ID is required.";
            return RedirectToPage("/Clients");
        }

        IReadOnlyList<McpToolDescriptor> catalogTools = toolCatalog.GetTools();
        IReadOnlyList<MailboxAccountOptions> catalogMailboxes = mailboxCatalog.GetMailboxes();
        List<string> resolvedTools = ResolveApprovedTools(selectedTools ?? [], catalogTools);
        List<string> resolvedMailboxes = ResolveApprovedMailboxes(selectedMailboxes ?? [], catalogMailboxes);

        if (!clientStore.UpdateApprovedClientPermissions(
                trimmedClientId,
                resolvedTools,
                resolvedMailboxes,
                out RegisteredOAuthClient? updated)
            || updated is null)
        {
            ErrorMessage = $"Client '{trimmedClientId}' was not found.";
            return RedirectToPage("/Clients");
        }

        string ownerEmail = MicrosoftUserWhitelistAuthorizer.GetUserEmail(User) ?? OAuthConstants.OwnerSubject;
        logger.LogInformation(
            "User '{Email}' updated permissions for MCP client '{ClientId}' ({ClientName}) to {ToolCount} tool(s) and {MailboxCount} mailbox(es).",
            ownerEmail,
            updated.ClientId,
            updated.ClientName,
            resolvedTools.Count,
            resolvedMailboxes.Count);

        await auditLogService.RecordUiAccess(
            new UiAuditLogEntry
            {
                TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                UserEmail = ownerEmail,
                Action = AuditConstants.UiActions.ClientPermissionsUpdated,
                Path = Request.Path.Value ?? "/clients",
                HttpMethod = Request.Method,
                StatusCode = StatusCodes.Status302Found,
                Outcome = AuditConstants.Outcomes.Allowed,
                TargetClientId = updated.ClientId,
                Detail = $"Updated '{updated.ClientName}' to {resolvedTools.Count} tool(s) and {resolvedMailboxes.Count} mailbox(es).",
                RemoteIp = HttpContext.Connection.RemoteIpAddress?.ToString()
            },
            HttpContext.RequestAborted);

        StatusMessage = $"Updated access for '{updated.ClientName}' ({resolvedTools.Count} tool(s), {resolvedMailboxes.Count} mailbox(es)).";
        return RedirectToPage("/Clients", new { editClient = updated.ClientId });
    }

    public async Task<IActionResult> OnPostDeleteClient(string? clientId)
    {
        ApplyNoCacheHeaders();

        string trimmedClientId = clientId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedClientId))
        {
            ErrorMessage = "Client ID is required.";
            return RedirectToPage("/Clients");
        }

        string displayName = ResolveClientDisplayName(trimmedClientId);
        if (!clientStore.DeleteClient(trimmedClientId))
        {
            ErrorMessage = $"Client '{trimmedClientId}' was not found.";
            return RedirectToPage("/Clients");
        }

        oauthStore.RevokeClientTokens(trimmedClientId);

        string ownerEmail = MicrosoftUserWhitelistAuthorizer.GetUserEmail(User) ?? OAuthConstants.OwnerSubject;
        logger.LogInformation(
            "User '{Email}' deleted MCP client '{ClientId}' ({ClientName}) and revoked its tokens.",
            ownerEmail,
            trimmedClientId,
            displayName);

        await auditLogService.RecordUiAccess(
            new UiAuditLogEntry
            {
                TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                UserEmail = ownerEmail,
                Action = AuditConstants.UiActions.ClientDeleted,
                Path = Request.Path.Value ?? "/clients",
                HttpMethod = Request.Method,
                StatusCode = StatusCodes.Status302Found,
                Outcome = AuditConstants.Outcomes.Allowed,
                TargetClientId = trimmedClientId,
                Detail = $"Deleted client '{displayName}' and revoked its tokens.",
                RemoteIp = HttpContext.Connection.RemoteIpAddress?.ToString()
            },
            HttpContext.RequestAborted);

        StatusMessage = $"Deleted client '{displayName}' and revoked its active tokens.";
        return RedirectToPage("/Clients");
    }

    private void LoadState()
    {
        AvailableTools = toolCatalog.GetTools();
        AvailableMailboxes = mailboxCatalog.GetMailboxes();

        ApprovedClients = clientStore.GetApprovedClients()
            .Select(static client => new ApprovedClientView(
                client.ClientId,
                client.ClientName,
                WellKnownClientIconResolver.Resolve(client.ClientName, client.RedirectUris),
                client.TokenEndpointAuthMethod,
                client.RedirectUris,
                client.AllowedTools,
                client.AllowedMailboxes,
                client.IssuedAt,
                client.ApprovedAt))
            .ToList();

        PendingClients = clientStore.GetPendingClients()
            .Select(static entry => new PendingClientView(
                entry.Client.ClientId,
                entry.Client.ClientName,
                WellKnownClientIconResolver.Resolve(entry.Client.ClientName, entry.Client.RedirectUris),
                entry.Client.TokenEndpointAuthMethod,
                entry.Client.RedirectUris,
                entry.Client.IssuedAt,
                entry.ExpiresAt))
            .ToList();

        if (string.IsNullOrWhiteSpace(EditClient))
        {
            return;
        }

        string trimmedEditClient = EditClient.Trim();
        EditingClient = ApprovedClients.FirstOrDefault(client =>
            string.Equals(client.ClientId, trimmedEditClient, StringComparison.OrdinalIgnoreCase));

        if (EditingClient is null)
        {
            return;
        }

        HashSet<string> catalogToolNames = AvailableTools
            .Select(static tool => tool.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        SelectedToolNames = EditingClient.AllowedTools
            .Where(catalogToolNames.Contains)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        HashSet<string> catalogMailboxIds = AvailableMailboxes
            .Select(static mailbox => mailbox.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        SelectedMailboxIds = EditingClient.AllowedMailboxes
            .Where(catalogMailboxIds.Contains)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private string ResolveClientDisplayName(string clientId)
    {
        if (clientStore.TryGetApprovedClient(clientId, out RegisteredOAuthClient? approved) && approved is not null)
        {
            return approved.ClientName;
        }

        PendingOAuthClient? pending = clientStore.GetPendingClients()
            .FirstOrDefault(entry => string.Equals(entry.Client.ClientId, clientId, StringComparison.OrdinalIgnoreCase));
        return pending?.Client.ClientName ?? clientId;
    }

    private static List<string> ResolveApprovedTools(
        IReadOnlyList<string> requestedTools,
        IReadOnlyList<McpToolDescriptor> catalogTools)
    {
        Dictionary<string, string> canonicalByName = new(StringComparer.OrdinalIgnoreCase);
        foreach (McpToolDescriptor tool in catalogTools)
        {
            canonicalByName[tool.Name] = tool.Name;
        }

        List<string> resolved = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string requested in requestedTools)
        {
            if (canonicalByName.TryGetValue(requested, out string? canonical) && seen.Add(canonical))
            {
                resolved.Add(canonical);
            }
        }

        return resolved;
    }

    private static List<string> ResolveApprovedMailboxes(
        IReadOnlyList<string> requestedMailboxes,
        IReadOnlyList<MailboxAccountOptions> catalogMailboxes)
    {
        Dictionary<string, string> canonicalById = new(StringComparer.OrdinalIgnoreCase);
        foreach (MailboxAccountOptions mailbox in catalogMailboxes)
        {
            canonicalById[mailbox.Id] = mailbox.Id;
        }

        List<string> resolved = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string requested in requestedMailboxes)
        {
            if (canonicalById.TryGetValue(requested, out string? canonical) && seen.Add(canonical))
            {
                resolved.Add(canonical);
            }
        }

        return resolved;
    }

    private void ApplyNoCacheHeaders()
    {
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers.Pragma = "no-cache";
    }

    public sealed record class ApprovedClientView(
        string ClientId,
        string ClientName,
        ClientIconInfo Icon,
        string TokenEndpointAuthMethod,
        IReadOnlyList<string> RedirectUris,
        IReadOnlyList<string> AllowedTools,
        IReadOnlyList<string> AllowedMailboxes,
        DateTimeOffset IssuedAt,
        DateTimeOffset? ApprovedAt);

    public sealed record class PendingClientView(
        string ClientId,
        string ClientName,
        ClientIconInfo Icon,
        string TokenEndpointAuthMethod,
        IReadOnlyList<string> RedirectUris,
        DateTimeOffset IssuedAt,
        DateTimeOffset ExpiresAt);
}
