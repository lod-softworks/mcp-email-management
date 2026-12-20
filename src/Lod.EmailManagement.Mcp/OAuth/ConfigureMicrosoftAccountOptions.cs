using Lod.EmailManagement.Mcp.Audit;
using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.MicrosoftAccount;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Registers the Microsoft Account authentication scheme when <see cref="MicrosoftAuthOptions"/> is configured.
/// </summary>
public sealed class ConfigureMicrosoftAuthenticationScheme(IOptionsMonitor<MicrosoftAuthOptions> microsoftAuthOptions)
    : IConfigureOptions<AuthenticationOptions>
{
    public void Configure(AuthenticationOptions options)
    {
        if (!microsoftAuthOptions.CurrentValue.IsConfigured)
        {
            return;
        }

        if (options.SchemeMap.ContainsKey(MicrosoftAccountDefaults.AuthenticationScheme))
        {
            return;
        }

        options.AddScheme<MicrosoftAccountHandler>(
            MicrosoftAccountDefaults.AuthenticationScheme,
            MicrosoftAccountDefaults.DisplayName);
    }
}

/// <summary>
/// Configures identity-only <see cref="MicrosoftAccountOptions"/> from <see cref="MicrosoftAuthOptions"/> with whitelist validation.
/// </summary>
public sealed class ConfigureMicrosoftAccountOptions(IOptionsMonitor<MicrosoftAuthOptions> microsoftAuthOptions)
    : IConfigureNamedOptions<MicrosoftAccountOptions>
{
    public void Configure(MicrosoftAccountOptions options) =>
        Configure(MicrosoftAccountDefaults.AuthenticationScheme, options);

    public void Configure(string? name, MicrosoftAccountOptions options)
    {
        if (!string.Equals(name, MicrosoftAccountDefaults.AuthenticationScheme, StringComparison.Ordinal))
        {
            return;
        }

        MicrosoftAuthOptions config = microsoftAuthOptions.CurrentValue;
        if (!config.IsConfigured)
        {
            return;
        }

        string tenant = string.IsNullOrWhiteSpace(config.Tenant)
            ? MicrosoftAuthConstants.DefaultTenant
            : config.Tenant.Trim();

        options.ClientId = config.ClientId;
        options.ClientSecret = config.ClientSecret;
        options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.AuthorizationEndpoint = $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/authorize";
        options.TokenEndpoint = $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token";
        options.SaveTokens = false;
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.CorrelationCookie.HttpOnly = true;
        options.CorrelationCookie.IsEssential = true;

        foreach (string scope in config.Scopes)
        {
            if (!string.IsNullOrWhiteSpace(scope)
                && !options.Scope.Contains(scope.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                options.Scope.Add(scope.Trim());
            }
        }

        options.Events.OnTicketReceived = async context =>
        {
            MicrosoftUserWhitelistAuthorizer authorizer = context.HttpContext.RequestServices
                .GetRequiredService<MicrosoftUserWhitelistAuthorizer>();

            if (!authorizer.IsPrincipalAuthorized(context.Principal))
            {
                ILogger logger = context.HttpContext.RequestServices
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger("MicrosoftAuth");
                string? email = MicrosoftUserWhitelistAuthorizer.GetUserEmail(context.Principal);
                logger.LogWarning(
                    "Rejected Microsoft sign-in for non-whitelisted account '{Email}'.",
                    email ?? "<unknown>");

                IAuditLogService? auditLogService = context.HttpContext.RequestServices.GetService<IAuditLogService>();
                TimeProvider timeProvider = context.HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
                if (auditLogService is not null)
                {
                    await auditLogService.RecordUiAccess(
                        new UiAuditLogEntry
                        {
                            TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                            UserEmail = email,
                            Action = AuditConstants.UiActions.LoginDenied,
                            Path = context.HttpContext.Request.Path.Value ?? "/signin-microsoft",
                            HttpMethod = context.HttpContext.Request.Method,
                            StatusCode = StatusCodes.Status302Found,
                            Outcome = AuditConstants.Outcomes.Denied,
                            Detail = "Rejected sign-in for non-whitelisted Microsoft account.",
                            RemoteIp = context.HttpContext.Connection.RemoteIpAddress?.ToString()
                        },
                        context.HttpContext.RequestAborted);
                }

                context.HandleResponse();
                context.Response.Redirect(MicrosoftAuthConstants.AccessDeniedPath);
            }
        };

        options.Events.OnRemoteFailure = context =>
        {
            ILogger logger = context.HttpContext.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("MicrosoftAuth");
            logger.LogWarning(
                context.Failure,
                "Microsoft OAuth remote authentication failed; redirecting back to home.");
            context.HandleResponse();
            context.Response.Redirect("/");
            return Task.CompletedTask;
        };
    }
}
