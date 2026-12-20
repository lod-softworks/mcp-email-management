using System.Net;
using Lod.EmailManagement.Mcp.Audit;
using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.Mcp;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace Lod.EmailManagement.Mcp.Pages.OAuth;

/// <summary>
/// Razor Page handling OAuth 2.1 consent, per-tool authorization, and per-mailbox assignment for dynamically registered clients.
/// </summary>
[Authorize(Policy = MicrosoftAuthConstants.OwnerPolicy)]
[EnableRateLimiting(OAuthConstants.RateLimitPolicies.AuthorizePost)]
public sealed class AuthorizeModel(
    OAuthClientValidator clientValidator,
    OAuthTokenService tokenService,
    IOAuthStore oauthStore,
    IOAuthClientStore clientStore,
    IMcpToolCatalog toolCatalog,
    IMailboxCatalog mailboxCatalog,
    IAuditLogService auditLogService,
    IOptionsMonitor<OAuthServerOptions> oauthOptions,
    TimeProvider timeProvider,
    ILogger<AuthorizeModel> logger) : PageModel
{
    [BindProperty]
    public string ClientId { get; set; } = string.Empty;

    [BindProperty]
    public string RedirectUri { get; set; } = string.Empty;

    [BindProperty]
    public string ResponseType { get; set; } = string.Empty;

    [BindProperty]
    public string Scope { get; set; } = string.Empty;

    [BindProperty]
    public string State { get; set; } = string.Empty;

    [BindProperty]
    public string CodeChallenge { get; set; } = string.Empty;

    [BindProperty]
    public string CodeChallengeMethod { get; set; } = string.Empty;

    [BindProperty]
    public string Resource { get; set; } = string.Empty;

    [BindProperty]
    public string Decision { get; set; } = string.Empty;

    [BindProperty]
    public List<string> SelectedTools { get; set; } = [];

    [BindProperty]
    public List<string> SelectedMailboxes { get; set; } = [];

    public RegisteredOAuthClient? RegisteredClient { get; private set; }

    public bool IsPreviouslyApproved { get; private set; }

    public string SignedInUserEmail { get; private set; } = string.Empty;

    public string RedirectHostDisplay { get; private set; } = string.Empty;

    public bool IsLoopbackRedirect { get; private set; }

    public IReadOnlyList<McpToolDescriptor> AvailableTools { get; private set; } = [];

    public IReadOnlyList<MailboxAccountOptions> AvailableMailboxes { get; private set; } = [];

    public string? ErrorMessage { get; private set; }

    public string? FatalErrorTitle { get; private set; }

    public string? FatalErrorMessage { get; private set; }

    public IActionResult OnGet()
    {
        ApplySecurityHeaders();

        IQueryCollection query = Request.Query;
        ClientId = query["client_id"].FirstOrDefault() ?? string.Empty;
        RedirectUri = query["redirect_uri"].FirstOrDefault() ?? string.Empty;
        ResponseType = query["response_type"].FirstOrDefault() ?? string.Empty;
        Scope = query["scope"].FirstOrDefault() ?? oauthOptions.CurrentValue.Scope;
        State = query["state"].FirstOrDefault() ?? string.Empty;
        CodeChallenge = query["code_challenge"].FirstOrDefault() ?? string.Empty;
        CodeChallengeMethod = query["code_challenge_method"].FirstOrDefault() ?? string.Empty;
        string? rawResource = query["resource"].FirstOrDefault();

        if (!TryValidateRequest(rawResource, out RegisteredOAuthClient? client, out bool isApproved, out IActionResult? errorResult))
        {
            return errorResult!;
        }

        Resource = clientValidator.ResolveEffectiveResource(rawResource);
        SelectedTools = isApproved
            ? client!.AllowedTools.Where(toolCatalog.ContainsTool).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        SelectedMailboxes = isApproved
            ? client!.AllowedMailboxes.Where(mailboxCatalog.ContainsMailbox).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : [];

        PopulateViewModel(client!, isApproved);
        return Page();
    }

    public async Task<IActionResult> OnPost()
    {
        ApplySecurityHeaders();

        string? rawResource = string.IsNullOrWhiteSpace(Resource) ? null : Resource;

        if (!TryValidateRequest(rawResource, out RegisteredOAuthClient? client, out bool isApproved, out IActionResult? errorResult))
        {
            return errorResult!;
        }

        Resource = clientValidator.ResolveEffectiveResource(rawResource);

        string ownerEmail = MicrosoftUserWhitelistAuthorizer.GetUserEmail(User) ?? OAuthConstants.OwnerSubject;

        if (!string.Equals(Decision, "approve", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogInformation(
                "User '{Email}' denied authorization for MCP client '{ClientId}'.",
                ownerEmail,
                ClientId);

            await auditLogService.RecordUiAccess(
                new UiAuditLogEntry
                {
                    TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                    UserEmail = ownerEmail,
                    Action = AuditConstants.UiActions.ConsentDenied,
                    Path = Request.Path.Value ?? OAuthConstants.Endpoints.Authorize,
                    HttpMethod = Request.Method,
                    StatusCode = StatusCodes.Status302Found,
                    Outcome = AuditConstants.Outcomes.Denied,
                    TargetClientId = ClientId,
                    Detail = $"Denied authorization for client '{client!.ClientName}'.",
                    RemoteIp = HttpContext.Connection.RemoteIpAddress?.ToString()
                },
                HttpContext.RequestAborted);

            return RedirectWithError(
                RedirectUri,
                OAuthConstants.Errors.AccessDenied,
                "The user denied the authorization request.",
                State);
        }

        AvailableTools = toolCatalog.GetTools();
        AvailableMailboxes = mailboxCatalog.GetMailboxes();
        List<string> approvedTools = ResolveApprovedTools(SelectedTools, AvailableTools);
        List<string> approvedMailboxes = ResolveApprovedMailboxes(SelectedMailboxes, AvailableMailboxes);
        SelectedTools = approvedTools;
        SelectedMailboxes = approvedMailboxes;

        if (approvedTools.Count == 0)
        {
            ErrorMessage = "Select at least one MCP tool to grant access.";
            PopulateViewModel(client!, isApproved);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        if (AvailableMailboxes.Count > 0 && approvedMailboxes.Count == 0)
        {
            ErrorMessage = "Select at least one mailbox to grant access.";
            PopulateViewModel(client!, isApproved);
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        if (!clientStore.ApproveClient(ClientId, approvedTools, approvedMailboxes, out RegisteredOAuthClient? approvedClient)
            || approvedClient is null)
        {
            FatalErrorTitle = "Client Registration Expired";
            FatalErrorMessage = "This dynamic client registration expired or is no longer available. Restart authorization from your MCP client.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        logger.LogInformation(
            "User '{Email}' approved MCP client '{ClientId}' ({ClientName}) with {ToolCount} tool(s) and {MailboxCount} mailbox(es).",
            ownerEmail,
            approvedClient.ClientId,
            approvedClient.ClientName,
            approvedTools.Count,
            approvedMailboxes.Count);

        await auditLogService.RecordUiAccess(
            new UiAuditLogEntry
            {
                TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                UserEmail = ownerEmail,
                Action = AuditConstants.UiActions.ConsentApproved,
                Path = Request.Path.Value ?? OAuthConstants.Endpoints.Authorize,
                HttpMethod = Request.Method,
                StatusCode = StatusCodes.Status302Found,
                Outcome = AuditConstants.Outcomes.Allowed,
                TargetClientId = approvedClient.ClientId,
                Detail = $"Approved '{approvedClient.ClientName}' with {approvedTools.Count} tool(s) and {approvedMailboxes.Count} mailbox(es).",
                RemoteIp = HttpContext.Connection.RemoteIpAddress?.ToString()
            },
            HttpContext.RequestAborted);

        string code = tokenService.GenerateOpaqueToken();
        DateTimeOffset expiresAt = timeProvider.GetUtcNow().AddSeconds(
            oauthOptions.CurrentValue.AuthorizationCodeLifetimeSeconds);

        oauthStore.StoreAuthorizationCode(new AuthorizationCodeRecord
        {
            Code = code,
            ClientId = approvedClient.ClientId,
            RedirectUri = RedirectUri,
            CodeChallenge = CodeChallenge,
            Scope = string.IsNullOrWhiteSpace(Scope) ? oauthOptions.CurrentValue.Scope : Scope,
            Resource = Resource,
            ExpiresAt = expiresAt
        });

        Dictionary<string, string?> queryParams = new() { ["code"] = code };
        if (!string.IsNullOrEmpty(State))
        {
            queryParams["state"] = State;
        }

        return Redirect(QueryHelpers.AddQueryString(RedirectUri, queryParams));
    }

    private bool TryValidateRequest(
        string? rawResource,
        out RegisteredOAuthClient? client,
        out bool isApproved,
        out IActionResult? errorResult)
    {
        if (!clientValidator.TryGetClientForAuthorization(ClientId, out client, out isApproved) || client is null)
        {
            FatalErrorTitle = "Unknown or Expired Client";
            FatalErrorMessage = "The requested client_id was not found, is disabled, or its pending dynamic registration has expired.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            errorResult = Page();
            return false;
        }

        if (!clientValidator.IsRedirectUriAllowed(client, RedirectUri))
        {
            FatalErrorTitle = "Invalid Redirect URI";
            FatalErrorMessage = "The requested redirect_uri does not match this client's registered redirect URIs.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            errorResult = Page();
            return false;
        }

        if (!client.AllowedGrantTypes.Contains(OAuthConstants.GrantTypes.AuthorizationCode, StringComparer.Ordinal))
        {
            errorResult = RedirectWithError(
                RedirectUri,
                OAuthConstants.Errors.UnauthorizedClient,
                "Client is not authorized for authorization_code grant.",
                State);
            return false;
        }

        if (!string.Equals(ResponseType, OAuthConstants.ResponseTypeCode, StringComparison.Ordinal))
        {
            errorResult = RedirectWithError(
                RedirectUri,
                OAuthConstants.Errors.InvalidRequest,
                "response_type must be 'code'.",
                State);
            return false;
        }

        if (string.IsNullOrWhiteSpace(CodeChallenge)
            || !string.Equals(CodeChallengeMethod, OAuthConstants.PkceMethodS256, StringComparison.Ordinal))
        {
            errorResult = RedirectWithError(
                RedirectUri,
                OAuthConstants.Errors.InvalidRequest,
                "PKCE S256 code_challenge and code_challenge_method are required.",
                State);
            return false;
        }

        if (!clientValidator.IsResourceAllowed(rawResource))
        {
            errorResult = RedirectWithError(
                RedirectUri,
                OAuthConstants.Errors.InvalidTarget,
                "Requested resource is not permitted.",
                State);
            return false;
        }

        errorResult = null;
        return true;
    }

    private void PopulateViewModel(RegisteredOAuthClient client, bool isApproved)
    {
        RegisteredClient = client;
        IsPreviouslyApproved = isApproved;
        SignedInUserEmail = MicrosoftUserWhitelistAuthorizer.GetUserEmail(User) ?? OAuthConstants.OwnerSubject;
        AvailableTools = AvailableTools.Count > 0 ? AvailableTools : toolCatalog.GetTools();
        AvailableMailboxes = AvailableMailboxes.Count > 0 ? AvailableMailboxes : mailboxCatalog.GetMailboxes();

        if (Uri.TryCreate(RedirectUri, UriKind.Absolute, out Uri? uri))
        {
            RedirectHostDisplay = uri.IsDefaultPort ? uri.DnsSafeHost : $"{uri.DnsSafeHost}:{uri.Port}";
            IsLoopbackRedirect = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && (string.Equals(uri.DnsSafeHost, "localhost", StringComparison.OrdinalIgnoreCase)
                    || (IPAddress.TryParse(uri.DnsSafeHost, out IPAddress? ip) && IPAddress.IsLoopback(ip)));
        }
        else
        {
            RedirectHostDisplay = RedirectUri;
            IsLoopbackRedirect = false;
        }
    }

    private static List<string> ResolveApprovedTools(
        List<string> requestedTools,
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
        List<string> requestedMailboxes,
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

    private IActionResult RedirectWithError(string redirectUri, string error, string description, string state)
    {
        Dictionary<string, string?> parameters = new()
        {
            ["error"] = error,
            ["error_description"] = description
        };

        if (!string.IsNullOrEmpty(state))
        {
            parameters["state"] = state;
        }

        return Redirect(QueryHelpers.AddQueryString(redirectUri, parameters));
    }

    private void ApplySecurityHeaders()
    {
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers.Pragma = "no-cache";
        Response.Headers.XFrameOptions = "DENY";
        Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
    }
}
