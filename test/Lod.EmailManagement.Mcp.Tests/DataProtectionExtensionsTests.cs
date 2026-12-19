using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class DataProtectionExtensionsTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AddConfiguredDataProtection_Throws_WhenApplicationNameIsEmptyOrWhitespace(string applicationName)
    {
        ServiceCollection services = new();
        IConfiguration configuration = new ConfigurationBuilder().Build();

        Assert.Throws<ArgumentException>(() =>
            services.AddConfiguredDataProtection(configuration, applicationName));
    }

    [Fact]
    public void AddConfiguredDataProtection_Throws_WhenApplicationNameIsNull()
    {
        ServiceCollection services = new();
        IConfiguration configuration = new ConfigurationBuilder().Build();

        Assert.Throws<ArgumentNullException>(() =>
            services.AddConfiguredDataProtection(configuration, null!));
    }

    [Fact]
    public void AddConfiguredDataProtection_RegistersProvider_WithoutKeysPath()
    {
        ServiceCollection services = new();
        IConfiguration configuration = new ConfigurationBuilder().Build();

        services.AddConfiguredDataProtection(configuration, "lod-email-management-mcp-test");

        using ServiceProvider provider = services.BuildServiceProvider();
        IDataProtectionProvider dataProtection = provider.GetRequiredService<IDataProtectionProvider>();
        IDataProtector protector = dataProtection.CreateProtector("purpose");

        string protectedValue = protector.Protect("hello");
        Assert.Equal("hello", protector.Unprotect(protectedValue));
    }

    [Fact]
    public void AddConfiguredDataProtection_PersistsKeysToConfiguredDirectory()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-dp-tests-{Guid.NewGuid():N}");

        try
        {
            ServiceCollection services = new();
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DataProtection:KeysPath"] = tempDirectory
                })
                .Build();

            services.AddConfiguredDataProtection(configuration, "lod-email-management-mcp-test");

            using ServiceProvider provider = services.BuildServiceProvider();
            IDataProtectionProvider dataProtection = provider.GetRequiredService<IDataProtectionProvider>();
            IDataProtector protector = dataProtection.CreateProtector("purpose");

            string protectedValue = protector.Protect("secret-payload");
            Assert.Equal("secret-payload", protector.Unprotect(protectedValue));
            Assert.True(Directory.Exists(tempDirectory));
            Assert.NotEmpty(Directory.GetFiles(tempDirectory, "key-*.xml"));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }
}
