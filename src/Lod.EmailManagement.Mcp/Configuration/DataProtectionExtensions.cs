using Microsoft.AspNetCore.DataProtection;

namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Configures ASP.NET Core Data Protection with an application name and optional file-system key persistence.
/// </summary>
public static class DataProtectionExtensions
{
    public static IServiceCollection AddConfiguredDataProtection(
        this IServiceCollection services,
        IConfiguration configuration,
        string applicationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);

        IDataProtectionBuilder dataProtection = services.AddDataProtection().SetApplicationName(applicationName);
        string? keysPath = configuration["DataProtection:KeysPath"];

        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }

        return services;
    }
}
