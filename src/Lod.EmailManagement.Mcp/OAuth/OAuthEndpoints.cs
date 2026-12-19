using System.Text.Json;
using Lod.EmailManagement.Mcp.Configuration;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Maps OAuth 2.1 discovery, Dynamic Client Registration, token, and revocation endpoints.
/// </summary>
public static class OAuthEndpoints
{
    private const int MaxRegistrationBodyBytes = 16 * 1024;
    private const int MaxRedirectUris = 10;
    private const int MaxClientNameLength = 120;
    private const string DefaultClientName = "Unnamed MCP Client";

    public static void MapOAuthEndpoints(this WebApplication app)
    {
        app.MapGet(OAuthConstants.Endpoints.Metadata, GetMetadata)
            .AllowAnonymous();

        app.MapPost(OAuthConstants.Endpoints.Register, HandleRegister)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting(OAuthConstants.RateLimitPolicies.Register);

        app.MapPost(OAuthConstants.Endpoints.Token, HandleToken)
            .AllowAnonymous()
            .DisableAntiforgery();

        app.MapPost(OAuthConstants.Endpoints.Revoke, HandleRevoke)
            .AllowAnonymous()
            .DisableAntiforgery();
    }

    private static IResult GetMetadata(IOptionsMonitor<OAuthServerOptions> oauthOptions)
    {
        OAuthServerOptions options = oauthOptions.CurrentValue;
        string issuer = options.Issuer.TrimEnd('/');

        OAuthAuthorizationServerMetadata metadata = new()
        {
            Issuer = options.Issuer,
            AuthorizationEndpoint = $"{issuer}{OAuthConstants.Endpoints.Authorize}",
            TokenEndpoint = $"{issuer}{OAuthConstants.Endpoints.Token}",
            RevocationEndpoint = $"{issuer}{OAuthConstants.Endpoints.Revoke}",
            RegistrationEndpoint = $"{issuer}{OAuthConstants.Endpoints.Register}",
            ResponseTypesSupported = [OAuthConstants.ResponseTypeCode],
            GrantTypesSupported =
            [
                OAuthConstants.GrantTypes.AuthorizationCode,
                OAuthConstants.GrantTypes.RefreshToken
            ],
            TokenEndpointAuthMethodsSupported =
            [
                OAuthConstants.AuthMethods.None,
                OAuthConstants.AuthMethods.ClientSecretPost,
                OAuthConstants.AuthMethods.ClientSecretBasic
            ],
            CodeChallengeMethodsSupported = [OAuthConstants.PkceMethodS256],
            ScopesSupported = [options.Scope]
        };

        return Results.Ok(metadata);
    }

    private static async Task<IResult> HandleRegister(
        HttpContext httpContext,
        OAuthClientValidator clientValidator,
        OAuthTokenService tokenService,
        IOAuthClientStore clientStore,
        IOptionsMonitor<OAuthServerOptions> oauthOptions,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ILogger logger = CreateEndpointLogger(loggerFactory);
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.Pragma = "no-cache";

        if (httpContext.Request.ContentLength is > MaxRegistrationBodyBytes)
        {
            logger.LogWarning(
                "Rejected OAuth client registration: payload Content-Length {ContentLength} exceeds {MaxBytes} bytes.",
                httpContext.Request.ContentLength,
                MaxRegistrationBodyBytes);
            return BadRequestError(
                OAuthConstants.Errors.InvalidClientMetadata,
                $"Registration payload exceeds maximum size of {MaxRegistrationBodyBytes} bytes.");
        }

        byte[] bodyBytes;
        using (MemoryStream buffer = new())
        {
            byte[] chunk = new byte[4096];
            int totalRead = 0;
            int bytesRead;
            while ((bytesRead = await httpContext.Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > MaxRegistrationBodyBytes)
                {
                    logger.LogWarning(
                        "Rejected OAuth client registration: streamed payload exceeds {MaxBytes} bytes.",
                        MaxRegistrationBodyBytes);
                    return BadRequestError(
                        OAuthConstants.Errors.InvalidClientMetadata,
                        $"Registration payload exceeds maximum size of {MaxRegistrationBodyBytes} bytes.");
                }

                buffer.Write(chunk, 0, bytesRead);
            }

            bodyBytes = buffer.ToArray();
        }

        ClientRegistrationRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<ClientRegistrationRequest>(bodyBytes);
        }
        catch (JsonException)
        {
            logger.LogWarning("Rejected OAuth client registration: invalid JSON payload.");
            return BadRequestError(
                OAuthConstants.Errors.InvalidClientMetadata,
                "Registration payload must be a valid JSON object.");
        }

