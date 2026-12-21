using System.Security.Cryptography;
using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Issues signed JWT access tokens and generates opaque authorization codes and refresh tokens.
/// </summary>
public sealed class OAuthTokenService(
    IOptionsMonitor<OAuthServerOptions> oauthOptions,
    IOAuthSigningKeyProvider signingKeyProvider,
    TimeProvider timeProvider)
{
    private readonly JsonWebTokenHandler _tokenHandler = new();

    public string CreateAccessToken(string clientId, string subject, string scope, string audience)
    {
        OAuthServerOptions options = oauthOptions.CurrentValue;
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;
        DateTime expires = now.AddMinutes(options.AccessTokenLifetimeMinutes);

        SymmetricSecurityKey signingKey = signingKeyProvider.GetSigningKey();
        SigningCredentials credentials = new(signingKey, SecurityAlgorithms.HmacSha256);

        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = options.Issuer,
            Audience = audience,
            NotBefore = now,
            IssuedAt = now,
            Expires = expires,
            SigningCredentials = credentials,
            Claims = new Dictionary<string, object>
            {
                [OAuthConstants.Claims.Subject] = subject,
                [OAuthConstants.Claims.ClientId] = clientId,
                [OAuthConstants.Claims.Scope] = scope,
                [OAuthConstants.Claims.JwtId] = Guid.NewGuid().ToString("N")
            }
        };

        return _tokenHandler.CreateToken(descriptor);
    }

    public string GenerateOpaqueToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Base64UrlEncoder.Encode(bytes);
    }
}
