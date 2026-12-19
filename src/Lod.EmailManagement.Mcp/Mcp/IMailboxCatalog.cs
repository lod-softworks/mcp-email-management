using Lod.EmailManagement.Mcp.Configuration;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Provides the catalog of globally configured email mailboxes available for client assignment.
/// </summary>
public interface IMailboxCatalog
{
    IReadOnlyList<MailboxAccountOptions> GetMailboxes();

    bool ContainsMailbox(string? mailboxId);
}
