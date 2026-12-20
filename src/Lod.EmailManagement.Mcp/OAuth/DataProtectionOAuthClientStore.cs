using System.Security.Cryptography;
using System.Text.Json;
using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.AspNetCore.DataProtection;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Stores unapproved DCR clients in a bounded, expiring in-memory buffer and persists owner-approved clients
/// encrypted under <c>DataProtection:KeysPath</c>.
/// </summary>
public sealed class DataProtectionOAuthClientStore(
    IDataProtectionProvider dataProtectionProvider,
    IConfiguration configuration,
    IOptionsMonitor<OAuthServerOptions> oauthOptions,
    TimeProvider timeProvider,
    ILogger<DataProtectionOAuthClientStore> logger) : IOAuthClientStore
{
    private const string ProtectorPurpose = "Lod.EmailManagement.Mcp.OAuth.Clients.v1";
    private const string ClientsFileName = "oauth-clients.protected";
    private const string KeysPathConfigurationKey = "DataProtection:KeysPath";

    private sealed record class PendingClientEntry(RegisteredOAuthClient Client, DateTimeOffset ExpiresAt);

    private readonly Lock _syncRoot = new();
    private readonly Dictionary<string, PendingClientEntry> _pendingClients = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RegisteredOAuthClient> _approvedClients = new(StringComparer.OrdinalIgnoreCase);
    private bool _approvedLoaded;

    public bool TryRegisterPending(RegisteredOAuthClient client, out string? failureReason)
    {
        ArgumentNullException.ThrowIfNull(client);

        lock (_syncRoot)
        {
            EnsureApprovedLoadedLocked();
            DateTimeOffset now = timeProvider.GetUtcNow();
            PruneExpiredPendingLocked(now);

            OAuthServerOptions options = oauthOptions.CurrentValue;
            if (_pendingClients.Count >= options.MaxPendingClients)
            {
                failureReason = "Too many pending client registrations awaiting approval.";
                return false;
            }

            DateTimeOffset expiresAt = now.AddMinutes(options.PendingClientLifetimeMinutes);
            _pendingClients[client.ClientId] = new PendingClientEntry(client, expiresAt);
            failureReason = null;
            return true;
        }
    }

    public bool TryGetClientForAuthorization(
        string? clientId,
        out RegisteredOAuthClient? client,
        out bool isApproved)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            client = null;
            isApproved = false;
            return false;
        }

        lock (_syncRoot)
        {
            EnsureApprovedLoadedLocked();

            if (_approvedClients.TryGetValue(clientId, out RegisteredOAuthClient? approved))
            {
                if (!approved.Enabled)
                {
                    client = null;
                    isApproved = false;
                    return false;
                }

                client = approved;
                isApproved = true;
                return true;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            PruneExpiredPendingLocked(now);

            if (_pendingClients.TryGetValue(clientId, out PendingClientEntry? pending) && pending.Client.Enabled)
            {
                client = pending.Client;
                isApproved = false;
                return true;
            }

            client = null;
            isApproved = false;
            return false;
        }
    }

    public bool TryGetApprovedClient(string? clientId, out RegisteredOAuthClient? client)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            client = null;
            return false;
        }

        lock (_syncRoot)
        {
            EnsureApprovedLoadedLocked();

            if (_approvedClients.TryGetValue(clientId, out RegisteredOAuthClient? approved) && approved.Enabled)
            {
                client = approved;
                return true;
            }

            client = null;
            return false;
        }
    }

    public IReadOnlyList<RegisteredOAuthClient> GetApprovedClients()
    {
        lock (_syncRoot)
        {
            EnsureApprovedLoadedLocked();

            return _approvedClients.Values
                .Where(static client => client.Enabled)
                .OrderBy(static client => client.ClientName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static client => client.ClientId, StringComparer.Ordinal)
                .ToList();
        }
    }

    public IReadOnlyList<PendingOAuthClient> GetPendingClients()
    {
        lock (_syncRoot)
        {
            EnsureApprovedLoadedLocked();
            DateTimeOffset now = timeProvider.GetUtcNow();
            PruneExpiredPendingLocked(now);

            return _pendingClients.Values
                .Where(static entry => entry.Client.Enabled)
                .OrderByDescending(static entry => entry.Client.IssuedAt)
                .ThenBy(static entry => entry.Client.ClientId, StringComparer.Ordinal)
                .Select(static entry => new PendingOAuthClient(entry.Client, entry.ExpiresAt))
                .ToList();
        }
    }

    public bool ApproveClient(
        string clientId,
        IReadOnlyList<string> allowedTools,
        IReadOnlyList<string> allowedMailboxes,
        out RegisteredOAuthClient? approvedClient)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            approvedClient = null;
            return false;
        }

        lock (_syncRoot)
        {
            EnsureApprovedLoadedLocked();
            DateTimeOffset now = timeProvider.GetUtcNow();
            PruneExpiredPendingLocked(now);

            RegisteredOAuthClient? existing;
            if (_approvedClients.TryGetValue(clientId, out RegisteredOAuthClient? alreadyApproved))
            {
                existing = alreadyApproved;
            }
            else if (_pendingClients.TryGetValue(clientId, out PendingClientEntry? pending))
            {
                existing = pending.Client;
            }
            else
            {
                approvedClient = null;
                return false;
            }

            if (!existing.Enabled)
            {
                approvedClient = null;
                return false;
            }

            RegisteredOAuthClient updated = existing with
            {
                AllowedTools = [.. allowedTools],
                AllowedMailboxes = [.. allowedMailboxes],
                ApprovedAt = now
            };

            _approvedClients[updated.ClientId] = updated;
            _pendingClients.Remove(updated.ClientId);
            PersistApprovedClientsLocked();

            approvedClient = updated;
            return true;
        }
    }

    public bool UpdateApprovedClientPermissions(
        string clientId,
        IReadOnlyList<string> allowedTools,
        IReadOnlyList<string> allowedMailboxes,
        out RegisteredOAuthClient? updatedClient)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            updatedClient = null;
            return false;
        }

        lock (_syncRoot)
        {
            EnsureApprovedLoadedLocked();

            if (!_approvedClients.TryGetValue(clientId, out RegisteredOAuthClient? existing) || !existing.Enabled)
            {
                updatedClient = null;
                return false;
            }

            RegisteredOAuthClient updated = existing with
            {
                AllowedTools = [.. allowedTools],
                AllowedMailboxes = [.. allowedMailboxes]
            };

            _approvedClients[updated.ClientId] = updated;
            PersistApprovedClientsLocked();

            updatedClient = updated;
            return true;
        }
    }

    public bool DeleteClient(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return false;
        }

        lock (_syncRoot)
        {
            EnsureApprovedLoadedLocked();
            PruneExpiredPendingLocked(timeProvider.GetUtcNow());

            if (_approvedClients.Remove(clientId))
            {
                PersistApprovedClientsLocked();
                return true;
            }

            return _pendingClients.Remove(clientId);
        }
    }

    private void PruneExpiredPendingLocked(DateTimeOffset now)
    {
        if (_pendingClients.Count == 0)
        {
            return;
        }

        List<string>? expiredKeys = null;
        foreach (KeyValuePair<string, PendingClientEntry> entry in _pendingClients)
        {
            if (entry.Value.ExpiresAt <= now)
            {
                expiredKeys ??= [];
                expiredKeys.Add(entry.Key);
            }
        }

        if (expiredKeys is null)
        {
            return;
        }

        foreach (string key in expiredKeys)
        {
            _pendingClients.Remove(key);
        }
    }

    private void EnsureApprovedLoadedLocked()
    {
        if (_approvedLoaded)
        {
            return;
        }

        _approvedLoaded = true;
        string? keysPath = configuration[KeysPathConfigurationKey];
        if (string.IsNullOrWhiteSpace(keysPath))
        {
            return;
        }

        string filePath = Path.Combine(keysPath, ClientsFileName);
        if (!File.Exists(filePath))
        {
            return;
        }

        try
        {
            IDataProtector protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
            byte[] protectedBytes = File.ReadAllBytes(filePath);
            byte[] plaintextBytes = protector.Unprotect(protectedBytes);
            List<RegisteredOAuthClient>? loaded = JsonSerializer.Deserialize<List<RegisteredOAuthClient>>(plaintextBytes);

            if (loaded is null)
            {
                return;
            }

            foreach (RegisteredOAuthClient client in loaded)
            {
                if (!string.IsNullOrWhiteSpace(client.ClientId))
                {
                    _approvedClients[client.ClientId] = client with
                    {
                        AllowedMailboxes = client.AllowedMailboxes ?? []
                    };
                }
            }

            logger.LogInformation("Loaded {ClientCount} persisted approved OAuth client(s).", _approvedClients.Count);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            logger.LogWarning(
                ex,
                "Could not load persisted OAuth clients from '{ClientsFilePath}'; starting with empty approved client registry.",
                filePath);
        }
    }

    private void PersistApprovedClientsLocked()
    {
        string? keysPath = configuration[KeysPathConfigurationKey];
        if (string.IsNullOrWhiteSpace(keysPath))
        {
            return;
        }

        IDataProtector protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        byte[] plaintextBytes = JsonSerializer.SerializeToUtf8Bytes(_approvedClients.Values.ToList());
        byte[] protectedBytes = protector.Protect(plaintextBytes);

        Directory.CreateDirectory(keysPath);
        string filePath = Path.Combine(keysPath, ClientsFileName);
        string tempFilePath = Path.Combine(keysPath, $"{ClientsFileName}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(tempFilePath, protectedBytes);
        File.Move(tempFilePath, filePath, overwrite: true);
        logger.LogDebug("Persisted {ClientCount} approved OAuth client(s).", _approvedClients.Count);
    }
}
