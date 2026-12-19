using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.Mcp;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Lod.EmailManagement.Mcp.Pages;

/// <summary>
/// Public minimal landing view and authenticated server info dashboard.
/// </summary>
[AllowAnonymous]
public sealed class IndexModel(
    IOptionsMonitor<OAuthServerOptions> oauthOptions,
    IOptionsMonitor<MicrosoftAuthOptions> microsoftAuthOptions,
    MicrosoftUserWhitelistAuthorizer whitelistAuthorizer,
    IOAuthClientStore clientStore,
    IMcpToolCatalog toolCatalog,
    IMailboxCatalog mailboxCatalog) : PageModel
{
    public bool IsAuthorizedUser { get; private set; }

    public bool IsMicrosoftAuthConfigured { get; private set; }

    public int RegisteredClientCount { get; private set; }

    public string? OwnerFirstName { get; private set; }

    public int PendingClientCount { get; private set; }

    public DateTimeOffset? OldestPendingExpiresAt { get; private set; }

    public string Issuer { get; private set; } = string.Empty;

    public string ResourceUri { get; private set; } = string.Empty;

    public string Scope { get; private set; } = string.Empty;

    public IReadOnlyList<EndpointInfoView> Endpoints { get; private set; } = [];

    public IReadOnlyList<McpToolDescriptor> Tools { get; private set; } = [];

    public IReadOnlyList<MailboxAccountOptions> Mailboxes { get; private set; } = [];

    public IReadOnlyList<RegisteredClientSummaryView> RegisteredClients { get; private set; } = [];

    public async Task OnGet()
    {
        IReadOnlyList<RegisteredOAuthClient> approvedClients = clientStore.GetApprovedClients();
        RegisteredClientCount = approvedClients.Count;
        IsMicrosoftAuthConfigured = microsoftAuthOptions.CurrentValue.IsConfigured;

        ClaimsPrincipal? principal = await MicrosoftUserWhitelistAuthorizer.ResolveOwnerPrincipal(HttpContext);
        IsAuthorizedUser = whitelistAuthorizer.IsPrincipalAuthorized(principal);

        if (!IsAuthorizedUser)
        {
            return;
        }

        OwnerFirstName = MicrosoftUserWhitelistAuthorizer.GetUserFirstName(principal);

        IReadOnlyList<PendingOAuthClient> pendingClients = clientStore.GetPendingClients();
        PendingClientCount = pendingClients.Count;
        OldestPendingExpiresAt = pendingClients.Count == 0
            ? null
            : pendingClients.Min(static entry => entry.ExpiresAt);

        OAuthServerOptions options = oauthOptions.CurrentValue;
        string issuer = options.Issuer.TrimEnd('/');

        Issuer = options.Issuer;
        ResourceUri = options.ResourceUri;
        Scope = options.Scope;

        Endpoints =
        [
            new("MCP Resource", options.ResourceUri, "Streamable HTTP MCP endpoint", "Streamable HTTP"),
            new("OAuth Issuer", options.Issuer, "Authorization server identifier", "Issuer"),
            new("Protected Resource Metadata", $"{issuer}/.well-known/oauth-protected-resource", "RFC 9728 MCP discovery document", "RFC 9728"),
            new("Authorization Server Metadata", $"{issuer}{OAuthConstants.Endpoints.Metadata}", "RFC 8414 OAuth 2.1 metadata", "RFC 8414"),
            new("Dynamic Client Registration", $"{issuer}{OAuthConstants.Endpoints.Register}", "RFC 7591 client registration", "RFC 7591 DCR"),
            new("Authorization UI", $"{issuer}{OAuthConstants.Endpoints.Authorize}", "Owner consent, tool, and mailbox approval", "Owner consent"),
            new("Token Endpoint", $"{issuer}{OAuthConstants.Endpoints.Token}", "Authorization code & refresh token exchange", "PKCE S256"),
            new("Revocation Endpoint", $"{issuer}{OAuthConstants.Endpoints.Revoke}", "Refresh token revocation", "RFC 7009"),
            new("Health Check", "/health", "Service liveness probe", "Liveness")
        ];

        Tools = toolCatalog.GetTools();
        Mailboxes = mailboxCatalog.GetMailboxes();
        RegisteredClients = approvedClients
            .Select(static client => new RegisteredClientSummaryView(
                client.ClientName,
                client.ClientId,
                WellKnownClientIconResolver.Resolve(client.ClientName, client.RedirectUris),
                client.TokenEndpointAuthMethod,
                client.AllowedTools,
                client.AllowedMailboxes,
                client.ApprovedAt))
            .ToList();
    }

    public sealed record class EndpointInfoView(string Name, string Url, string Description, string Tag);

    public sealed record class RegisteredClientSummaryView(
        string ClientName,
        string ClientId,
        ClientIconInfo Icon,
        string TokenEndpointAuthMethod,
        IReadOnlyList<string> AllowedTools,
        IReadOnlyList<string> AllowedMailboxes,
        DateTimeOffset? ApprovedAt);
}
