using Microsoft.IdentityModel.Tokens;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Provides the symmetric signing key used to sign and validate OAuth JWT access tokens.
/// </summary>
public interface IOAuthSigningKeyProvider
{
    SymmetricSecurityKey GetSigningKey();
}
