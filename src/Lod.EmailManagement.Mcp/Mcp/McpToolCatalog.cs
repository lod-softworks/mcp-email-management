using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Discovers all registered <see cref="McpServerTool"/> instances from MCP server options and DI.
/// </summary>
public sealed class McpToolCatalog(
    IOptions<McpServerOptions> serverOptions,
    IEnumerable<McpServerTool> registeredTools) : IMcpToolCatalog
{
    public IReadOnlyList<McpToolDescriptor> GetTools()
    {
        Dictionary<string, McpToolDescriptor> tools = new(StringComparer.OrdinalIgnoreCase);

        if (serverOptions.Value.ToolCollection is not null)
        {
            foreach (McpServerTool serverTool in serverOptions.Value.ToolCollection)
            {
                AddTool(tools, serverTool);
            }
        }

        foreach (McpServerTool serverTool in registeredTools)
        {
            AddTool(tools, serverTool);
        }

        return tools.Values
            .OrderBy(static tool => tool.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool ContainsTool(string? toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return false;
        }

        foreach (McpToolDescriptor tool in GetTools())
        {
            if (string.Equals(tool.Name, toolName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddTool(Dictionary<string, McpToolDescriptor> tools, McpServerTool serverTool)
    {
        Tool protocolTool = serverTool.ProtocolTool;
        if (string.IsNullOrWhiteSpace(protocolTool.Name))
        {
            return;
        }

        tools.TryAdd(
            protocolTool.Name,
            new McpToolDescriptor(protocolTool.Name, protocolTool.Title, protocolTool.Description));
    }
}
