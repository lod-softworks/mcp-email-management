using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Validates PKCE S256 code verifiers against authorization code challenges (RFC 7636).
/// </summary>
public static class PkceValidator
{
    public static bool VerifyS256(string? codeVerifier, string? expectedCodeChallenge)
    {
        if (string.IsNullOrWhiteSpace(codeVerifier) || string.IsNullOrWhiteSpace(expectedCodeChallenge))
        {
            return false;
        }

        byte[] challengeBytes = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        string computedChallenge = Base64UrlEncoder.Encode(challengeBytes);

        byte[] computedBytes = Encoding.ASCII.GetBytes(computedChallenge);
        byte[] expectedBytes = Encoding.ASCII.GetBytes(expectedCodeChallenge);

        return computedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(computedBytes, expectedBytes);
    }
}
