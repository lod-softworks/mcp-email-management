namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Constants for Microsoft OAuth owner authentication, cookies, and authorization policies.
/// </summary>
public static class MicrosoftAuthConstants
{
    public const string OwnerPolicy = "OwnerPolicy";
    public const string CookieName = "Lod.EmailManagement.Mcp.Auth";
    public const string LoginPath = "/auth/login";
    public const string LogoutPath = "/auth/logout";
    public const string AccessDeniedPath = "/auth/access-denied";
    public const string DefaultTenant = "consumers";
    public const string SelectAccountPrompt = "select_account";
}
