using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Auto-generates the OAuth JWT signing key and persists it encrypted via ASP.NET Core Data Protection when configured.
/// </summary>
public sealed class DataProtectionOAuthSigningKeyProvider(
    IDataProtectionProvider dataProtectionProvider,
    IConfiguration configuration,
    ILogger<DataProtectionOAuthSigningKeyProvider> logger) : IOAuthSigningKeyProvider
{
    private const string ProtectorPurpose = "Lod.EmailManagement.Mcp.OAuth.SigningKey.v1";
    private const string KeyFileName = "oauth-signing-key.protected";
    private const string KeysPathConfigurationKey = "DataProtection:KeysPath";
    private const int SigningKeySizeBytes = 64;
    private const int MinimumKeySizeBytes = 32;

    private readonly Lock _syncRoot = new();
    private SymmetricSecurityKey? _cachedKey;

    public SymmetricSecurityKey GetSigningKey()
    {
        lock (_syncRoot)
        {
            if (_cachedKey is not null)
            {
                return _cachedKey;
            }

            _cachedKey = LoadOrCreateSigningKey();
            return _cachedKey;
        }
    }

    private SymmetricSecurityKey LoadOrCreateSigningKey()
    {
        string? keysPath = configuration[KeysPathConfigurationKey];
        if (string.IsNullOrWhiteSpace(keysPath))
        {
            byte[] ephemeralKey = RandomNumberGenerator.GetBytes(SigningKeySizeBytes);
            return new SymmetricSecurityKey(ephemeralKey);
        }

        IDataProtector protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        string keyFilePath = Path.Combine(keysPath, KeyFileName);

        if (File.Exists(keyFilePath))
        {
            try
            {
                byte[] protectedBytes = File.ReadAllBytes(keyFilePath);
                byte[] existingKey = protector.Unprotect(protectedBytes);
                if (existingKey.Length >= MinimumKeySizeBytes)
                {
                    return new SymmetricSecurityKey(existingKey);
                }

                logger.LogWarning("Persisted OAuth signing key in '{KeyFilePath}' was shorter than {MinimumBytes} bytes; regenerating.", keyFilePath, MinimumKeySizeBytes);
            }
            catch (CryptographicException ex)
            {
                logger.LogWarning(ex, "Could not unprotect OAuth signing key in '{KeyFilePath}'; regenerating.", keyFilePath);
            }
        }

        byte[] generatedKey = RandomNumberGenerator.GetBytes(SigningKeySizeBytes);
        byte[] protectedPayload = protector.Protect(generatedKey);

        Directory.CreateDirectory(keysPath);
        string tempFilePath = Path.Combine(keysPath, $"{KeyFileName}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(tempFilePath, protectedPayload);
        File.Move(tempFilePath, keyFilePath, overwrite: true);

        return new SymmetricSecurityKey(generatedKey);
    }
}
