using System.Text.Json.Serialization;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// OAuth 2.0 Authorization Server Metadata document (RFC 8414).
/// </summary>
public sealed record class OAuthAuthorizationServerMetadata
{
    [JsonPropertyName("issuer")]
    public required string Issuer { get; init; }

    [JsonPropertyName("authorization_endpoint")]
    public required string AuthorizationEndpoint { get; init; }

    [JsonPropertyName("token_endpoint")]
    public required string TokenEndpoint { get; init; }

    [JsonPropertyName("revocation_endpoint")]
    public required string RevocationEndpoint { get; init; }

    [JsonPropertyName("registration_endpoint")]
    public required string RegistrationEndpoint { get; init; }

    [JsonPropertyName("response_types_supported")]
    public required IReadOnlyList<string> ResponseTypesSupported { get; init; }

    [JsonPropertyName("grant_types_supported")]
    public required IReadOnlyList<string> GrantTypesSupported { get; init; }

    [JsonPropertyName("token_endpoint_auth_methods_supported")]
    public required IReadOnlyList<string> TokenEndpointAuthMethodsSupported { get; init; }

    [JsonPropertyName("code_challenge_methods_supported")]
    public required IReadOnlyList<string> CodeChallengeMethodsSupported { get; init; }

    [JsonPropertyName("scopes_supported")]
    public required IReadOnlyList<string> ScopesSupported { get; init; }
}

/// <summary>
/// Dynamically registered OAuth client record (pending owner approval or approved and persisted).
/// </summary>
public sealed record class RegisteredOAuthClient
{
    public required string ClientId { get; init; }

    public required string ClientName { get; init; }

    public string? ClientSecretHash { get; init; }

    public required string TokenEndpointAuthMethod { get; init; }

    public required IReadOnlyList<string> RedirectUris { get; init; }

    public required IReadOnlyList<string> AllowedGrantTypes { get; init; }

    public required IReadOnlyList<string> AllowedTools { get; init; }

    public IReadOnlyList<string> AllowedMailboxes { get; init; } = [];

    public required DateTimeOffset IssuedAt { get; init; }

    public DateTimeOffset? ApprovedAt { get; init; }

    public bool Enabled { get; init; } = true;
}

/// <summary>
/// Pending dynamically registered OAuth client awaiting owner approval before expiration.
/// </summary>
public sealed record class PendingOAuthClient(RegisteredOAuthClient Client, DateTimeOffset ExpiresAt);

/// <summary>
/// OAuth 2.0 Dynamic Client Registration request payload (RFC 7591).
/// </summary>
public sealed record class ClientRegistrationRequest
{
    [JsonPropertyName("client_name")]
    public string? ClientName { get; init; }

    [JsonPropertyName("redirect_uris")]
    public IReadOnlyList<string>? RedirectUris { get; init; }

    [JsonPropertyName("grant_types")]
    public IReadOnlyList<string>? GrantTypes { get; init; }

    [JsonPropertyName("response_types")]
    public IReadOnlyList<string>? ResponseTypes { get; init; }

    [JsonPropertyName("token_endpoint_auth_method")]
    public string? TokenEndpointAuthMethod { get; init; }

    [JsonPropertyName("scope")]
    public string? Scope { get; init; }
}

/// <summary>
/// OAuth 2.0 Dynamic Client Registration response payload (RFC 7591).
/// </summary>
public sealed record class ClientRegistrationResponse
{
    [JsonPropertyName("client_id")]
    public required string ClientId { get; init; }

    [JsonPropertyName("client_secret")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClientSecret { get; init; }

    [JsonPropertyName("client_id_issued_at")]
    public required long ClientIdIssuedAt { get; init; }

    [JsonPropertyName("client_secret_expires_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ClientSecretExpiresAt { get; init; }

    [JsonPropertyName("client_name")]
    public required string ClientName { get; init; }

    [JsonPropertyName("redirect_uris")]
    public required IReadOnlyList<string> RedirectUris { get; init; }

    [JsonPropertyName("grant_types")]
    public required IReadOnlyList<string> GrantTypes { get; init; }

    [JsonPropertyName("response_types")]
    public required IReadOnlyList<string> ResponseTypes { get; init; }

    [JsonPropertyName("token_endpoint_auth_method")]
    public required string TokenEndpointAuthMethod { get; init; }

    [JsonPropertyName("scope")]
    public required string Scope { get; init; }
}

/// <summary>
/// Issued single-use authorization code state.
/// </summary>
public sealed record class AuthorizationCodeRecord
{
    public required string Code { get; init; }

    public required string ClientId { get; init; }

    public required string RedirectUri { get; init; }

    public required string CodeChallenge { get; init; }

    public required string Scope { get; init; }

    public required string Resource { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>
/// Persisted refresh token record keyed by SHA-256 hash of the raw opaque token.
/// </summary>
public sealed record class RefreshTokenRecord
{
    public required string TokenHash { get; init; }

    public required string ClientId { get; init; }

    public required string Scope { get; init; }

    public required string Resource { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>
/// Outcome of attempting to validate and rotate an OAuth refresh token.
/// </summary>
public enum RefreshTokenRotationStatus
{
    Succeeded,
    GraceReplayed,
    InvalidGrant,
    InvalidTarget
}

/// <summary>
/// Result of validating and rotating an OAuth refresh token.
/// </summary>
public sealed record class RefreshTokenRotationResult
{
    public required RefreshTokenRotationStatus Status { get; init; }

    public string? ClientId { get; init; }

    public string? Scope { get; init; }

    public string? Resource { get; init; }

    public string? RefreshToken { get; init; }
}

/// <summary>
/// Standard OAuth 2.0 token endpoint success payload.
/// </summary>
public sealed record class OAuthTokenResponse
{
    [JsonPropertyName("access_token")]
    public required string AccessToken { get; init; }

    [JsonPropertyName("token_type")]
    public required string TokenType { get; init; }

    [JsonPropertyName("expires_in")]
    public required int ExpiresIn { get; init; }

    [JsonPropertyName("refresh_token")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RefreshToken { get; init; }

    [JsonPropertyName("scope")]
    public required string Scope { get; init; }
}

/// <summary>
/// Standard OAuth 2.0 error payload.
/// </summary>
public sealed record class OAuthErrorResponse
{
    [JsonPropertyName("error")]
    public required string Error { get; init; }

    [JsonPropertyName("error_description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ErrorDescription { get; init; }
}
