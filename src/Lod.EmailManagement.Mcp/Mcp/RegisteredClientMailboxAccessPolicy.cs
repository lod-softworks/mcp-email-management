using Lod.EmailManagement.Mcp.OAuth;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Enforces per-client mailbox allowlists stored on owner-approved dynamically registered OAuth clients.
/// </summary>
public sealed class RegisteredClientMailboxAccessPolicy(IOAuthClientStore clientStore) : IMailboxAccessPolicy
{
    private const string WildcardMailbox = "*";

    public bool CanAccessMailbox(string? clientId, string? mailboxId)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(mailboxId))
        {
            return false;
        }

        if (!clientStore.TryGetApprovedClient(clientId, out RegisteredOAuthClient? client)
            || client is null
            || !client.Enabled)
        {
            return false;
        }

        string trimmedMailboxId = mailboxId.Trim();
        foreach (string allowedMailbox in client.AllowedMailboxes)
        {
            if (string.Equals(allowedMailbox, WildcardMailbox, StringComparison.Ordinal)
                || string.Equals(allowedMailbox, trimmedMailboxId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public IReadOnlyList<string> GetAllowedMailboxes(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return [];
        }

        if (!clientStore.TryGetApprovedClient(clientId, out RegisteredOAuthClient? client)
            || client is null
            || !client.Enabled)
        {
            return [];
        }

        return client.AllowedMailboxes;
    }
}