        if (request is null)
        {
            logger.LogWarning("Rejected OAuth client registration: null JSON payload.");
            return BadRequestError(
                OAuthConstants.Errors.InvalidClientMetadata,
                "Registration payload must be a valid JSON object.");
        }

        string clientName = SanitizeClientName(request.ClientName);

        if (!TryValidateRedirectUris(request.RedirectUris, clientValidator, out List<string> redirectUris, out IResult? errorResult))
        {
            logger.LogWarning(
                "Rejected OAuth client registration for '{ClientName}': redirect_uris validation failed.",
                clientName);
            return errorResult!;
        }

        if (!TryValidateGrantTypes(request.GrantTypes, out List<string> grantTypes, out errorResult))
        {
            logger.LogWarning(
                "Rejected OAuth client registration for '{ClientName}': grant_types validation failed.",
                clientName);
            return errorResult!;
        }

        if (!TryValidateResponseTypes(request.ResponseTypes, out List<string> responseTypes, out errorResult))
        {
            logger.LogWarning(
                "Rejected OAuth client registration for '{ClientName}': response_types validation failed.",
                clientName);
            return errorResult!;
        }

        if (!TryValidateAuthMethod(request.TokenEndpointAuthMethod, out string authMethod, out errorResult))
        {
            logger.LogWarning(
                "Rejected OAuth client registration for '{ClientName}': token_endpoint_auth_method '{AuthMethod}' is unsupported.",
                clientName,
                request.TokenEndpointAuthMethod ?? "(null)");
            return errorResult!;
        }

        string scope = oauthOptions.CurrentValue.Scope;
        string clientId = $"mcp_{tokenService.GenerateOpaqueToken()}";
        DateTimeOffset issuedAt = timeProvider.GetUtcNow();

        string? rawSecret = null;
        string? secretHash = null;
        long? secretExpiresAt = null;

        if (!string.Equals(authMethod, OAuthConstants.AuthMethods.None, StringComparison.Ordinal))
        {
            rawSecret = tokenService.GenerateOpaqueToken();
            secretHash = OAuthClientValidator.ComputeSha256Hex(rawSecret);
            secretExpiresAt = 0;
        }

        RegisteredOAuthClient registeredClient = new()
        {
            ClientId = clientId,
            ClientName = clientName,
            ClientSecretHash = secretHash,
            TokenEndpointAuthMethod = authMethod,
            RedirectUris = redirectUris,
            AllowedGrantTypes = grantTypes,
            AllowedTools = [],
            AllowedMailboxes = [],
            IssuedAt = issuedAt,
            Enabled = true
        };

