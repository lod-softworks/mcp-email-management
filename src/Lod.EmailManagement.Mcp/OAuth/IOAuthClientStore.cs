namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Manages pending and owner-approved dynamically registered OAuth clients.
/// </summary>
public interface IOAuthClientStore
{
    bool TryRegisterPending(RegisteredOAuthClient client, out string? failureReason);

    bool TryGetClientForAuthorization(
        string? clientId,
        out RegisteredOAuthClient? client,
        out bool isApproved);

    bool TryGetApprovedClient(string? clientId, out RegisteredOAuthClient? client);

    IReadOnlyList<RegisteredOAuthClient> GetApprovedClients();

    IReadOnlyList<PendingOAuthClient> GetPendingClients();

    bool ApproveClient(
        string clientId,
        IReadOnlyList<string> allowedTools,
        IReadOnlyList<string> allowedMailboxes,
        out RegisteredOAuthClient? approvedClient);

    bool UpdateApprovedClientPermissions(
        string clientId,
        IReadOnlyList<string> allowedTools,
        IReadOnlyList<string> allowedMailboxes,
        out RegisteredOAuthClient? updatedClient);

    bool DeleteClient(string clientId);
}
