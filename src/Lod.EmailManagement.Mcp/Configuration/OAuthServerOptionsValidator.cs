namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Validates <see cref="OAuthServerOptions"/> at startup and on reload.
/// </summary>
public sealed class OAuthServerOptionsValidator : IValidateOptions<OAuthServerOptions>
{
    public ValidateOptionsResult Validate(string? name, OAuthServerOptions options)
    {
        List<string> failures = [];

        if (!IsHttpUri(options.Issuer))
        {
            failures.Add("OAuth:Issuer must be a valid absolute HTTP or HTTPS URI.");
        }

        if (!IsHttpUri(options.ResourceUri))
        {
            failures.Add("OAuth:ResourceUri must be a valid absolute HTTP or HTTPS URI.");
        }

        if (options.AccessTokenLifetimeMinutes <= 0)
        {
            failures.Add("OAuth:AccessTokenLifetimeMinutes must be greater than zero.");
        }

        if (options.RefreshTokenLifetimeDays <= 0)
        {
            failures.Add("OAuth:RefreshTokenLifetimeDays must be greater than zero.");
        }

        if (options.RefreshTokenRotationGraceSeconds < 0)
        {
            failures.Add("OAuth:RefreshTokenRotationGraceSeconds must be zero or greater.");
        }

        if (options.AuthorizationCodeLifetimeSeconds <= 0)
        {
            failures.Add("OAuth:AuthorizationCodeLifetimeSeconds must be greater than zero.");
        }

        if (options.MaxPendingClients <= 0)
        {
            failures.Add("OAuth:MaxPendingClients must be greater than zero.");
        }

        if (options.PendingClientLifetimeMinutes <= 0)
        {
            failures.Add("OAuth:PendingClientLifetimeMinutes must be greater than zero.");
        }

        if (options.RegistrationRateLimitPermits <= 0)
        {
            failures.Add("OAuth:RegistrationRateLimitPermits must be greater than zero.");
        }

        if (options.RegistrationRateLimitWindowMinutes <= 0)
        {
            failures.Add("OAuth:RegistrationRateLimitWindowMinutes must be greater than zero.");
        }

        if (options.AuthorizeRateLimitPermits <= 0)
        {
            failures.Add("OAuth:AuthorizeRateLimitPermits must be greater than zero.");
        }

        if (options.AuthorizeRateLimitWindowMinutes <= 0)
        {
            failures.Add("OAuth:AuthorizeRateLimitWindowMinutes must be greater than zero.");
        }

        foreach (string host in options.AllowedRedirectHosts)
        {
            if (string.IsNullOrWhiteSpace(host)
                || host.Contains("://", StringComparison.Ordinal)
                || host.Contains('/', StringComparison.Ordinal))
            {
                failures.Add($"OAuth:AllowedRedirectHosts entry '{host}' must be a hostname without scheme or path.");
            }
        }

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }

    private static bool IsHttpUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
        && (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
}
