using System.Text;
using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class OAuthClientValidatorTests
{
    private static (OAuthClientValidator Validator, IOAuthClientStore Store) CreateValidator(
        List<string>? allowedRedirectHosts = null)
    {
        OAuthServerOptions oauthOptions = new()
        {
            Issuer = "https://mcp.example.com",
            ResourceUri = "https://mcp.example.com/mcp",
            AllowedRedirectHosts = allowedRedirectHosts ?? []
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([])
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddSingleton(TimeProvider.System);
        services.AddConfiguredDataProtection(configuration, "lod-email-management-mcp-validator-tests");
        services.AddSingleton<IOptionsMonitor<OAuthServerOptions>>(new TestOptionsMonitor<OAuthServerOptions>(oauthOptions));
        services.AddSingleton<IOAuthClientStore, DataProtectionOAuthClientStore>();

        ServiceProvider provider = services.BuildServiceProvider();
        IOAuthClientStore store = provider.GetRequiredService<IOAuthClientStore>();

        DateTimeOffset now = DateTimeOffset.UtcNow;

        store.TryRegisterPending(new RegisteredOAuthClient
        {
            ClientId = "muse",
            ClientName = "Muse",
            TokenEndpointAuthMethod = OAuthConstants.AuthMethods.None,
            RedirectUris = ["http://127.0.0.1:8080/callback", "https://muse.example.com/callback"],
            AllowedGrantTypes = [OAuthConstants.GrantTypes.AuthorizationCode, OAuthConstants.GrantTypes.RefreshToken],
            AllowedTools = [],
            AllowedMailboxes = [],
            IssuedAt = now,
            Enabled = true
        }, out _);
        store.ApproveClient("muse", ["list_mailboxes"], ["personal"], out _);

        store.TryRegisterPending(new RegisteredOAuthClient
        {
            ClientId = "chatgpt",
            ClientName = "ChatGPT",
            ClientSecretHash = OAuthClientValidator.ComputeSha256Hex("chatgpt-secret"),
            TokenEndpointAuthMethod = OAuthConstants.AuthMethods.ClientSecretPost,
            RedirectUris = ["https://chatgpt.com/connector_platform_oauth_redirect"],
            AllowedGrantTypes = [OAuthConstants.GrantTypes.AuthorizationCode, OAuthConstants.GrantTypes.RefreshToken],
            AllowedTools = [],
            AllowedMailboxes = [],
            IssuedAt = now,
            Enabled = true
        }, out _);
        store.ApproveClient("chatgpt", ["list_folders"], ["work"], out _);

        store.TryRegisterPending(new RegisteredOAuthClient
        {
            ClientId = "pending-client",
            ClientName = "Pending",
            TokenEndpointAuthMethod = OAuthConstants.AuthMethods.None,
            RedirectUris = ["https://pending.example.com/cb"],
            AllowedGrantTypes = [OAuthConstants.GrantTypes.AuthorizationCode],
            AllowedTools = [],
            AllowedMailboxes = [],
            IssuedAt = now,
            Enabled = true
        }, out _);

        OAuthClientValidator validator = new(store, new TestOptionsMonitor<OAuthServerOptions>(oauthOptions));
        return (validator, store);
    }

    [Fact]
    public void TryGetApprovedClient_ExcludesPendingAndUnknownClients()
    {
        (OAuthClientValidator validator, _) = CreateValidator();

        Assert.True(validator.TryGetApprovedClient("muse", out RegisteredOAuthClient? muse));
        Assert.NotNull(muse);
        Assert.False(validator.TryGetApprovedClient("pending-client", out _));
        Assert.False(validator.TryGetApprovedClient("missing", out _));

        Assert.True(validator.TryGetClientForAuthorization("pending-client", out RegisteredOAuthClient? pending, out bool isApproved));
        Assert.NotNull(pending);
        Assert.False(isApproved);
    }

    [Theory]
    [InlineData("https://chatgpt.com/connector_platform_oauth_redirect", true)]
    [InlineData("http://localhost:54321/callback", true)]
    [InlineData("http://127.0.0.1:49152/oauth/cb", true)]
    [InlineData("http://[::1]:49152/oauth/cb", true)]
    [InlineData("http://evil.example.com/callback", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://chatgpt.com/cb#frag", false)]
    [InlineData("https://user:pass@chatgpt.com/cb", false)]
    [InlineData("https://169.254.169.254/latest/meta-data", false)]
    [InlineData("https://0.0.0.0/cb", false)]
    [InlineData("", false)]
    public void ValidateRegistrationRedirectUri_EnforcesSchemeHostAndSafetyRules(string redirectUri, bool expected)
    {
        (OAuthClientValidator validator, _) = CreateValidator();

        bool valid = validator.ValidateRegistrationRedirectUri(redirectUri, out _);

        Assert.Equal(expected, valid);
    }

    [Fact]
    public void ValidateRegistrationRedirectUri_EnforcesAllowedRedirectHostsForHttps_WhileAllowingLoopback()
    {
        (OAuthClientValidator validator, _) = CreateValidator(["chatgpt.com", "claude.ai"]);

        Assert.True(validator.ValidateRegistrationRedirectUri("https://chatgpt.com/callback", out _));
        Assert.True(validator.ValidateRegistrationRedirectUri("https://claude.ai/api/mcp/auth_callback", out _));
        Assert.True(validator.ValidateRegistrationRedirectUri("http://127.0.0.1:5000/callback", out _));
        Assert.False(validator.ValidateRegistrationRedirectUri("https://untrusted.example.com/callback", out _));
    }

    [Theory]
    [InlineData("https://muse.example.com/callback", true)]
    [InlineData("http://127.0.0.1:54321/callback", true)]
    [InlineData("http://127.0.0.1:54321/other", false)]
    [InlineData("http://localhost:54321/callback", false)]
    [InlineData("https://evil.example.com/callback", false)]
    public void IsRedirectUriAllowed_RespectsExactAndRfc8252LoopbackPortMatching(string redirectUri, bool expected)
    {
        (OAuthClientValidator validator, _) = CreateValidator();
        validator.TryGetApprovedClient("muse", out RegisteredOAuthClient? muse);

        bool allowed = validator.IsRedirectUriAllowed(muse!, redirectUri);

        Assert.Equal(expected, allowed);
    }

    [Fact]
    public void ValidateClientCredentials_HandlesPublicAndConfidentialClients()
    {
        (OAuthClientValidator validator, _) = CreateValidator();
        validator.TryGetApprovedClient("muse", out RegisteredOAuthClient? publicClient);
        validator.TryGetApprovedClient("chatgpt", out RegisteredOAuthClient? confidentialClient);

        Assert.True(validator.ValidateClientCredentials(publicClient!, new ClientCredentials("muse", null, false)));
        Assert.False(validator.ValidateClientCredentials(publicClient!, new ClientCredentials("muse", "unexpected", false)));
        Assert.False(validator.ValidateClientCredentials(publicClient!, new ClientCredentials("muse", null, true)));

        Assert.True(validator.ValidateClientCredentials(confidentialClient!, new ClientCredentials("chatgpt", "chatgpt-secret", false)));
        Assert.False(validator.ValidateClientCredentials(confidentialClient!, new ClientCredentials("chatgpt", "wrong-secret", false)));
        Assert.False(validator.ValidateClientCredentials(confidentialClient!, new ClientCredentials("chatgpt", "chatgpt-secret", true)));
    }

    [Fact]
    public void ExtractClientCredentials_SupportsBasicAuthAndFormBody()
    {
        (OAuthClientValidator validator, _) = CreateValidator();
        DefaultHttpContext basicContext = new();
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("chatgpt:chatgpt-secret"));
        basicContext.Request.Headers.Authorization = $"Basic {encoded}";
        FormCollection emptyForm = new([]);

        ClientCredentials basicCreds = validator.ExtractClientCredentials(basicContext.Request, emptyForm);
        Assert.Equal("chatgpt", basicCreds.ClientId);
        Assert.Equal("chatgpt-secret", basicCreds.ClientSecret);
        Assert.True(basicCreds.UsedBasicAuth);

        DefaultHttpContext formContext = new();
        FormCollection form = new(new Dictionary<string, StringValues>
        {
            ["client_id"] = "muse",
            ["client_secret"] = "s"
        });

        ClientCredentials formCreds = validator.ExtractClientCredentials(formContext.Request, form);
        Assert.Equal("muse", formCreds.ClientId);
        Assert.Equal("s", formCreds.ClientSecret);
        Assert.False(formCreds.UsedBasicAuth);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("https://mcp.example.com/mcp", true)]
    [InlineData("https://mcp.example.com/mcp/", true)]
    [InlineData("https://other.example.com/mcp", false)]
    public void IsResourceAllowed_ValidatesResourceIndicator(string? resource, bool expected)
    {
        (OAuthClientValidator validator, _) = CreateValidator();

        bool allowed = validator.IsResourceAllowed(resource);

        Assert.Equal(expected, allowed);
    }
}
