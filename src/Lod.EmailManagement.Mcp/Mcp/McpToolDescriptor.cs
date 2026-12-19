namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Metadata describing a registered MCP tool available for owner assignment.
/// </summary>
public sealed record class McpToolDescriptor(string Name, string? Title, string? Description);
