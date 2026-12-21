using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class DataProtectionOAuthSigningKeyProviderTests
{
    private const string ApplicationName = "lod-email-management-mcp-signing-key-tests";
    private const string ProtectedKeyFileName = "oauth-signing-key.protected";

    [Fact]
    public void GetSigningKey_WithoutKeysPath_GeneratesAndCaches64ByteKey()
    {
        using ServiceProvider provider = BuildProvider(keysPath: null);
        IOAuthSigningKeyProvider keyProvider = provider.GetRequiredService<IOAuthSigningKeyProvider>();

        SymmetricSecurityKey first = keyProvider.GetSigningKey();
        SymmetricSecurityKey second = keyProvider.GetSigningKey();

        Assert.Equal(64, first.Key.Length);
        Assert.Same(first, second);
    }

    [Fact]
    public void GetSigningKey_WithKeysPath_PersistsEncryptedKeyAndReusesAcrossRestarts()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-signing-key-tests-{Guid.NewGuid():N}");

        try
        {
            byte[] initialKeyBytes;
            using (ServiceProvider firstRun = BuildProvider(tempDirectory))
            {
                IOAuthSigningKeyProvider firstProvider = firstRun.GetRequiredService<IOAuthSigningKeyProvider>();
                SymmetricSecurityKey firstKey = firstProvider.GetSigningKey();
                Assert.Equal(64, firstKey.Key.Length);
                initialKeyBytes = firstKey.Key;
            }

            string keyFilePath = Path.Combine(tempDirectory, ProtectedKeyFileName);
            Assert.True(File.Exists(keyFilePath));
            byte[] storedBytes = File.ReadAllBytes(keyFilePath);
            Assert.NotEqual(initialKeyBytes, storedBytes);

            using ServiceProvider secondRun = BuildProvider(tempDirectory);
            IOAuthSigningKeyProvider secondProvider = secondRun.GetRequiredService<IOAuthSigningKeyProvider>();
            SymmetricSecurityKey reloadedKey = secondProvider.GetSigningKey();

            Assert.Equal(initialKeyBytes, reloadedKey.Key);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public void GetSigningKey_RegeneratesKey_WhenPersistedFileIsCorrupted()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-signing-key-corrupt-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(tempDirectory);
            string keyFilePath = Path.Combine(tempDirectory, ProtectedKeyFileName);
            File.WriteAllBytes(keyFilePath, [1, 2, 3, 4, 5]);

            using ServiceProvider provider = BuildProvider(tempDirectory);
            IOAuthSigningKeyProvider keyProvider = provider.GetRequiredService<IOAuthSigningKeyProvider>();
            SymmetricSecurityKey recoveredKey = keyProvider.GetSigningKey();

            Assert.Equal(64, recoveredKey.Key.Length);

            using ServiceProvider verifyReload = BuildProvider(tempDirectory);
            IOAuthSigningKeyProvider verifyProvider = verifyReload.GetRequiredService<IOAuthSigningKeyProvider>();
            Assert.Equal(recoveredKey.Key, verifyProvider.GetSigningKey().Key);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    private static ServiceProvider BuildProvider(string? keysPath)
    {
        Dictionary<string, string?> values = [];
        if (keysPath is not null)
        {
            values["DataProtection:KeysPath"] = keysPath;
        }

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddConfiguredDataProtection(configuration, ApplicationName);
        services.AddSingleton<IOAuthSigningKeyProvider, DataProtectionOAuthSigningKeyProvider>();

        return services.BuildServiceProvider();
    }
}
