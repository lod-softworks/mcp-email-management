using Microsoft.AspNetCore.HttpLogging;

namespace Lod.EmailManagement.Mcp.Configuration;

/// <summary>
/// Configures ASP.NET Core HTTP logging with safe defaults that exclude credentials, query strings, and bodies.
/// </summary>
public static class HttpLoggingConfigurationExtensions
{
    private static readonly HashSet<string> BlockedSensitiveHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "Cookie",
        "Set-Cookie",
        "X-API-Key",
        "Proxy-Authorization"
    };

    private static readonly string[] DefaultSafeRequestHeaders =
    [
        "Accept",
        "Content-Type",
        "User-Agent",
        "X-Forwarded-For",
        "X-Forwarded-Proto",
        "Mcp-Session-Id"
    ];

    private static readonly string[] DefaultSafeResponseHeaders =
    [
        "Content-Type",
        "Mcp-Session-Id",
        "Retry-After"
    ];

    public const HttpLoggingFields SafeLoggingFields =
        HttpLoggingFields.RequestProtocol
        | HttpLoggingFields.RequestMethod
        | HttpLoggingFields.RequestScheme
        | HttpLoggingFields.RequestPath
        | HttpLoggingFields.RequestHeaders
        | HttpLoggingFields.ResponseStatusCode
        | HttpLoggingFields.ResponseHeaders
        | HttpLoggingFields.Duration;

    public static IServiceCollection AddConfiguredHttpLogging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<HttpLoggingSettings>(configuration.GetSection(HttpLoggingSettings.SectionName));
        HttpLoggingSettings settings = configuration
            .GetSection(HttpLoggingSettings.SectionName)
            .Get<HttpLoggingSettings>() ?? new HttpLoggingSettings();

        services.AddHttpLogging(options =>
        {
            options.CombineLogs = settings.CombineLogs;
            options.LoggingFields = SafeLoggingFields;

            options.RequestHeaders.Clear();
            foreach (string header in DefaultSafeRequestHeaders)
            {
                options.RequestHeaders.Add(header);
            }

            foreach (string header in settings.AllowedRequestHeaders)
            {
                AddSafeHeader(options.RequestHeaders, header);
            }

            options.ResponseHeaders.Clear();
            foreach (string header in DefaultSafeResponseHeaders)
            {
                options.ResponseHeaders.Add(header);
            }

            foreach (string header in settings.AllowedResponseHeaders)
            {
                AddSafeHeader(options.ResponseHeaders, header);
            }
        });

        services.AddHttpLoggingInterceptor<SensitivePathHttpLoggingInterceptor>();
        return services;
    }

    public static bool IsBlockedHeader(string? headerName) =>
        !string.IsNullOrWhiteSpace(headerName) && BlockedSensitiveHeaders.Contains(headerName.Trim());

    private static void AddSafeHeader(ISet<string> target, string? headerName)
    {
        if (string.IsNullOrWhiteSpace(headerName))
        {
            return;
        }

        string trimmed = headerName.Trim();
        if (!BlockedSensitiveHeaders.Contains(trimmed))
        {
            target.Add(trimmed);
        }
    }
}

/// <summary>
/// Suppresses HTTP logging noise for health checks and static asset requests when configured.
/// </summary>
public sealed class SensitivePathHttpLoggingInterceptor(
    IOptionsMonitor<HttpLoggingSettings> settings) : IHttpLoggingInterceptor
{
    public ValueTask OnRequestAsync(HttpLoggingInterceptorContext logContext)
    {
        HttpLoggingSettings current = settings.CurrentValue;
        PathString path = logContext.HttpContext.Request.Path;

        if (current.ExcludeHealthCheck && path.Equals("/health", StringComparison.OrdinalIgnoreCase))
        {
            logContext.LoggingFields = HttpLoggingFields.None;
            return ValueTask.CompletedTask;
        }

        if (current.ExcludeStaticFiles
            && (path.StartsWithSegments("/css", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/images", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase)))
        {
            logContext.LoggingFields = HttpLoggingFields.None;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask OnResponseAsync(HttpLoggingInterceptorContext logContext) => ValueTask.CompletedTask;
}
