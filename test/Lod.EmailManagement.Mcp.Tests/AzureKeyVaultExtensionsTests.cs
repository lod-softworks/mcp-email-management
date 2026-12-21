using FluentAssertions;
using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.Extensions.Configuration;

namespace Lod.EmailManagement.Mcp.Tests;

public class AzureKeyVaultExtensionsTests
{
    [Fact]
    public void AddAzureKeyVaultReturnsConfigurationWhenNoVaultUriConfigured()
    {
        ConfigurationManager configuration = new();

        IConfigurationManager result = configuration.AddAzureKeyVault();

        result.Should().BeSameAs(configuration);
    }

    [Theory]
    [InlineData("KeyVault:VaultUri", "")]
    [InlineData("KeyVault:VaultUri", "   ")]
    [InlineData("AzureKeyVault:VaultUri", "")]
    [InlineData("AzureKeyVault:Url", "   ")]
    [InlineData("AzureKeyVault:Uri", "")]
    public void AddAzureKeyVaultReturnsConfigurationWhenVaultUriIsEmptyOrWhitespace(string key, string vaultUri)
    {
        ConfigurationManager configuration = new();
        configuration[key] = vaultUri;

        IConfigurationManager result = configuration.AddAzureKeyVault();

        result.Should().BeSameAs(configuration);
    }

    [Theory]
    [InlineData("KeyVault:VaultUri")]
    [InlineData("AzureKeyVault:VaultUri")]
    [InlineData("AzureKeyVault:Url")]
    [InlineData("AzureKeyVault:Uri")]
    public void AddAzureKeyVaultReturnsConfigurationWhenVaultUriIsInvalid(string key)
    {
        ConfigurationManager configuration = new();
        configuration[key] = "not-a-valid-uri";

        IConfigurationManager result = configuration.AddAzureKeyVault();

        result.Should().BeSameAs(configuration);
    }

    [Fact]
    public void AddAzureKeyVaultChecksAzureKeyVaultPrefixBeforeKeyVault()
    {
        ConfigurationManager configuration = new();
        configuration["AzureKeyVault:VaultUri"] = "";
        configuration["AzureKeyVault:Url"] = "";
        configuration["AzureKeyVault:Uri"] = "";
        configuration["KeyVault:VaultUri"] = "invalid-uri";

        IConfigurationManager result = configuration.AddAzureKeyVault();

        result.Should().BeSameAs(configuration);
    }
}
