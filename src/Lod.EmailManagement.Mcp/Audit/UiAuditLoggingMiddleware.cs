using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;

namespace Lod.EmailManagement.Mcp.Audit;

/// <summary>
/// Records GET/HEAD requests targeting console UI routes in the audit log database.
/// </summary>
public sealed class UiAuditLoggingMiddleware(RequestDelegate next)
{
    private static readonly string[] AuditedPaths =
    [
        "/",
        "/clients",
        "/audit",
        OAuthConstants.Endpoints.Authorize,
        MicrosoftAuthConstants.AccessDeniedPath
    ];

    public async Task InvokeAsync(
        HttpContext context,
        IAuditLogService auditLogService,
        IOptionsMonitor<AuditLoggingOptions> auditOptions,
        TimeProvider timeProvider)
    {
        if (!ShouldAudit(context, auditLogService, auditOptions.CurrentValue))
        {
            await next(context);
            return;
        }

        await next(context);

        ClaimsPrincipal? principal = await MicrosoftUserWhitelistAuthorizer.ResolveOwnerPrincipal(context);
        string? userEmail = MicrosoftUserWhitelistAuthorizer.GetUserEmail(principal);
        int statusCode = context.Response.StatusCode;
        string outcome = ResolveOutcome(statusCode, context.Response.Headers.Location.ToString());
        string path = context.Request.Path.Value ?? "/";
        string? targetClientId = string.Equals(path, OAuthConstants.Endpoints.Authorize, StringComparison.OrdinalIgnoreCase)
            ? context.Request.Query["client_id"].FirstOrDefault()
            : context.Request.Query["editClient"].FirstOrDefault();

        await auditLogService.RecordUiAccess(
            new UiAuditLogEntry
            {
                TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                UserEmail = userEmail,
                Action = AuditConstants.UiActions.PageView,
                Path = path,
                HttpMethod = context.Request.Method,
                StatusCode = statusCode,
                Outcome = outcome,
                TargetClientId = targetClientId,
                RemoteIp = context.Connection.RemoteIpAddress?.ToString()
            },
            context.RequestAborted);
    }

    private static bool ShouldAudit(
        HttpContext context,
        IAuditLogService auditLogService,
        AuditLoggingOptions options)
    {
        if (!auditLogService.IsEnabled || !options.LogUiAccess)
        {
            return false;
        }

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            return false;
        }

        PathString path = context.Request.Path;
        foreach (string auditedPath in AuditedPaths)
        {
            if (path.Equals(auditedPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveOutcome(int statusCode, string location)
    {
        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            return AuditConstants.Outcomes.Error;
        }

        if (statusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden)
        {
            return AuditConstants.Outcomes.Denied;
        }

        if (statusCode is >= 300 and < 400)
        {
            if (location.StartsWith(MicrosoftAuthConstants.AccessDeniedPath, StringComparison.OrdinalIgnoreCase))
            {
                return AuditConstants.Outcomes.Denied;
            }

            return AuditConstants.Outcomes.Redirect;
        }

        return AuditConstants.Outcomes.Allowed;
    }
}
