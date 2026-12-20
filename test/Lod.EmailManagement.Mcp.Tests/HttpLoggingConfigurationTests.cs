using Lod.EmailManagement.Mcp.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class HttpLoggingConfigurationTests
{
    [Fact]
    public void AddConfiguredHttpLogging_ExcludesQueryAndBodies_AndFiltersSensitiveHeaders()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["HttpLogging:Enabled"] = "true",
                ["HttpLogging:CombineLogs"] = "true",
                ["HttpLogging:AllowedRequestHeaders:0"] = "Authorization",
                ["HttpLogging:AllowedRequestHeaders:1"] = "Cookie",
                ["HttpLogging:AllowedRequestHeaders:2"] = "X-API-Key",
                ["HttpLogging:AllowedRequestHeaders:3"] = "Proxy-Authorization",
                ["HttpLogging:AllowedRequestHeaders:4"] = "X-Correlation-Id",
                ["HttpLogging:AllowedResponseHeaders:0"] = "Set-Cookie",
                ["HttpLogging:AllowedResponseHeaders:1"] = "X-Custom-Response"
            })
            .Build();

        ServiceCollection services = new();
        services.AddConfiguredHttpLogging(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        HttpLoggingOptions options = provider.GetRequiredService<IOptions<HttpLoggingOptions>>().Value;

        Assert.True(options.CombineLogs);
        Assert.False(options.LoggingFields.HasFlag(HttpLoggingFields.RequestQuery));
        Assert.False(options.LoggingFields.HasFlag(HttpLoggingFields.RequestBody));
        Assert.False(options.LoggingFields.HasFlag(HttpLoggingFields.ResponseBody));
        Assert.True(options.LoggingFields.HasFlag(HttpLoggingFields.RequestMethod));
        Assert.True(options.LoggingFields.HasFlag(HttpLoggingFields.RequestPath));
        Assert.True(options.LoggingFields.HasFlag(HttpLoggingFields.ResponseStatusCode));
        Assert.True(options.LoggingFields.HasFlag(HttpLoggingFields.Duration));

        Assert.DoesNotContain("Authorization", options.RequestHeaders, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cookie", options.RequestHeaders, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("X-API-Key", options.RequestHeaders, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Proxy-Authorization", options.RequestHeaders, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("X-Correlation-Id", options.RequestHeaders, StringComparer.OrdinalIgnoreCase);

        Assert.DoesNotContain("Set-Cookie", options.ResponseHeaders, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("X-Custom-Response", options.ResponseHeaders, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/health", true, true, true)]
    [InlineData("/css/site.css", true, true, true)]
    [InlineData("/images/lod-softworks-32x106.png", true, true, true)]
    [InlineData("/favicon.ico", true, true, true)]
    [InlineData("/health", false, true, false)]
    [InlineData("/css/site.css", true, false, false)]
    [InlineData("/mcp", true, true, false)]
    [InlineData("/clients", true, true, false)]
    public async Task SensitivePathHttpLoggingInterceptor_RespectsExclusionFlags(
        string path,
        bool excludeHealth,
        bool excludeStatic,
        bool expectSuppressed)
    {
        HttpLoggingSettings settings = new()
        {
            Enabled = true,
            ExcludeHealthCheck = excludeHealth,
            ExcludeStaticFiles = excludeStatic
        };
        SensitivePathHttpLoggingInterceptor interceptor = new(new TestOptionsMonitor<HttpLoggingSettings>(settings));

        DefaultHttpContext httpContext = new();
        httpContext.Request.Path = path;
        HttpLoggingInterceptorContext logContext = new()
        {
            HttpContext = httpContext,
            LoggingFields = HttpLoggingConfigurationExtensions.SafeLoggingFields
        };

        await interceptor.OnRequestAsync(logContext);

        if (expectSuppressed)
        {
            Assert.Equal(HttpLoggingFields.None, logContext.LoggingFields);
        }
        else
        {
            Assert.Equal(HttpLoggingConfigurationExtensions.SafeLoggingFields, logContext.LoggingFields);
        }
    }
}
