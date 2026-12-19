using System.Security.Cryptography;
using System.Text;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.IdentityModel.Tokens;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class PkceValidatorTests
{
    [Fact]
    public void VerifyS256_ReturnsTrue_WhenVerifierMatchesChallenge()
    {
        string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        string challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        bool result = PkceValidator.VerifyS256(verifier, challenge);

        Assert.True(result);
    }

    [Fact]
    public void VerifyS256_ReturnsFalse_WhenVerifierDoesNotMatchChallenge()
    {
        string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        string wrongChallenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes("different-verifier")));

        bool result = PkceValidator.VerifyS256(verifier, wrongChallenge);

        Assert.False(result);
    }

    [Theory]
    [InlineData(null, "abc")]
    [InlineData("", "abc")]
    [InlineData("   ", "abc")]
    [InlineData("abc", null)]
    [InlineData("abc", "")]
    [InlineData("abc", "   ")]
    public void VerifyS256_ReturnsFalse_WhenInputsAreNullOrWhitespace(string? verifier, string? challenge)
    {
        bool result = PkceValidator.VerifyS256(verifier, challenge);

        Assert.False(result);
    }
}
