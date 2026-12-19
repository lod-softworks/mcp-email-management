using Azure.Identity;

namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Registers Azure Key Vault as a configuration source when a valid vault URI is configured.
/// </summary>
public static class AzureKeyVaultExtensions
{
    private static readonly string[] VaultUriKeys =
    [
        "AzureKeyVault:VaultUri",
        "AzureKeyVault:Url",
        "AzureKeyVault:Uri",
        "KeyVault:VaultUri"
    ];

    public static IConfigurationManager AddAzureKeyVault(this IConfigurationManager configuration)
    {
        string? vaultUri = ResolveVaultUri(configuration);

        if (!string.IsNullOrWhiteSpace(vaultUri) && Uri.TryCreate(vaultUri, UriKind.Absolute, out Uri? uri))
        {
            configuration.AddAzureKeyVault(uri, new DefaultAzureCredential());
        }

        return configuration;
    }

    private static string? ResolveVaultUri(IConfiguration configuration)
    {
        foreach (string key in VaultUriKeys)
        {
            string? value = configuration[key];
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }
}
