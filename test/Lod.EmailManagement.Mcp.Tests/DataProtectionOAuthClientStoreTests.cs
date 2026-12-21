using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class DataProtectionOAuthClientStoreTests
{
    private const string ApplicationName = "lod-email-management-mcp-client-store-tests";
    private const string ClientsFileName = "oauth-clients.protected";

    [Fact]
    public void PendingClient_IsVisibleForAuthorizationOnly_AndExpiresAfterTtl()
    {
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        using ServiceProvider provider = BuildProvider(keysPath: null, timeProvider, maxPending: 10, pendingMinutes: 15);
        IOAuthClientStore store = provider.GetRequiredService<IOAuthClientStore>();

        RegisteredOAuthClient pending = CreateClient("mcp_pending_1", timeProvider.GetUtcNow());
        Assert.True(store.TryRegisterPending(pending, out string? failure));
        Assert.Null(failure);

        Assert.True(store.TryGetClientForAuthorization("mcp_pending_1", out RegisteredOAuthClient? authClient, out bool isApproved));
        Assert.NotNull(authClient);
        Assert.False(isApproved);

        Assert.False(store.TryGetApprovedClient("mcp_pending_1", out _));

        timeProvider.Advance(TimeSpan.FromMinutes(16));

        Assert.False(store.TryGetClientForAuthorization("mcp_pending_1", out _, out _));
    }

    [Fact]
    public void TryRegisterPending_RejectsWhenCapacityReached()
    {
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        using ServiceProvider provider = BuildProvider(keysPath: null, timeProvider, maxPending: 2, pendingMinutes: 15);
        IOAuthClientStore store = provider.GetRequiredService<IOAuthClientStore>();

        Assert.True(store.TryRegisterPending(CreateClient("mcp_1", timeProvider.GetUtcNow()), out _));
        Assert.True(store.TryRegisterPending(CreateClient("mcp_2", timeProvider.GetUtcNow()), out _));
        Assert.False(store.TryRegisterPending(CreateClient("mcp_3", timeProvider.GetUtcNow()), out string? reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void ApproveClient_PersistsEncryptedToDisk_AndReloadsToolsAndMailboxesAcrossRestarts()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-client-store-tests-{Guid.NewGuid():N}");
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));

        try
        {
            using (ServiceProvider firstRun = BuildProvider(tempDirectory, timeProvider))
            {
                IOAuthClientStore firstStore = firstRun.GetRequiredService<IOAuthClientStore>();

                // Pending client alone must not create persisted file
                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_unapproved", timeProvider.GetUtcNow()), out _));
                string filePath = Path.Combine(tempDirectory, ClientsFileName);
                Assert.False(File.Exists(filePath));

                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_approved", timeProvider.GetUtcNow()), out _));
                Assert.True(firstStore.ApproveClient(
                    "mcp_approved",
                    ["list_mailboxes", "list_folders"],
                    ["personal"],
                    out RegisteredOAuthClient? approved));
                Assert.NotNull(approved);
                Assert.NotNull(approved.ApprovedAt);
                Assert.Equal(["list_mailboxes", "list_folders"], approved.AllowedTools);
                Assert.Equal(["personal"], approved.AllowedMailboxes);
                Assert.True(File.Exists(filePath));

                string rawText = File.ReadAllText(filePath);
                Assert.DoesNotContain("mcp_approved", rawText, StringComparison.Ordinal);
                Assert.DoesNotContain("mcp_unapproved", rawText, StringComparison.Ordinal);
            }

            using ServiceProvider secondRun = BuildProvider(tempDirectory, timeProvider);
            IOAuthClientStore secondStore = secondRun.GetRequiredService<IOAuthClientStore>();

            Assert.False(secondStore.TryGetClientForAuthorization("mcp_unapproved", out _, out _));
            Assert.True(secondStore.TryGetApprovedClient("mcp_approved", out RegisteredOAuthClient? reloaded));
            Assert.NotNull(reloaded);
            Assert.Equal(["list_mailboxes", "list_folders"], reloaded.AllowedTools);
            Assert.Equal(["personal"], reloaded.AllowedMailboxes);

            // Re-authorizing updates tools and mailboxes and persists
            Assert.True(secondStore.ApproveClient(
                "mcp_approved",
                ["send_email"],
                ["personal", "work"],
                out RegisteredOAuthClient? updated));
            Assert.NotNull(updated);
            Assert.Equal(["send_email"], updated.AllowedTools);
            Assert.Equal(["personal", "work"], updated.AllowedMailboxes);

            using ServiceProvider thirdRun = BuildProvider(tempDirectory, timeProvider);
            IOAuthClientStore thirdStore = thirdRun.GetRequiredService<IOAuthClientStore>();
            Assert.True(thirdStore.TryGetApprovedClient("mcp_approved", out RegisteredOAuthClient? reloadedUpdated));
            Assert.Equal(["send_email"], reloadedUpdated!.AllowedTools);
            Assert.Equal(["personal", "work"], reloadedUpdated.AllowedMailboxes);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public void ApprovedClients_RecoverGracefullyWhenPersistedFileIsCorrupted()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-client-store-corrupt-{Guid.NewGuid():N}");
        MutableTimeProvider timeProvider = new(DateTimeOffset.UtcNow);

        try
        {
            Directory.CreateDirectory(tempDirectory);
            File.WriteAllBytes(Path.Combine(tempDirectory, ClientsFileName), [9, 8, 7, 6, 5]);

            using ServiceProvider provider = BuildProvider(tempDirectory, timeProvider);
            IOAuthClientStore store = provider.GetRequiredService<IOAuthClientStore>();

            Assert.False(store.TryGetApprovedClient("anything", out _));
            Assert.True(store.TryRegisterPending(CreateClient("mcp_new", timeProvider.GetUtcNow()), out _));
            Assert.True(store.ApproveClient("mcp_new", ["list_mailboxes"], ["work"], out _));
            Assert.True(store.TryGetApprovedClient("mcp_new", out _));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public void GetApprovedClients_ExcludesPendingClients_ReturnsSortedApprovedClientsAcrossRestarts()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-client-store-list-{Guid.NewGuid():N}");
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));

        try
        {
            using (ServiceProvider firstRun = BuildProvider(tempDirectory, timeProvider))
            {
                IOAuthClientStore firstStore = firstRun.GetRequiredService<IOAuthClientStore>();

                Assert.Empty(firstStore.GetApprovedClients());

                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_pending", timeProvider.GetUtcNow()), out _));
                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_zeta", timeProvider.GetUtcNow()), out _));
                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_alpha", timeProvider.GetUtcNow()), out _));

                Assert.Empty(firstStore.GetApprovedClients());

                Assert.True(firstStore.ApproveClient("mcp_zeta", ["list_mailboxes"], ["work"], out _));
                Assert.True(firstStore.ApproveClient("mcp_alpha", ["list_folders"], ["personal"], out _));

                IReadOnlyList<RegisteredOAuthClient> approved = firstStore.GetApprovedClients();
                Assert.Equal(2, approved.Count);
                Assert.Equal(["mcp_alpha", "mcp_zeta"], approved.Select(static client => client.ClientId).ToArray());
            }

            using ServiceProvider secondRun = BuildProvider(tempDirectory, timeProvider);
            IOAuthClientStore secondStore = secondRun.GetRequiredService<IOAuthClientStore>();

            IReadOnlyList<RegisteredOAuthClient> reloaded = secondStore.GetApprovedClients();
            Assert.Equal(2, reloaded.Count);
            Assert.Equal(["mcp_alpha", "mcp_zeta"], reloaded.Select(static client => client.ClientId).ToArray());
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public void GetPendingClients_ReturnsActivePendingClientsAndExcludesExpiredOrApproved()
    {
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        using ServiceProvider provider = BuildProvider(keysPath: null, timeProvider, maxPending: 10, pendingMinutes: 15);
        IOAuthClientStore store = provider.GetRequiredService<IOAuthClientStore>();

        Assert.True(store.TryRegisterPending(CreateClient("mcp_first", timeProvider.GetUtcNow()), out _));
        timeProvider.Advance(TimeSpan.FromMinutes(5));
        Assert.True(store.TryRegisterPending(CreateClient("mcp_second", timeProvider.GetUtcNow()), out _));
        Assert.True(store.ApproveClient("mcp_first", ["list_mailboxes"], ["work"], out _));

        IReadOnlyList<PendingOAuthClient> pending = store.GetPendingClients();
        Assert.Single(pending);
        Assert.Equal("mcp_second", pending[0].Client.ClientId);

        timeProvider.Advance(TimeSpan.FromMinutes(16));
        Assert.Empty(store.GetPendingClients());
    }

    [Fact]
    public void UpdateApprovedClientPermissions_UpdatesToolsAndMailboxesAndPersistsAcrossRestarts_AndRejectsPending()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-client-store-update-{Guid.NewGuid():N}");
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));

        try
        {
            DateTimeOffset originalApprovedAt;
            using (ServiceProvider firstRun = BuildProvider(tempDirectory, timeProvider))
            {
                IOAuthClientStore firstStore = firstRun.GetRequiredService<IOAuthClientStore>();
                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_pending", timeProvider.GetUtcNow()), out _));
                Assert.False(firstStore.UpdateApprovedClientPermissions("mcp_pending", ["list_mailboxes"], ["personal"], out _));

                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_approved", timeProvider.GetUtcNow()), out _));
                Assert.True(firstStore.ApproveClient("mcp_approved", ["list_mailboxes"], ["personal"], out RegisteredOAuthClient? approved));
                originalApprovedAt = approved!.ApprovedAt!.Value;

                timeProvider.Advance(TimeSpan.FromMinutes(10));
                Assert.True(firstStore.UpdateApprovedClientPermissions(
                    "mcp_approved",
                    ["list_folders", "get_item"],
                    ["work"],
                    out RegisteredOAuthClient? updated));
                Assert.NotNull(updated);
                Assert.Equal(["list_folders", "get_item"], updated.AllowedTools);
                Assert.Equal(["work"], updated.AllowedMailboxes);
                Assert.Equal(originalApprovedAt, updated.ApprovedAt);
            }

            using ServiceProvider secondRun = BuildProvider(tempDirectory, timeProvider);
            IOAuthClientStore secondStore = secondRun.GetRequiredService<IOAuthClientStore>();
            Assert.True(secondStore.TryGetApprovedClient("mcp_approved", out RegisteredOAuthClient? reloaded));
            Assert.NotNull(reloaded);
            Assert.Equal(["list_folders", "get_item"], reloaded.AllowedTools);
            Assert.Equal(["work"], reloaded.AllowedMailboxes);
            Assert.Equal(originalApprovedAt, reloaded.ApprovedAt);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public void DeleteClient_RemovesApprovedAndPendingClientsAndPersistsAcrossRestarts()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-client-store-delete-{Guid.NewGuid():N}");
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));

        try
        {
            using (ServiceProvider firstRun = BuildProvider(tempDirectory, timeProvider))
            {
                IOAuthClientStore firstStore = firstRun.GetRequiredService<IOAuthClientStore>();
                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_pending", timeProvider.GetUtcNow()), out _));
                Assert.True(firstStore.TryRegisterPending(CreateClient("mcp_approved", timeProvider.GetUtcNow()), out _));
                Assert.True(firstStore.ApproveClient("mcp_approved", ["list_mailboxes"], ["personal"], out _));

                Assert.True(firstStore.DeleteClient("mcp_pending"));
                Assert.Empty(firstStore.GetPendingClients());

                Assert.True(firstStore.DeleteClient("mcp_approved"));
                Assert.False(firstStore.TryGetApprovedClient("mcp_approved", out _));
                Assert.Empty(firstStore.GetApprovedClients());

                Assert.False(firstStore.DeleteClient("mcp_missing"));
            }

            using ServiceProvider secondRun = BuildProvider(tempDirectory, timeProvider);
            IOAuthClientStore secondStore = secondRun.GetRequiredService<IOAuthClientStore>();
            Assert.Empty(secondStore.GetApprovedClients());
            Assert.False(secondStore.TryGetApprovedClient("mcp_approved", out _));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    private static RegisteredOAuthClient CreateClient(string clientId, DateTimeOffset issuedAt) =>
        new()
        {
            ClientId = clientId,
            ClientName = $"Client {clientId}",
            TokenEndpointAuthMethod = OAuthConstants.AuthMethods.None,
            RedirectUris = ["https://client.example.com/callback"],
            AllowedGrantTypes = [OAuthConstants.GrantTypes.AuthorizationCode, OAuthConstants.GrantTypes.RefreshToken],
            AllowedTools = [],
            AllowedMailboxes = [],
            IssuedAt = issuedAt,
            Enabled = true
        };

    private static ServiceProvider BuildProvider(
        string? keysPath,
        TimeProvider timeProvider,
        int maxPending = 100,
        int pendingMinutes = 15)
    {
        Dictionary<string, string?> values = [];
        if (keysPath is not null)
        {
            values["DataProtection:KeysPath"] = keysPath;
        }

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddSingleton(timeProvider);
        services.AddConfiguredDataProtection(configuration, ApplicationName);
        services.Configure<OAuthServerOptions>(options =>
        {
            options.Issuer = "https://mcp.example.com";
            options.ResourceUri = "https://mcp.example.com/mcp";
            options.MaxPendingClients = maxPending;
            options.PendingClientLifetimeMinutes = pendingMinutes;
        });
        services.AddSingleton<IOAuthClientStore, DataProtectionOAuthClientStore>();

        return services.BuildServiceProvider();
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}
