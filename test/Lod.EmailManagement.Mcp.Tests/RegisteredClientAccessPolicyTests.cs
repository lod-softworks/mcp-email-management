using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.Mcp;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class RegisteredClientAccessPolicyTests
{
    private static (RegisteredClientToolAccessPolicy ToolPolicy, RegisteredClientMailboxAccessPolicy MailboxPolicy) CreatePolicies()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([])
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddSingleton(TimeProvider.System);
        services.AddConfiguredDataProtection(configuration, "lod-email-management-mcp-policy-tests");
        services.Configure<OAuthServerOptions>(static options =>
        {
            options.Issuer = "https://mcp.example.com";
            options.ResourceUri = "https://mcp.example.com/mcp";
        });
        services.AddSingleton<IOAuthClientStore, DataProtectionOAuthClientStore>();

        ServiceProvider provider = services.BuildServiceProvider();
        IOAuthClientStore store = provider.GetRequiredService<IOAuthClientStore>();

        DateTimeOffset now = DateTimeOffset.UtcNow;

        store.TryRegisterPending(new RegisteredOAuthClient
        {
            ClientId = "muse",
            ClientName = "Muse",
            TokenEndpointAuthMethod = OAuthConstants.AuthMethods.None,
            RedirectUris = ["http://localhost:8080/cb"],
            AllowedGrantTypes = [OAuthConstants.GrantTypes.AuthorizationCode],
            AllowedTools = [],
            AllowedMailboxes = [],
            IssuedAt = now,
            Enabled = true
        }, out _);
        store.ApproveClient("muse", ["list_mailboxes", "list_folders"], ["personal"], out _);

        store.TryRegisterPending(new RegisteredOAuthClient
        {
            ClientId = "admin-agent",
            ClientName = "Admin",
            TokenEndpointAuthMethod = OAuthConstants.AuthMethods.None,
            RedirectUris = ["https://admin.example.com/cb"],
            AllowedGrantTypes = [OAuthConstants.GrantTypes.AuthorizationCode],
            AllowedTools = [],
            AllowedMailboxes = [],
            IssuedAt = now,
            Enabled = true
        }, out _);
        store.ApproveClient("admin-agent", ["*"], ["*"], out _);

        store.TryRegisterPending(new RegisteredOAuthClient
        {
            ClientId = "pending-only",
            ClientName = "Pending Only",
            TokenEndpointAuthMethod = OAuthConstants.AuthMethods.None,
            RedirectUris = ["https://pending.example.com/cb"],
            AllowedGrantTypes = [OAuthConstants.GrantTypes.AuthorizationCode],
            AllowedTools = ["*"],
            AllowedMailboxes = ["*"],
            IssuedAt = now,
            Enabled = true
        }, out _);

        return (new RegisteredClientToolAccessPolicy(store), new RegisteredClientMailboxAccessPolicy(store));
    }

    [Theory]
    [InlineData("muse", "list_mailboxes", true)]
    [InlineData("MUSE", "LIST_FOLDERS", true)]
    [InlineData("muse", "send_email", false)]
    [InlineData("admin-agent", "send_email", true)]
    [InlineData("admin-agent", "any_future_tool", true)]
    [InlineData("pending-only", "list_mailboxes", false)]
    [InlineData("unknown-agent", "list_mailboxes", false)]
    [InlineData("muse", "", false)]
    [InlineData("", "list_mailboxes", false)]
    [InlineData(null, "list_mailboxes", false)]
    [InlineData("muse", null, false)]
    public void CanInvokeTool_EnforcesApprovedClientAllowlist(string? clientId, string? toolName, bool expected)
    {
        (RegisteredClientToolAccessPolicy toolPolicy, _) = CreatePolicies();

        bool actual = toolPolicy.CanInvokeTool(clientId, toolName);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("muse", "personal", true)]
    [InlineData("MUSE", "  PERSONAL ", true)]
    [InlineData("muse", "work", false)]
    [InlineData("admin-agent", "work", true)]
    [InlineData("admin-agent", "personal", true)]
    [InlineData("pending-only", "personal", false)]
    [InlineData("unknown-agent", "personal", false)]
    [InlineData("muse", "", false)]
    [InlineData("", "personal", false)]
    [InlineData(null, "personal", false)]
    [InlineData("muse", null, false)]
    public void CanAccessMailbox_EnforcesApprovedClientAllowlist(string? clientId, string? mailboxId, bool expected)
    {
        (_, RegisteredClientMailboxAccessPolicy mailboxPolicy) = CreatePolicies();

        bool actual = mailboxPolicy.CanAccessMailbox(clientId, mailboxId);

        Assert.Equal(expected, actual);
    }
}
