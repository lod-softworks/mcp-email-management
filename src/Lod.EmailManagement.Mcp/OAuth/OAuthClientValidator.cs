using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Lod.EmailManagement.Mcp.Configuration;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Extracted OAuth client credentials from HTTP Basic authentication or form parameters.
/// </summary>
public sealed record class ClientCredentials(string? ClientId, string? ClientSecret, bool UsedBasicAuth);

/// <summary>
/// Validates dynamically registered OAuth clients, redirect URIs, credentials, and target resource indicators.
/// </summary>
public sealed class OAuthClientValidator(
    IOAuthClientStore clientStore,
    IOptionsMonitor<OAuthServerOptions> oauthOptions)
{
    private const int MaxRedirectUriLength = 2048;

    public bool TryGetApprovedClient(string? clientId, out RegisteredOAuthClient? client) =>
        clientStore.TryGetApprovedClient(clientId, out client);

    public bool TryGetClientForAuthorization(
        string? clientId,
        out RegisteredOAuthClient? client,
        out bool isApproved) =>
        clientStore.TryGetClientForAuthorization(clientId, out client, out isApproved);

    public bool ValidateRegistrationRedirectUri(string? redirectUri, out string? errorDescription)
    {
        if (string.IsNullOrWhiteSpace(redirectUri))
        {
            errorDescription = "redirect_uris entries must be non-empty URIs.";
            return false;
        }

        if (redirectUri.Length > MaxRedirectUriLength)
        {
            errorDescription = $"redirect_uris entries must not exceed {MaxRedirectUriLength} characters.";
            return false;
        }

        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out Uri? uri))
        {
            errorDescription = $"Redirect URI '{redirectUri}' is not a valid absolute URI.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            errorDescription = "Redirect URIs must not contain a fragment component.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            errorDescription = "Redirect URIs must not contain userinfo credentials.";
            return false;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            if (IsLoopbackHost(uri))
            {
                errorDescription = null;
                return true;
            }

            errorDescription = "Plain HTTP redirect URIs are only permitted for loopback hosts (localhost, 127.0.0.1, ::1).";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errorDescription = $"Redirect URI scheme '{uri.Scheme}' is not supported. Use https:// or loopback http://.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.DnsSafeHost) || IsDisallowedHttpsHost(uri))
        {
            errorDescription = $"Redirect URI host '{uri.DnsSafeHost}' is not permitted.";
            return false;
        }

        List<string> allowedHosts = oauthOptions.CurrentValue.AllowedRedirectHosts;
        if (allowedHosts.Count > 0 && !IsHostAllowlisted(uri.DnsSafeHost, allowedHosts))
        {
            errorDescription = $"Redirect URI host '{uri.DnsSafeHost}' is not in OAuth:AllowedRedirectHosts.";
            return false;
        }

        errorDescription = null;
        return true;
    }

    public bool IsRedirectUriAllowed(RegisteredOAuthClient client, string? redirectUri)
    {
        if (string.IsNullOrWhiteSpace(redirectUri)
            || !Uri.TryCreate(redirectUri, UriKind.Absolute, out Uri? requestedUri)
            || !string.IsNullOrEmpty(requestedUri.Fragment)
            || !string.IsNullOrEmpty(requestedUri.UserInfo))
        {
            return false;
        }

        foreach (string allowed in client.RedirectUris)
        {
            if (string.Equals(allowed, redirectUri, StringComparison.Ordinal))
            {
                return true;
            }

            // RFC 8252 Section 7.3 allows ephemeral loopback ports to vary for native clients.
            if (Uri.TryCreate(allowed, UriKind.Absolute, out Uri? registeredUri)
                && IsLoopbackHttpUri(registeredUri)
                && IsLoopbackHttpUri(requestedUri)
                && string.Equals(registeredUri.Host, requestedUri.Host, StringComparison.OrdinalIgnoreCase)
                && string.Equals(registeredUri.AbsolutePath, requestedUri.AbsolutePath, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public ClientCredentials ExtractClientCredentials(HttpRequest request, IFormCollection form)
    {
        string? authHeader = request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(authHeader)
            && AuthenticationHeaderValue.TryParse(authHeader, out AuthenticationHeaderValue? parsed)
            && string.Equals(parsed.Scheme, "Basic", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(parsed.Parameter))
        {
            try
            {
                byte[] decodedBytes = Convert.FromBase64String(parsed.Parameter);
                string decoded = Encoding.UTF8.GetString(decodedBytes);
                int separatorIndex = decoded.IndexOf(':', StringComparison.Ordinal);
                if (separatorIndex > 0)
                {
                    string basicId = Uri.UnescapeDataString(decoded[..separatorIndex]);
                    string basicSecret = Uri.UnescapeDataString(decoded[(separatorIndex + 1)..]);
                    return new ClientCredentials(basicId, basicSecret, true);
                }
            }
            catch (FormatException)
            {
                return new ClientCredentials(null, null, true);
            }

            return new ClientCredentials(null, null, true);
        }

        string? formClientId = form["client_id"].FirstOrDefault();
        string? formClientSecret = form["client_secret"].FirstOrDefault();
        return new ClientCredentials(formClientId, formClientSecret, false);
    }

    public bool ValidateClientCredentials(
        RegisteredOAuthClient client,
        ClientCredentials credentials)
    {
        bool isPublicClient = string.Equals(
            client.TokenEndpointAuthMethod,
            OAuthConstants.AuthMethods.None,
            StringComparison.Ordinal);

        if (isPublicClient || string.IsNullOrEmpty(client.ClientSecretHash))
        {
            return !credentials.UsedBasicAuth && string.IsNullOrEmpty(credentials.ClientSecret);
        }

        if (string.Equals(client.TokenEndpointAuthMethod, OAuthConstants.AuthMethods.ClientSecretBasic, StringComparison.Ordinal)
            && !credentials.UsedBasicAuth)
        {
            return false;
        }

        if (string.Equals(client.TokenEndpointAuthMethod, OAuthConstants.AuthMethods.ClientSecretPost, StringComparison.Ordinal)
            && credentials.UsedBasicAuth)
        {
            return false;
        }

        if (string.IsNullOrEmpty(credentials.ClientSecret))
        {
            return false;
        }

        string providedHash = ComputeSha256Hex(credentials.ClientSecret);
        return FixedTimeEqualsSha256(client.ClientSecretHash, providedHash);
    }

    public bool IsResourceAllowed(string? resource)
    {
        if (string.IsNullOrWhiteSpace(resource))
        {
            return true;
        }

        if (!Uri.TryCreate(resource, UriKind.Absolute, out Uri? _)
            || !Uri.TryCreate(oauthOptions.CurrentValue.ResourceUri, UriKind.Absolute, out Uri? _))
        {
            return false;
        }

        return AreSameResource(resource, oauthOptions.CurrentValue.ResourceUri);
    }

    public static bool AreSameResource(string left, string right)
    {
        if (!Uri.TryCreate(left, UriKind.Absolute, out Uri? leftUri)
            || !Uri.TryCreate(right, UriKind.Absolute, out Uri? rightUri))
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(
            leftUri.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            rightUri.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            StringComparison.OrdinalIgnoreCase);
    }

    public string ResolveEffectiveResource(string? requestedResource) =>
        string.IsNullOrWhiteSpace(requestedResource)
            ? oauthOptions.CurrentValue.ResourceUri
            : requestedResource;

    public static string ComputeSha256Hex(string value)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash);
    }

    public static bool FixedTimeEqualsSha256(string expected, string provided)
    {
        byte[] expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        byte[] providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(expectedHash, providedHash);
    }

    private static bool IsLoopbackHttpUri(Uri uri) =>
        string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && IsLoopbackHost(uri);

    private static bool IsLoopbackHost(Uri uri)
    {
        if (string.Equals(uri.DnsSafeHost, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(uri.DnsSafeHost, out IPAddress? ip) && IPAddress.IsLoopback(ip);
    }

    private static bool IsDisallowedHttpsHost(Uri uri)
    {
        if (!IPAddress.TryParse(uri.DnsSafeHost, out IPAddress? ip))
        {
            return false;
        }

        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (ip.IsIPv6LinkLocal)
        {
            return true;
        }

        byte[] bytes = ip.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
    }

    private static bool IsHostAllowlisted(string host, List<string> allowedHosts)
    {
        foreach (string allowed in allowedHosts)
        {
            if (string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
