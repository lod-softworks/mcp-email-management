namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Configuration options for Microsoft OAuth owner authentication and email/username whitelisting.
/// </summary>
public sealed record class MicrosoftAuthOptions
{
    public const string SectionName = "MicrosoftAuth";

    public string ClientId { get; init; } = string.Empty;

    public string ClientSecret { get; init; } = string.Empty;

    public string Tenant { get; init; } = MicrosoftAuthConstants.DefaultTenant;

    public List<string> AllowedUsers { get; init; } = [];

    public List<string> Scopes { get; init; } = [];

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret);
}
