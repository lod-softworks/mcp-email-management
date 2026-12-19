namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Configuration options for the built-in OAuth 2.1 authorization server and Dynamic Client Registration.
/// </summary>
public sealed record class OAuthServerOptions
{
    public const string SectionName = "OAuth";

    public string Issuer { get; set; } = string.Empty;

    public string ResourceUri { get; set; } = string.Empty;

    public int AccessTokenLifetimeMinutes { get; set; } = 60;

    public int RefreshTokenLifetimeDays { get; set; } = 30;

    public int RefreshTokenRotationGraceSeconds { get; set; } = 30;

    public int AuthorizationCodeLifetimeSeconds { get; set; } = 120;

    public string Scope { get; set; } = "mcp:tools";

    public int MaxPendingClients { get; set; } = 100;

    public int PendingClientLifetimeMinutes { get; set; } = 15;

    public List<string> AllowedRedirectHosts { get; set; } = [];

    public int RegistrationRateLimitPermits { get; set; } = 10;

    public int RegistrationRateLimitWindowMinutes { get; set; } = 15;

    public int AuthorizeRateLimitPermits { get; set; } = 10;

    public int AuthorizeRateLimitWindowMinutes { get; set; } = 15;
}
