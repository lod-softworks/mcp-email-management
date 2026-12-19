namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Provides the catalog of MCP tools registered on the server.
/// </summary>
public interface IMcpToolCatalog
{
    IReadOnlyList<McpToolDescriptor> GetTools();

    bool ContainsTool(string? toolName);
}
