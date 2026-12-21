namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Configuration options controlling EF Core SQLite audit logging for MCP tool calls and UI access.
/// </summary>
public sealed record class AuditLoggingOptions
{
    public const string SectionName = "AuditLogging";
    public const string ConnectionStringName = "AuditLog";

    public bool Enabled { get; init; }

    public string ConnectionString { get; init; } = string.Empty;

    public bool LogToolCalls { get; init; } = true;

    public bool LogUiAccess { get; init; } = true;

    public bool IncludeToolArguments { get; init; }

    public bool AutoMigrate { get; init; } = true;

    public string? ResolveConnectionString(IConfiguration configuration)
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString))
        {
            return ConnectionString.Trim();
        }

        string? named = configuration.GetConnectionString(ConnectionStringName);
        return string.IsNullOrWhiteSpace(named) ? null : named.Trim();
    }

    public bool IsEffectivelyEnabled(IConfiguration configuration) =>
        Enabled && !string.IsNullOrWhiteSpace(ResolveConnectionString(configuration));
}
