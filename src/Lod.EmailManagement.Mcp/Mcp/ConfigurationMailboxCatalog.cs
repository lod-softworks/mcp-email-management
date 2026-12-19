using Lod.EmailManagement.Mcp.Configuration;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Reads globally configured mailboxes from <see cref="IConfiguration"/>.
/// </summary>
public sealed class ConfigurationMailboxCatalog(IConfiguration configuration) : IMailboxCatalog
{
    public IReadOnlyList<MailboxAccountOptions> GetMailboxes()
    {
        List<MailboxAccountOptions> accounts = configuration
            .GetSection(MailboxAccountOptions.SectionName)
            .Get<List<MailboxAccountOptions>>() ?? [];

        return accounts
            .Where(static account => !string.IsNullOrWhiteSpace(account.Id))
            .ToList();
    }

    public bool ContainsMailbox(string? mailboxId)
    {
        if (string.IsNullOrWhiteSpace(mailboxId))
        {
            return false;
        }

        string trimmedId = mailboxId.Trim();
        foreach (MailboxAccountOptions mailbox in GetMailboxes())
        {
            if (string.Equals(mailbox.Id, trimmedId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
