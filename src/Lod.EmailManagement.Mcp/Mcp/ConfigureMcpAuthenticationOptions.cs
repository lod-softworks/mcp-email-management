using Lod.EmailManagement.Mcp.Configuration;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Configures RFC 9728 Protected Resource Metadata for the MCP authentication handler.
/// </summary>
public sealed class ConfigureMcpAuthenticationOptions(IOptionsMonitor<OAuthServerOptions> oauthOptions)
    : IConfigureNamedOptions<McpAuthenticationOptions>
{
    public void Configure(McpAuthenticationOptions options) =>
        Configure(McpAuthenticationDefaults.AuthenticationScheme, options);

    public void Configure(string? name, McpAuthenticationOptions options)
    {
        if (!string.Equals(name, McpAuthenticationDefaults.AuthenticationScheme, StringComparison.Ordinal))
        {
            return;
        }

        OAuthServerOptions oauth = oauthOptions.CurrentValue;

        options.ResourceMetadata = new ProtectedResourceMetadata
        {
            Resource = oauth.ResourceUri,
            AuthorizationServers = [oauth.Issuer],
            ScopesSupported = [oauth.Scope]
        };
    }
}
