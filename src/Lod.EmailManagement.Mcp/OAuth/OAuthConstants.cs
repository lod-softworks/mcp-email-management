namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Protocol constants, claim names, endpoints, rate-limit policy names, and error codes for the built-in OAuth 2.1 server.
/// </summary>
public static class OAuthConstants
{
    public const string BearerTokenType = "Bearer";
    public const string ResponseTypeCode = "code";
    public const string PkceMethodS256 = "S256";
    public const string OwnerSubject = "owner";

    public static class Claims
    {
        public const string Subject = "sub";
        public const string ClientId = "client_id";
        public const string Scope = "scope";
        public const string JwtId = "jti";
    }

    public static class GrantTypes
    {
        public const string AuthorizationCode = "authorization_code";
        public const string RefreshToken = "refresh_token";
    }

    public static class Endpoints
    {
        public const string Metadata = "/.well-known/oauth-authorization-server";
        public const string Register = "/oauth/register";
        public const string Authorize = "/oauth/authorize";
        public const string Token = "/oauth/token";
        public const string Revoke = "/oauth/revoke";
    }

    public static class AuthMethods
    {
        public const string None = "none";
        public const string ClientSecretPost = "client_secret_post";
        public const string ClientSecretBasic = "client_secret_basic";
    }

    public static class RateLimitPolicies
    {
        public const string Register = "oauth-register";
        public const string AuthorizePost = "oauth-authorize";
    }

    public static class Errors
    {
        public const string InvalidRequest = "invalid_request";
        public const string InvalidClient = "invalid_client";
        public const string InvalidClientMetadata = "invalid_client_metadata";
        public const string InvalidRedirectUri = "invalid_redirect_uri";
        public const string InvalidGrant = "invalid_grant";
        public const string UnauthorizedClient = "unauthorized_client";
        public const string UnsupportedGrantType = "unsupported_grant_type";
        public const string AccessDenied = "access_denied";
        public const string InvalidTarget = "invalid_target";
        public const string TemporarilyUnavailable = "temporarily_unavailable";
    }
}
