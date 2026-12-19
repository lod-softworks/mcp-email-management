using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Evaluates authenticated Microsoft principals against the configured owner email/username whitelist.
/// </summary>
public sealed class MicrosoftUserWhitelistAuthorizer(IOptionsMonitor<MicrosoftAuthOptions> options)
{
    /// <summary>
    /// Resolves the owner principal from the cookie authentication scheme when the default request scheme is JWT bearer.
    /// </summary>
    public static async Task<ClaimsPrincipal?> ResolveOwnerPrincipal(HttpContext? httpContext)
    {
        if (httpContext is null)
        {
            return null;
        }

        if (httpContext.User.Identity?.IsAuthenticated == true
            && string.Equals(
                httpContext.User.Identity.AuthenticationType,
                CookieAuthenticationDefaults.AuthenticationScheme,
                StringComparison.Ordinal))
        {
            return httpContext.User;
        }

        IAuthenticationService? authService = httpContext.RequestServices?.GetService<IAuthenticationService>();
        if (authService is null)
        {
            return httpContext.User;
        }

        AuthenticateResult cookieAuth = await authService.AuthenticateAsync(
            httpContext,
            CookieAuthenticationDefaults.AuthenticationScheme);
        return cookieAuth.Succeeded ? cookieAuth.Principal : null;
    }

    public static string? GetUserEmail(ClaimsPrincipal? principal)
    {
        if (principal is null)
        {
            return null;
        }

        string?[] candidates =
        [
            principal.FindFirstValue(ClaimTypes.Email),
            principal.FindFirstValue("email"),
            principal.FindFirstValue("preferred_username"),
            principal.FindFirstValue(ClaimTypes.Upn)
        ];

        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return null;
    }

    public static string? GetUserFirstName(ClaimsPrincipal? principal)
    {
        if (principal is null)
        {
            return null;
        }

        string?[] givenNameCandidates =
        [
            principal.FindFirstValue(ClaimTypes.GivenName),
            principal.FindFirstValue("given_name"),
            principal.FindFirstValue("givenName")
        ];

        foreach (string? candidate in givenNameCandidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        string?[] fullNameCandidates =
        [
            principal.FindFirstValue(ClaimTypes.Name),
            principal.FindFirstValue("name")
        ];

        foreach (string? fullName in fullNameCandidates)
        {
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                string trimmed = fullName.Trim();
                int separatorIndex = trimmed.IndexOfAny([' ', '\t']);
                return separatorIndex > 0 ? trimmed[..separatorIndex] : trimmed;
            }
        }

        string? email = GetUserEmail(principal);
        if (!string.IsNullOrWhiteSpace(email))
        {
            int atIndex = email.IndexOf('@');
            return atIndex > 0 ? email[..atIndex] : email;
        }

        return null;
    }

    public bool IsEmailAllowed(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        List<string> allowedUsers = options.CurrentValue.AllowedUsers;
        if (allowedUsers.Count == 0)
        {
            return false;
        }

        string trimmedEmail = email.Trim();
        foreach (string allowedUser in allowedUsers)
        {
            if (!string.IsNullOrWhiteSpace(allowedUser)
                && string.Equals(allowedUser.Trim(), trimmedEmail, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsPrincipalAuthorized(ClaimsPrincipal? principal) =>
        principal?.Identity?.IsAuthenticated == true
        && IsEmailAllowed(GetUserEmail(principal));
}
