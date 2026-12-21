using System.Globalization;
using System.Threading.RateLimiting;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.AspNetCore.RateLimiting;

namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Configures per-client-IP rate limiting for Dynamic Client Registration and consent submissions.
/// </summary>
public static class OAuthRateLimitingExtensions
{
    public static IServiceCollection AddConfiguredOAuthRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.OnRejected = async (OnRejectedContext context, CancellationToken cancellationToken) =>
            {
                HttpContext httpContext = context.HttpContext;
                httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
                {
                    httpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                if (httpContext.Request.Path.StartsWithSegments(OAuthConstants.Endpoints.Register, StringComparison.OrdinalIgnoreCase))
                {
                    await httpContext.Response.WriteAsJsonAsync(
                        new OAuthErrorResponse
                        {
                            Error = OAuthConstants.Errors.TemporarilyUnavailable,
                            ErrorDescription = "Client registration rate limit exceeded. Please try again later."
                        },
                        cancellationToken);
                    return;
                }

                httpContext.Response.ContentType = "text/plain; charset=utf-8";
                await httpContext.Response.WriteAsync(
                    "Too many authorization attempts. Please wait and try again.",
                    cancellationToken);
            };

            options.AddPolicy(OAuthConstants.RateLimitPolicies.Register, (HttpContext httpContext) =>
            {
                OAuthServerOptions current = httpContext.RequestServices
                    .GetRequiredService<IOptionsMonitor<OAuthServerOptions>>()
                    .CurrentValue;

                int permits = Math.Max(1, current.RegistrationRateLimitPermits);
                int windowMinutes = Math.Max(1, current.RegistrationRateLimitWindowMinutes);
                string partitionKey = ResolveClientIpKey(httpContext);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permits,
                        Window = TimeSpan.FromMinutes(windowMinutes),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            options.AddPolicy(OAuthConstants.RateLimitPolicies.AuthorizePost, (HttpContext httpContext) =>
            {
                if (!HttpMethods.IsPost(httpContext.Request.Method))
                {
                    return RateLimitPartition.GetNoLimiter("authorize-get");
                }

                OAuthServerOptions current = httpContext.RequestServices
                    .GetRequiredService<IOptionsMonitor<OAuthServerOptions>>()
                    .CurrentValue;

                int permits = Math.Max(1, current.AuthorizeRateLimitPermits);
                int windowMinutes = Math.Max(1, current.AuthorizeRateLimitWindowMinutes);
                string partitionKey = ResolveClientIpKey(httpContext);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permits,
                        Window = TimeSpan.FromMinutes(windowMinutes),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });
        });
    }

    private static string ResolveClientIpKey(HttpContext httpContext) =>
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
