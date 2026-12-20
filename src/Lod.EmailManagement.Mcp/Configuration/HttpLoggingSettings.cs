namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Configuration options controlling ASP.NET Core HTTP request and response logging.
/// </summary>
public sealed record class HttpLoggingSettings
{
    public const string SectionName = "HttpLogging";

    public bool Enabled { get; init; } = true;

    public bool CombineLogs { get; init; } = true;

    public bool ExcludeHealthCheck { get; init; } = true;

    public bool ExcludeStaticFiles { get; init; } = true;

    public List<string> AllowedRequestHeaders { get; init; } = [];

    public List<string> AllowedResponseHeaders { get; init; } = [];
}
