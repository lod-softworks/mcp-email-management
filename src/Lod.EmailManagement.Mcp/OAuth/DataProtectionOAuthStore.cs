using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.AspNetCore.DataProtection;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Thread-safe OAuth authorization code and refresh token store that persists SHA-256-hashed refresh tokens
/// encrypted via ASP.NET Core Data Protection under <c>DataProtection:KeysPath</c>.
/// </summary>
public sealed class DataProtectionOAuthStore(
    IDataProtectionProvider dataProtectionProvider,
    IConfiguration configuration,
    IOptionsMonitor<OAuthServerOptions> oauthOptions,
    TimeProvider timeProvider,
    ILogger<DataProtectionOAuthStore> logger) : IOAuthStore
{
    private const string ProtectorPurpose = "Lod.EmailManagement.Mcp.OAuth.RefreshTokens.v1";
    private const string RefreshTokensFileName = "oauth-refresh-tokens.protected";
    private const string KeysPathConfigurationKey = "DataProtection:KeysPath";

    private sealed record class RotatedRefreshTokenGraceEntry(
        string ClientId,
        string Scope,
        string Resource,
        string ReplacementRefreshToken,
        string ReplacementTokenHash,
        DateTimeOffset GraceExpiresAt);

    private readonly Lock _syncRoot = new();
    private readonly Dictionary<string, AuthorizationCodeRecord> _authorizationCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RefreshTokenRecord> _refreshTokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RotatedRefreshTokenGraceEntry> _recentlyRotatedTokens = new(StringComparer.Ordinal);
    private bool _refreshTokensLoaded;

    public void StoreAuthorizationCode(AuthorizationCodeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        lock (_syncRoot)
        {
            if (PruneExpiredLocked(timeProvider.GetUtcNow()))
            {
                PersistRefreshTokensLocked();
            }

            _authorizationCodes[record.Code] = record;
        }
    }

    public AuthorizationCodeRecord? ConsumeAuthorizationCode(string code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        lock (_syncRoot)
        {
            if (!_authorizationCodes.Remove(code, out AuthorizationCodeRecord? record))
            {
                return null;
            }

            return record.ExpiresAt > timeProvider.GetUtcNow() ? record : null;
        }
    }

    public void StoreRefreshToken(string rawToken, RefreshTokenRecord record)
    {
        ArgumentException.ThrowIfNullOrEmpty(rawToken);
        ArgumentNullException.ThrowIfNull(record);

        lock (_syncRoot)
        {
            EnsureRefreshTokensLoadedLocked();
            PruneExpiredLocked(timeProvider.GetUtcNow());

            string tokenHash = ComputeTokenHash(rawToken);
            _refreshTokens[tokenHash] = record with { TokenHash = tokenHash };
            PersistRefreshTokensLocked();
        }
    }

    public bool TryResolveRefreshTokenClientId(string rawToken, out string? clientId)
    {
        if (string.IsNullOrEmpty(rawToken))
        {
            clientId = null;
            return false;
        }

        lock (_syncRoot)
        {
            EnsureRefreshTokensLoadedLocked();
            DateTimeOffset now = timeProvider.GetUtcNow();
            if (PruneExpiredLocked(now))
            {
                PersistRefreshTokensLocked();
            }

            string tokenHash = ComputeTokenHash(rawToken);
            if (_refreshTokens.TryGetValue(tokenHash, out RefreshTokenRecord? record))
            {
                clientId = record.ClientId;
                return true;
            }

            if (_recentlyRotatedTokens.TryGetValue(tokenHash, out RotatedRefreshTokenGraceEntry? grace)
                && grace.GraceExpiresAt > now
                && _refreshTokens.ContainsKey(grace.ReplacementTokenHash))
            {
                clientId = grace.ClientId;
                return true;
            }

            clientId = null;
            return false;
        }
    }

    public RefreshTokenRotationResult TryRotateRefreshToken(
        string rawToken,
        string expectedClientId,
        string? requestedResource,
        Func<string> generateReplacementToken,
        DateTimeOffset replacementExpiresAt)
    {
        ArgumentNullException.ThrowIfNull(generateReplacementToken);

        lock (_syncRoot)
        {
            EnsureRefreshTokensLoadedLocked();
            DateTimeOffset now = timeProvider.GetUtcNow();
            bool pruned = PruneExpiredLocked(now);

            if (string.IsNullOrEmpty(rawToken))
            {
                if (pruned)
                {
                    PersistRefreshTokensLocked();
                }

                return InvalidGrantResult();
            }

            string tokenHash = ComputeTokenHash(rawToken);

            if (_refreshTokens.TryGetValue(tokenHash, out RefreshTokenRecord? record))
            {
                if (!string.Equals(record.ClientId, expectedClientId, StringComparison.OrdinalIgnoreCase))
                {
                    if (pruned)
                    {
                        PersistRefreshTokensLocked();
                    }

                    return InvalidGrantResult();
                }

                if (!string.IsNullOrWhiteSpace(requestedResource)
                    && !OAuthClientValidator.AreSameResource(requestedResource, record.Resource))
                {
                    if (pruned)
                    {
                        PersistRefreshTokensLocked();
                    }

                    return InvalidTargetResult();
                }

                _refreshTokens.Remove(tokenHash);
                RemoveGraceEntriesForReplacementLocked(tokenHash);

                string replacementRawToken = generateReplacementToken();
                string replacementHash = ComputeTokenHash(replacementRawToken);
                _refreshTokens[replacementHash] = record with
                {
                    TokenHash = replacementHash,
                    ExpiresAt = replacementExpiresAt
                };

                int graceSeconds = Math.Max(0, oauthOptions.CurrentValue.RefreshTokenRotationGraceSeconds);
                if (graceSeconds > 0)
                {
                    _recentlyRotatedTokens[tokenHash] = new RotatedRefreshTokenGraceEntry(
                        record.ClientId,
                        record.Scope,
                        record.Resource,
                        replacementRawToken,
                        replacementHash,
                        now.AddSeconds(graceSeconds));
                }

                PersistRefreshTokensLocked();

                return new RefreshTokenRotationResult
                {
                    Status = RefreshTokenRotationStatus.Succeeded,
                    ClientId = record.ClientId,
                    Scope = record.Scope,
                    Resource = record.Resource,
                    RefreshToken = replacementRawToken
                };
            }

            if (_recentlyRotatedTokens.TryGetValue(tokenHash, out RotatedRefreshTokenGraceEntry? grace)
                && grace.GraceExpiresAt > now
                && _refreshTokens.ContainsKey(grace.ReplacementTokenHash))
            {
                if (!string.Equals(grace.ClientId, expectedClientId, StringComparison.OrdinalIgnoreCase))
                {
                    if (pruned)
                    {
                        PersistRefreshTokensLocked();
                    }

                    return InvalidGrantResult();
                }

                if (!string.IsNullOrWhiteSpace(requestedResource)
                    && !OAuthClientValidator.AreSameResource(requestedResource, grace.Resource))
                {
                    if (pruned)
                    {
                        PersistRefreshTokensLocked();
                    }

                    return InvalidTargetResult();
                }

                if (pruned)
                {
                    PersistRefreshTokensLocked();
                }

                return new RefreshTokenRotationResult
                {
                    Status = RefreshTokenRotationStatus.GraceReplayed,
                    ClientId = grace.ClientId,
                    Scope = grace.Scope,
                    Resource = grace.Resource,
                    RefreshToken = grace.ReplacementRefreshToken
                };
            }

            if (pruned)
            {
                PersistRefreshTokensLocked();
            }

            return InvalidGrantResult();
        }
    }

    public bool RevokeRefreshToken(string rawToken)
    {
        if (string.IsNullOrEmpty(rawToken))
        {
            return false;
        }

        lock (_syncRoot)
        {
            EnsureRefreshTokensLoadedLocked();
            bool pruned = PruneExpiredLocked(timeProvider.GetUtcNow());

            string tokenHash = ComputeTokenHash(rawToken);
            bool removedActive = _refreshTokens.Remove(tokenHash);
            bool removedGrace = _recentlyRotatedTokens.Remove(tokenHash, out RotatedRefreshTokenGraceEntry? grace);
            bool removedReplacement = removedGrace && grace is not null && _refreshTokens.Remove(grace.ReplacementTokenHash);

            RemoveGraceEntriesForReplacementLocked(tokenHash);
            if (removedGrace && grace is not null)
            {
                RemoveGraceEntriesForReplacementLocked(grace.ReplacementTokenHash);
            }

            if (removedActive || removedReplacement || pruned)
            {
                PersistRefreshTokensLocked();
            }

            return removedActive || removedGrace;
        }
    }

    public void RevokeClientTokens(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return;
        }

        lock (_syncRoot)
        {
            EnsureRefreshTokensLoadedLocked();
            bool pruned = PruneExpiredLocked(timeProvider.GetUtcNow());

            RemoveMatchingEntries(_authorizationCodes, entry => string.Equals(entry.ClientId, clientId, StringComparison.OrdinalIgnoreCase));
            int removedRefreshTokens = RemoveMatchingEntries(_refreshTokens, entry => string.Equals(entry.ClientId, clientId, StringComparison.OrdinalIgnoreCase));
            RemoveMatchingEntries(_recentlyRotatedTokens, entry => string.Equals(entry.ClientId, clientId, StringComparison.OrdinalIgnoreCase));

            if (removedRefreshTokens > 0 || pruned)
            {
                PersistRefreshTokensLocked();
            }

            logger.LogInformation(
                "Revoked {RefreshTokenCount} refresh token(s) for OAuth client '{ClientId}'.",
                removedRefreshTokens,
                clientId);
        }
    }

    private void EnsureRefreshTokensLoadedLocked()
    {
        if (_refreshTokensLoaded)
        {
            return;
        }

        _refreshTokensLoaded = true;
        string? keysPath = configuration[KeysPathConfigurationKey];
        if (string.IsNullOrWhiteSpace(keysPath))
        {
            return;
        }

        string filePath = Path.Combine(keysPath, RefreshTokensFileName);
        if (!File.Exists(filePath))
        {
            return;
        }

        try
        {
            IDataProtector protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
            byte[] protectedBytes = File.ReadAllBytes(filePath);
            byte[] plaintextBytes = protector.Unprotect(protectedBytes);
            List<RefreshTokenRecord>? loaded = JsonSerializer.Deserialize<List<RefreshTokenRecord>>(plaintextBytes);

            if (loaded is null)
            {
                return;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            foreach (RefreshTokenRecord record in loaded)
            {
                if (!string.IsNullOrWhiteSpace(record.TokenHash) && record.ExpiresAt > now)
                {
                    _refreshTokens[record.TokenHash] = record;
                }
            }

            logger.LogInformation("Loaded {RefreshTokenCount} persisted OAuth refresh token(s).", _refreshTokens.Count);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            logger.LogWarning(
                ex,
                "Could not load persisted OAuth refresh tokens from '{RefreshTokensFilePath}'; starting with empty refresh token store.",
                filePath);
        }
    }

    private void PersistRefreshTokensLocked()
    {
        string? keysPath = configuration[KeysPathConfigurationKey];
        if (string.IsNullOrWhiteSpace(keysPath))
        {
            return;
        }

        IDataProtector protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        byte[] plaintextBytes = JsonSerializer.SerializeToUtf8Bytes(_refreshTokens.Values.ToList());
        byte[] protectedBytes = protector.Protect(plaintextBytes);

        Directory.CreateDirectory(keysPath);
        string filePath = Path.Combine(keysPath, RefreshTokensFileName);
        string tempFilePath = Path.Combine(keysPath, $"{RefreshTokensFileName}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(tempFilePath, protectedBytes);
        File.Move(tempFilePath, filePath, overwrite: true);
    }

    private bool PruneExpiredLocked(DateTimeOffset now)
    {
        RemoveMatchingEntries(_authorizationCodes, entry => entry.ExpiresAt <= now);
        int removedRefreshTokens = RemoveMatchingEntries(_refreshTokens, entry => entry.ExpiresAt <= now);
        RemoveMatchingEntries(
            _recentlyRotatedTokens,
            entry => entry.GraceExpiresAt <= now || !_refreshTokens.ContainsKey(entry.ReplacementTokenHash));

        return removedRefreshTokens > 0;
    }

    private void RemoveGraceEntriesForReplacementLocked(string replacementTokenHash) =>
        RemoveMatchingEntries(
            _recentlyRotatedTokens,
            entry => string.Equals(entry.ReplacementTokenHash, replacementTokenHash, StringComparison.Ordinal));

    private static int RemoveMatchingEntries<TValue>(Dictionary<string, TValue> dictionary, Func<TValue, bool> predicate)
    {
        if (dictionary.Count == 0)
        {
            return 0;
        }

        List<string>? keysToRemove = null;
        foreach (KeyValuePair<string, TValue> entry in dictionary)
        {
            if (predicate(entry.Value))
            {
                keysToRemove ??= [];
                keysToRemove.Add(entry.Key);
            }
        }

        if (keysToRemove is null)
        {
            return 0;
        }

        foreach (string key in keysToRemove)
        {
            dictionary.Remove(key);
        }

        return keysToRemove.Count;
    }

    private static RefreshTokenRotationResult InvalidGrantResult() =>
        new() { Status = RefreshTokenRotationStatus.InvalidGrant };

    private static RefreshTokenRotationResult InvalidTargetResult() =>
        new() { Status = RefreshTokenRotationStatus.InvalidTarget };

    private static string ComputeTokenHash(string rawToken)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(hash);
    }
}