        if (!clientStore.TryRegisterPending(registeredClient, out string? failureReason))
        {
            logger.LogWarning(
                "Rejected OAuth client registration for '{ClientName}': {Reason}",
                clientName,
                failureReason ?? "Pending client capacity exceeded.");
            return Results.Json(
                new OAuthErrorResponse
                {
                    Error = OAuthConstants.Errors.TemporarilyUnavailable,
                    ErrorDescription = failureReason
                },
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        logger.LogInformation(
            "Registered pending OAuth client '{ClientId}' ({ClientName}). AuthMethod={AuthMethod} GrantTypes={GrantTypes} RedirectUriCount={RedirectUriCount}",
            clientId,
            clientName,
            authMethod,
            string.Join(",", grantTypes),
            redirectUris.Count);

        ClientRegistrationResponse response = new()
        {
            ClientId = clientId,
            ClientSecret = rawSecret,
            ClientIdIssuedAt = issuedAt.ToUnixTimeSeconds(),
            ClientSecretExpiresAt = secretExpiresAt,
            ClientName = clientName,
            RedirectUris = redirectUris,
            GrantTypes = grantTypes,
            ResponseTypes = responseTypes,
            TokenEndpointAuthMethod = authMethod,
            Scope = scope
        };

        return Results.Json(response, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> HandleToken(
        HttpContext httpContext,
        OAuthClientValidator clientValidator,
        OAuthTokenService tokenService,
        IOAuthStore oauthStore,
        IOptionsMonitor<OAuthServerOptions> oauthOptions,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ILogger logger = CreateEndpointLogger(loggerFactory);
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.Pragma = "no-cache";

        if (!httpContext.Request.HasFormContentType)
        {
            logger.LogWarning("Rejected OAuth token request: Content-Type is not form-urlencoded.");
            return BadRequestError(OAuthConstants.Errors.InvalidRequest, "Token requests must use form encoding.");
        }

        IFormCollection form = await httpContext.Request.ReadFormAsync(cancellationToken);
        string grantType = form["grant_type"].FirstOrDefault() ?? string.Empty;

        return grantType switch
        {
            OAuthConstants.GrantTypes.AuthorizationCode => HandleAuthorizationCodeGrant(
                httpContext, form, clientValidator, tokenService, oauthStore, oauthOptions, timeProvider, logger),
            OAuthConstants.GrantTypes.RefreshToken => HandleRefreshTokenGrant(
                httpContext, form, clientValidator, tokenService, oauthStore, oauthOptions, timeProvider, logger),
            _ => RejectUnsupportedGrantType(grantType, logger)
        };
    }

    private static IResult RejectUnsupportedGrantType(string grantType, ILogger logger)
    {
        logger.LogWarning(
            "Rejected OAuth token request: unsupported grant_type '{GrantType}'.",
            string.IsNullOrWhiteSpace(grantType) ? "(missing)" : grantType);
        return BadRequestError(
            OAuthConstants.Errors.UnsupportedGrantType,
            $"Grant type '{grantType}' is not supported.");
    }

    private static async Task<IResult> HandleRevoke(
        HttpContext httpContext,
        IOAuthStore oauthStore,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ILogger logger = CreateEndpointLogger(loggerFactory);

        if (httpContext.Request.HasFormContentType)
        {
            IFormCollection form = await httpContext.Request.ReadFormAsync(cancellationToken);
            string? token = form["token"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(token) && oauthStore.RevokeRefreshToken(token))
            {
                logger.LogInformation("Revoked OAuth refresh token via revocation endpoint.");
            }
        }

        return Results.Ok();
    }

    private static IResult HandleAuthorizationCodeGrant(
        HttpContext httpContext,
        IFormCollection form,
        OAuthClientValidator clientValidator,
        OAuthTokenService tokenService,
        IOAuthStore oauthStore,
        IOptionsMonitor<OAuthServerOptions> oauthOptions,
        TimeProvider timeProvider,
        ILogger logger)
    {
        ClientCredentials credentials = clientValidator.ExtractClientCredentials(httpContext.Request, form);
        string logClientId = credentials.ClientId ?? "(none)";
        if (!clientValidator.TryGetApprovedClient(credentials.ClientId, out RegisteredOAuthClient? client)
            || client is null
            || !client.AllowedGrantTypes.Contains(OAuthConstants.GrantTypes.AuthorizationCode, StringComparer.Ordinal))
        {
            logger.LogWarning(
                "Rejected authorization_code grant with invalid_client: client '{ClientId}' is unknown, unapproved, or not permitted for authorization_code.",
                logClientId);
            return InvalidClientError();
        }

        if (!clientValidator.ValidateClientCredentials(client, credentials))
        {
            logger.LogWarning(
                "Rejected authorization_code grant with invalid_client: credential validation failed for client '{ClientId}'.",
                client.ClientId);
            return InvalidClientError();
        }

        string code = form["code"].FirstOrDefault() ?? string.Empty;
        string redirectUri = form["redirect_uri"].FirstOrDefault() ?? string.Empty;
        string codeVerifier = form["code_verifier"].FirstOrDefault() ?? string.Empty;
        string? requestedResource = form["resource"].FirstOrDefault();

        AuthorizationCodeRecord? record = oauthStore.ConsumeAuthorizationCode(code);
        if (record is null
            || !string.Equals(record.ClientId, credentials.ClientId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(record.RedirectUri, redirectUri, StringComparison.Ordinal)
            || !PkceValidator.VerifyS256(codeVerifier, record.CodeChallenge))
        {
            logger.LogWarning(
                "Rejected authorization_code grant with invalid_grant for client '{ClientId}'.",
                client.ClientId);
            return BadRequestError(OAuthConstants.Errors.InvalidGrant, "Authorization code is invalid or expired.");
        }

        if (!string.IsNullOrWhiteSpace(requestedResource)
            && (!clientValidator.IsResourceAllowed(requestedResource)
                || !OAuthClientValidator.AreSameResource(requestedResource, record.Resource)))
        {
            logger.LogWarning(
                "Rejected authorization_code grant with invalid_target for client '{ClientId}'. RequestedResource={RequestedResource}",
                client.ClientId,
                requestedResource);
            return BadRequestError(OAuthConstants.Errors.InvalidTarget, "Requested resource does not match authorization.");
        }

        bool includeRefreshToken = client.AllowedGrantTypes.Contains(OAuthConstants.GrantTypes.RefreshToken, StringComparer.Ordinal);
        logger.LogInformation(
            "Issued OAuth tokens via authorization_code for client '{ClientId}'. RefreshTokenIssued={RefreshTokenIssued} Resource={Resource}",
            client.ClientId,
            includeRefreshToken,
            record.Resource);

        return IssueTokenResponse(
            client.ClientId,
            record.Scope,
            record.Resource,
            includeRefreshToken,
            tokenService,
            oauthStore,
            oauthOptions.CurrentValue,
            timeProvider);
    }

    private static IResult HandleRefreshTokenGrant(
        HttpContext httpContext,
        IFormCollection form,
        OAuthClientValidator clientValidator,
        OAuthTokenService tokenService,
        IOAuthStore oauthStore,
        IOptionsMonitor<OAuthServerOptions> oauthOptions,
        TimeProvider timeProvider,
        ILogger logger)
    {
        ClientCredentials credentials = clientValidator.ExtractClientCredentials(httpContext.Request, form);
        string rawRefreshToken = form["refresh_token"].FirstOrDefault() ?? string.Empty;
        bool clientIdOmitted = string.IsNullOrWhiteSpace(credentials.ClientId) && !credentials.UsedBasicAuth;

        RegisteredOAuthClient? client;
        if (!clientIdOmitted)
        {
            string logClientId = credentials.ClientId ?? "(none)";
            if (!clientValidator.TryGetApprovedClient(credentials.ClientId, out client)
                || client is null
                || !client.AllowedGrantTypes.Contains(OAuthConstants.GrantTypes.RefreshToken, StringComparer.Ordinal))
            {
                logger.LogWarning(
                    "Rejected refresh_token grant with invalid_client: client '{ClientId}' is unknown, unapproved, or not permitted for refresh_token.",
                    logClientId);
                return InvalidClientError();
            }

            if (!clientValidator.ValidateClientCredentials(client, credentials))
            {
                logger.LogWarning(
                    "Rejected refresh_token grant with invalid_client: credential validation failed for client '{ClientId}'.",
                    client.ClientId);
                return InvalidClientError();
            }
        }
        else
        {
            if (!oauthStore.TryResolveRefreshTokenClientId(rawRefreshToken, out string? resolvedClientId)
                || string.IsNullOrWhiteSpace(resolvedClientId))
            {
                logger.LogWarning(
                    "Rejected refresh_token grant with invalid_grant: refresh token is invalid or expired (ClientIdOmitted=true).");
                return BadRequestError(OAuthConstants.Errors.InvalidGrant, "Refresh token is invalid or expired.");
            }

            if (!clientValidator.TryGetApprovedClient(resolvedClientId, out client)
                || client is null
                || !client.AllowedGrantTypes.Contains(OAuthConstants.GrantTypes.RefreshToken, StringComparer.Ordinal))
            {
                logger.LogWarning(
                    "Rejected refresh_token grant with invalid_client: resolved client '{ClientId}' is unknown, unapproved, or not permitted for refresh_token (ClientIdOmitted=true).",
                    resolvedClientId);
                return InvalidClientError();
            }

            bool isPublicClient =
                string.Equals(client.TokenEndpointAuthMethod, OAuthConstants.AuthMethods.None, StringComparison.Ordinal)
                && string.IsNullOrEmpty(client.ClientSecretHash)
                && string.IsNullOrEmpty(credentials.ClientSecret);

            if (!isPublicClient)
            {
                logger.LogWarning(
                    "Rejected refresh_token grant with invalid_client: confidential client '{ClientId}' ({AuthMethod}) omitted client_id.",
                    client.ClientId,
                    client.TokenEndpointAuthMethod);
                return InvalidClientError();
            }
        }

        string? requestedResource = form["resource"].FirstOrDefault();
        OAuthServerOptions options = oauthOptions.CurrentValue;
        DateTimeOffset replacementExpiresAt = timeProvider.GetUtcNow().AddDays(options.RefreshTokenLifetimeDays);

        RefreshTokenRotationResult rotation = oauthStore.TryRotateRefreshToken(
            rawRefreshToken,
            client.ClientId,
            requestedResource,
            tokenService.GenerateOpaqueToken,
            replacementExpiresAt);

        switch (rotation.Status)
        {
            case RefreshTokenRotationStatus.InvalidGrant:
                logger.LogWarning(
                    "Rejected refresh_token grant with invalid_grant for client '{ClientId}'. ClientIdOmitted={ClientIdOmitted}",
                    client.ClientId,
                    clientIdOmitted);
                return BadRequestError(OAuthConstants.Errors.InvalidGrant, "Refresh token is invalid or expired.");

            case RefreshTokenRotationStatus.InvalidTarget:
                logger.LogWarning(
                    "Rejected refresh_token grant with invalid_target for client '{ClientId}'. ClientIdOmitted={ClientIdOmitted} RequestedResource={RequestedResource}",
                    client.ClientId,
                    clientIdOmitted,
                    requestedResource ?? "(none)");
                return BadRequestError(OAuthConstants.Errors.InvalidTarget, "Requested resource does not match refresh token.");

            case RefreshTokenRotationStatus.Succeeded:
            case RefreshTokenRotationStatus.GraceReplayed:
            {
                bool graceReplay = rotation.Status == RefreshTokenRotationStatus.GraceReplayed;
                logger.LogInformation(
                    "Refreshed OAuth tokens for client '{ClientId}'. ClientIdOmitted={ClientIdOmitted} GraceReplay={GraceReplay} Resource={Resource}",
                    client.ClientId,
                    clientIdOmitted,
                    graceReplay,
                    rotation.Resource);

                return CreateTokenSuccessResult(
                    client.ClientId,
                    rotation.Scope!,
                    rotation.Resource!,
                    rotation.RefreshToken,
                    tokenService,
                    options);
            }

            default:
                throw new InvalidOperationException($"Unexpected refresh token rotation status '{rotation.Status}'.");
        }
    }

    private static IResult IssueTokenResponse(
        string clientId,
        string scope,
        string resource,
        bool includeRefreshToken,
        OAuthTokenService tokenService,
        IOAuthStore oauthStore,
        OAuthServerOptions options,
        TimeProvider timeProvider)
    {
        string? refreshToken = null;

        if (includeRefreshToken)
        {
            refreshToken = tokenService.GenerateOpaqueToken();
            oauthStore.StoreRefreshToken(refreshToken, new RefreshTokenRecord
            {
                TokenHash = string.Empty,
                ClientId = clientId,
                Scope = scope,
                Resource = resource,
                ExpiresAt = timeProvider.GetUtcNow().AddDays(options.RefreshTokenLifetimeDays)
            });
        }

        return CreateTokenSuccessResult(clientId, scope, resource, refreshToken, tokenService, options);
    }

    private static IResult CreateTokenSuccessResult(
        string clientId,
        string scope,
        string resource,
        string? refreshToken,
        OAuthTokenService tokenService,
        OAuthServerOptions options)
    {
        string accessToken = tokenService.CreateAccessToken(clientId, OAuthConstants.OwnerSubject, scope, resource);

        return Results.Ok(new OAuthTokenResponse
        {
            AccessToken = accessToken,
            TokenType = OAuthConstants.BearerTokenType,
            ExpiresIn = options.AccessTokenLifetimeMinutes * 60,
            RefreshToken = refreshToken,
            Scope = scope
        });
    }

    private static bool TryValidateRedirectUris(
        IReadOnlyList<string>? requested,
        OAuthClientValidator clientValidator,
        out List<string> validated,
        out IResult? errorResult)
    {
        validated = [];
        if (requested is null || requested.Count == 0)
        {
            errorResult = BadRequestError(
                OAuthConstants.Errors.InvalidRedirectUri,
                "redirect_uris must include at least one valid redirect URI.");
            return false;
        }

        if (requested.Count > MaxRedirectUris)
        {
            errorResult = BadRequestError(
                OAuthConstants.Errors.InvalidRedirectUri,
                $"redirect_uris must not contain more than {MaxRedirectUris} entries.");
            return false;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string rawUri in requested)
        {
            if (!clientValidator.ValidateRegistrationRedirectUri(rawUri, out string? errorDescription))
            {
                errorResult = BadRequestError(OAuthConstants.Errors.InvalidRedirectUri, errorDescription!);
                return false;
            }

            if (seen.Add(rawUri))
            {
                validated.Add(rawUri);
            }
        }

        errorResult = null;
        return true;
    }

    private static bool TryValidateGrantTypes(
        IReadOnlyList<string>? requested,
        out List<string> validated,
        out IResult? errorResult)
    {
        if (requested is null || requested.Count == 0)
        {
            validated =
            [
                OAuthConstants.GrantTypes.AuthorizationCode,
                OAuthConstants.GrantTypes.RefreshToken
            ];
            errorResult = null;
            return true;
        }

        validated = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string grant in requested)
        {
            if (!string.Equals(grant, OAuthConstants.GrantTypes.AuthorizationCode, StringComparison.Ordinal)
                && !string.Equals(grant, OAuthConstants.GrantTypes.RefreshToken, StringComparison.Ordinal))
            {
                errorResult = BadRequestError(
                    OAuthConstants.Errors.InvalidClientMetadata,
                    $"Grant type '{grant}' is not permitted for dynamic clients.");
                return false;
            }

            if (seen.Add(grant))
            {
                validated.Add(grant);
            }
        }

        if (!seen.Contains(OAuthConstants.GrantTypes.AuthorizationCode))
        {
            errorResult = BadRequestError(
                OAuthConstants.Errors.InvalidClientMetadata,
                "grant_types must include 'authorization_code'.");
            return false;
        }

        errorResult = null;
        return true;
    }

    private static bool TryValidateResponseTypes(
        IReadOnlyList<string>? requested,
        out List<string> validated,
        out IResult? errorResult)
    {
        if (requested is null || requested.Count == 0)
        {
            validated = [OAuthConstants.ResponseTypeCode];
            errorResult = null;
            return true;
        }

        validated = [];
        foreach (string responseType in requested)
        {
            if (!string.Equals(responseType, OAuthConstants.ResponseTypeCode, StringComparison.Ordinal))
            {
                errorResult = BadRequestError(
                    OAuthConstants.Errors.InvalidClientMetadata,
                    $"Response type '{responseType}' is not supported.");
                return false;
            }

            if (!validated.Contains(responseType, StringComparer.Ordinal))
            {
                validated.Add(responseType);
            }
        }

        errorResult = null;
        return true;
    }

    private static bool TryValidateAuthMethod(
        string? requested,
        out string validated,
        out IResult? errorResult)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            validated = OAuthConstants.AuthMethods.None;
            errorResult = null;
            return true;
        }

        if (string.Equals(requested, OAuthConstants.AuthMethods.None, StringComparison.Ordinal)
            || string.Equals(requested, OAuthConstants.AuthMethods.ClientSecretPost, StringComparison.Ordinal)
            || string.Equals(requested, OAuthConstants.AuthMethods.ClientSecretBasic, StringComparison.Ordinal))
        {
            validated = requested;
            errorResult = null;
            return true;
        }

        validated = string.Empty;
        errorResult = BadRequestError(
            OAuthConstants.Errors.InvalidClientMetadata,
            $"token_endpoint_auth_method '{requested}' is not supported.");
        return false;
    }

    private static string SanitizeClientName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return DefaultClientName;
        }

        string cleaned = new(rawName.Trim().Where(static ch => !char.IsControl(ch)).ToArray());
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return DefaultClientName;
        }

        return cleaned.Length > MaxClientNameLength
            ? cleaned[..MaxClientNameLength]
            : cleaned;
    }

    private static ILogger CreateEndpointLogger(ILoggerFactory loggerFactory) =>
        loggerFactory.CreateLogger(typeof(OAuthEndpoints).FullName!);

    private static IResult BadRequestError(string error, string description) =>
        Results.BadRequest(new OAuthErrorResponse
        {
            Error = error,
            ErrorDescription = description
        });

    private static IResult InvalidClientError() =>
        Results.Json(
            new OAuthErrorResponse
            {
                Error = OAuthConstants.Errors.InvalidClient,
                ErrorDescription = "Client authentication failed."
            },
            statusCode: StatusCodes.Status401Unauthorized);
}
