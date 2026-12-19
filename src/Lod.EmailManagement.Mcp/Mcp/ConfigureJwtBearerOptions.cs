using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Lod.EmailManagement.Mcp.Mcp;

/// <summary>
/// Configures JWT Bearer token validation using <see cref="OAuthServerOptions"/> and <see cref="IOAuthSigningKeyProvider"/>.
/// </summary>
public sealed class ConfigureJwtBearerOptions(
    IOptionsMonitor<OAuthServerOptions> oauthOptions,
    IOAuthSigningKeyProvider signingKeyProvider)
    : IConfigureNamedOptions<JwtBearerOptions>
{
    public void Configure(JwtBearerOptions options) =>
        Configure(JwtBearerDefaults.AuthenticationScheme, options);

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (!string.Equals(name, JwtBearerDefaults.AuthenticationScheme, StringComparison.Ordinal))
        {
            return;
        }

        OAuthServerOptions oauth = oauthOptions.CurrentValue;
        string normalizedResource = oauth.ResourceUri.TrimEnd('/');
        SymmetricSecurityKey signingKey = signingKeyProvider.GetSigningKey();

        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = oauth.Issuer,
            ValidateAudience = true,
            ValidAudiences = [normalizedResource, $"{normalizedResource}/"],
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            NameClaimType = OAuthConstants.Claims.ClientId
        };
    }
}
