using Lod.EmailManagement.Mcp.OAuth;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Enforces per-client tool allowlists stored on owner-approved dynamically registered OAuth clients.
/// </summary>
public sealed class RegisteredClientToolAccessPolicy(IOAuthClientStore clientStore) : IToolAccessPolicy
{
    private const string WildcardTool = "*";

    public bool CanInvokeTool(string? clientId, string? toolName)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(toolName))
        {
            return false;
        }

        if (!clientStore.TryGetApprovedClient(clientId, out RegisteredOAuthClient? client)
            || client is null
            || !client.Enabled)
        {
            return false;
        }

        foreach (string allowedTool in client.AllowedTools)
        {
            if (string.Equals(allowedTool, WildcardTool, StringComparison.Ordinal)
                || string.Equals(allowedTool, toolName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
