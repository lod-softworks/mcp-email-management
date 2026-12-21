namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Stores and atomically consumes single-use OAuth authorization codes and refresh tokens.
/// </summary>
public interface IOAuthStore
{
    void StoreAuthorizationCode(AuthorizationCodeRecord record);

    AuthorizationCodeRecord? ConsumeAuthorizationCode(string code);

    void StoreRefreshToken(string rawToken, RefreshTokenRecord record);

    bool TryResolveRefreshTokenClientId(string rawToken, out string? clientId);

    RefreshTokenRotationResult TryRotateRefreshToken(
        string rawToken,
        string expectedClientId,
        string? requestedResource,
        Func<string> generateReplacementToken,
        DateTimeOffset replacementExpiresAt);

    bool RevokeRefreshToken(string rawToken);

    void RevokeClientTokens(string clientId);
}
