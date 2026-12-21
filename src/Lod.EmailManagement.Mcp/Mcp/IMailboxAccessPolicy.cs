namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Evaluates whether an authenticated MCP client is permitted to access a specific configured mailbox.
/// </summary>
public interface IMailboxAccessPolicy
{
    bool CanAccessMailbox(string? clientId, string? mailboxId);

    IReadOnlyList<string> GetAllowedMailboxes(string? clientId);
}
