namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Evaluates whether an authenticated MCP client is permitted to execute a specific tool.
/// </summary>
public interface IToolAccessPolicy
{
    bool CanInvokeTool(string? clientId, string? toolName);
}
