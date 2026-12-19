using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class DataProtectionOAuthStoreTests
{
    private const string ApplicationName = "lod-email-management-mcp-oauth-store-tests";
    private const string RefreshTokensFileName = "oauth-refresh-tokens.protected";
    private const string DefaultResource = "https://mcp.example.com/mcp";

    [Fact]
    public void RefreshToken_PersistsEncryptedToDisk_AndRotatesAcrossRestarts()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-oauth-store-tests-{Guid.NewGuid():N}");
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));

        try
        {
            const string rawToken1 = "raw-refresh-token-1";
            const string rawToken2 = "raw-refresh-token-2";

            using (ServiceProvider firstRun = BuildProvider(tempDirectory, timeProvider))
            {
                IOAuthStore firstStore = firstRun.GetRequiredService<IOAuthStore>();
                firstStore.StoreRefreshToken(rawToken1, CreateRefreshTokenRecord("mcp_client_1", timeProvider.GetUtcNow().AddDays(30)));

                string filePath = Path.Combine(tempDirectory, RefreshTokensFileName);
                Assert.True(File.Exists(filePath));

                string rawDiskContents = File.ReadAllText(filePath);
                Assert.DoesNotContain(rawToken1, rawDiskContents, StringComparison.Ordinal);
                Assert.DoesNotContain("mcp_client_1", rawDiskContents, StringComparison.Ordinal);
            }

            using (ServiceProvider secondRun = BuildProvider(tempDirectory, timeProvider))
            {
                IOAuthStore secondStore = secondRun.GetRequiredService<IOAuthStore>();
                Assert.True(secondStore.TryResolveRefreshTokenClientId(rawToken1, out string? resolvedClientId));
                Assert.Equal("mcp_client_1", resolvedClientId);

                RefreshTokenRotationResult rotated = secondStore.TryRotateRefreshToken(
                    rawToken1,
                    "mcp_client_1",
                    DefaultResource,
                    () => rawToken2,
                    timeProvider.GetUtcNow().AddDays(30));

                Assert.Equal(RefreshTokenRotationStatus.Succeeded, rotated.Status);
                Assert.Equal("mcp_client_1", rotated.ClientId);
                Assert.Equal("mcp:tools", rotated.Scope);
                Assert.Equal(DefaultResource, rotated.Resource);
                Assert.Equal(rawToken2, rotated.RefreshToken);
            }

            using ServiceProvider thirdRun = BuildProvider(tempDirectory, timeProvider);
            IOAuthStore thirdStore = thirdRun.GetRequiredService<IOAuthStore>();
            Assert.False(thirdStore.TryResolveRefreshTokenClientId(rawToken1, out _));
            Assert.True(thirdStore.TryResolveRefreshTokenClientId(rawToken2, out string? thirdClientId));
            Assert.Equal("mcp_client_1", thirdClientId);

            RefreshTokenRotationResult thirdRotation = thirdStore.TryRotateRefreshToken(
                rawToken2,
                "mcp_client_1",
                requestedResource: null,
                () => "raw-refresh-token-3",
                timeProvider.GetUtcNow().AddDays(30));
            Assert.Equal(RefreshTokenRotationStatus.Succeeded, thirdRotation.Status);
            Assert.Equal("raw-refresh-token-3", thirdRotation.RefreshToken);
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
    public void RefreshTokens_RecoverGracefullyWhenPersistedFileIsCorrupted()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-oauth-store-corrupt-{Guid.NewGuid():N}");
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));

        try
        {
            Directory.CreateDirectory(tempDirectory);
            File.WriteAllBytes(Path.Combine(tempDirectory, RefreshTokensFileName), [9, 8, 7, 6, 5]);

            using ServiceProvider provider = BuildProvider(tempDirectory, timeProvider);
            IOAuthStore store = provider.GetRequiredService<IOAuthStore>();

            Assert.False(store.TryResolveRefreshTokenClientId("anything", out _));
            store.StoreRefreshToken("fresh-token", CreateRefreshTokenRecord("mcp_recovered", timeProvider.GetUtcNow().AddDays(30)));
            Assert.True(store.TryResolveRefreshTokenClientId("fresh-token", out string? clientId));
            Assert.Equal("mcp_recovered", clientId);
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
    public void TryRotateRefreshToken_ReplaysIdenticalReplacementWithinGraceWindow_AndExpiresAfterWindow()
    {
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        using ServiceProvider provider = BuildProvider(keysPath: null, timeProvider, graceSeconds: 30);
        IOAuthStore store = provider.GetRequiredService<IOAuthStore>();

        store.StoreRefreshToken("token-1", CreateRefreshTokenRecord("mcp_client", timeProvider.GetUtcNow().AddDays(30)));

        int generatorCalls = 0;
        RefreshTokenRotationResult first = store.TryRotateRefreshToken(
            "token-1",
            "mcp_client",
            DefaultResource,
            () => $"token-{++generatorCalls + 1}",
            timeProvider.GetUtcNow().AddDays(30));

        Assert.Equal(RefreshTokenRotationStatus.Succeeded, first.Status);
        Assert.Equal("token-2", first.RefreshToken);
        Assert.Equal(1, generatorCalls);

        timeProvider.Advance(TimeSpan.FromSeconds(15));
        RefreshTokenRotationResult replay = store.TryRotateRefreshToken(
            "token-1",
            "mcp_client",
            DefaultResource,
            () => $"token-{++generatorCalls + 1}",
            timeProvider.GetUtcNow().AddDays(30));

        Assert.Equal(RefreshTokenRotationStatus.GraceReplayed, replay.Status);
        Assert.Equal("token-2", replay.RefreshToken);
        Assert.Equal(1, generatorCalls);

        timeProvider.Advance(TimeSpan.FromSeconds(16));
        RefreshTokenRotationResult expiredReplay = store.TryRotateRefreshToken(
            "token-1",
            "mcp_client",
            DefaultResource,
            () => "token-should-not-generate",
            timeProvider.GetUtcNow().AddDays(30));

        Assert.Equal(RefreshTokenRotationStatus.InvalidGrant, expiredReplay.Status);
    }

    [Fact]
    public void TryRotateRefreshToken_InvalidatesPreviousGraceEntry_WhenReplacementRotates()
    {
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        using ServiceProvider provider = BuildProvider(keysPath: null, timeProvider, graceSeconds: 30);
        IOAuthStore store = provider.GetRequiredService<IOAuthStore>();

        store.StoreRefreshToken("token-1", CreateRefreshTokenRecord("mcp_client", timeProvider.GetUtcNow().AddDays(30)));

        RefreshTokenRotationResult first = store.TryRotateRefreshToken(
            "token-1",
            "mcp_client",
            DefaultResource,
            () => "token-2",
            timeProvider.GetUtcNow().AddDays(30));
        Assert.Equal(RefreshTokenRotationStatus.Succeeded, first.Status);

        RefreshTokenRotationResult second = store.TryRotateRefreshToken(
            "token-2",
            "mcp_client",
            DefaultResource,
            () => "token-3",
            timeProvider.GetUtcNow().AddDays(30));
        Assert.Equal(RefreshTokenRotationStatus.Succeeded, second.Status);

        RefreshTokenRotationResult oldReplay = store.TryRotateRefreshToken(
            "token-1",
            "mcp_client",
            DefaultResource,
            () => "token-unused",
            timeProvider.GetUtcNow().AddDays(30));
        Assert.Equal(RefreshTokenRotationStatus.InvalidGrant, oldReplay.Status);
    }

    [Fact]
    public void TryRotateRefreshToken_WhenGraceWindowIsZero_RejectsImmediateReplay()
    {
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        using ServiceProvider provider = BuildProvider(keysPath: null, timeProvider, graceSeconds: 0);
        IOAuthStore store = provider.GetRequiredService<IOAuthStore>();

        store.StoreRefreshToken("token-1", CreateRefreshTokenRecord("mcp_client", timeProvider.GetUtcNow().AddDays(30)));

        RefreshTokenRotationResult first = store.TryRotateRefreshToken(
            "token-1",
            "mcp_client",
            DefaultResource,
            () => "token-2",
            timeProvider.GetUtcNow().AddDays(30));
        Assert.Equal(RefreshTokenRotationStatus.Succeeded, first.Status);

        RefreshTokenRotationResult immediateReplay = store.TryRotateRefreshToken(
            "token-1",
            "mcp_client",
            DefaultResource,
            () => "token-3",
            timeProvider.GetUtcNow().AddDays(30));
        Assert.Equal(RefreshTokenRotationStatus.InvalidGrant, immediateReplay.Status);
    }

    [Fact]
    public void TryRotateRefreshToken_DoesNotConsumeTokenOnClientMismatchOrInvalidTarget()
    {
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        using ServiceProvider provider = BuildProvider(keysPath: null, timeProvider, graceSeconds: 30);
        IOAuthStore store = provider.GetRequiredService<IOAuthStore>();

        store.StoreRefreshToken("token-1", CreateRefreshTokenRecord("mcp_owner", timeProvider.GetUtcNow().AddDays(30)));

        RefreshTokenRotationResult wrongClient = store.TryRotateRefreshToken(
            "token-1",
            "mcp_other",
            DefaultResource,
            () => "token-unused",
            timeProvider.GetUtcNow().AddDays(30));
        Assert.Equal(RefreshTokenRotationStatus.InvalidGrant, wrongClient.Status);

        RefreshTokenRotationResult wrongResource = store.TryRotateRefreshToken(
            "token-1",
            "mcp_owner",
            "https://other.example.com/mcp",
            () => "token-unused",
            timeProvider.GetUtcNow().AddDays(30));
        Assert.Equal(RefreshTokenRotationStatus.InvalidTarget, wrongResource.Status);

        RefreshTokenRotationResult valid = store.TryRotateRefreshToken(
            "token-1",
            "mcp_owner",
            DefaultResource,
            () => "token-2",
            timeProvider.GetUtcNow().AddDays(30));
        Assert.Equal(RefreshTokenRotationStatus.Succeeded, valid.Status);
        Assert.Equal("token-2", valid.RefreshToken);
    }

    [Fact]
    public void TryResolveRefreshTokenClientId_ResolvesActiveAndGraceNonDestructively_AndExcludesExpired()
    {
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        using ServiceProvider provider = BuildProvider(keysPath: null, timeProvider, graceSeconds: 30);
        IOAuthStore store = provider.GetRequiredService<IOAuthStore>();

        store.StoreRefreshToken("token-active", CreateRefreshTokenRecord("mcp_alpha", timeProvider.GetUtcNow().AddMinutes(10)));
        Assert.False(store.TryResolveRefreshTokenClientId("unknown", out _));
        Assert.False(store.TryResolveRefreshTokenClientId(string.Empty, out _));

        Assert.True(store.TryResolveRefreshTokenClientId("token-active", out string? activeClientId));
        Assert.Equal("mcp_alpha", activeClientId);

        RefreshTokenRotationResult rotated = store.TryRotateRefreshToken(
            "token-active",
            "mcp_alpha",
            DefaultResource,
            () => "token-next",
            timeProvider.GetUtcNow().AddMinutes(10));
        Assert.Equal(RefreshTokenRotationStatus.Succeeded, rotated.Status);

        Assert.True(store.TryResolveRefreshTokenClientId("token-active", out string? graceClientId));
        Assert.Equal("mcp_alpha", graceClientId);

        timeProvider.Advance(TimeSpan.FromMinutes(11));
        Assert.False(store.TryResolveRefreshTokenClientId("token-active", out _));
        Assert.False(store.TryResolveRefreshTokenClientId("token-next", out _));
    }

    [Fact]
    public void RevokeRefreshTokenAndRevokeClientTokens_InvalidateActiveAndGraceAndPersistAcrossRestarts()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"lod-email-oauth-store-revoke-{Guid.NewGuid():N}");
        MutableTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));

        try
        {
            using (ServiceProvider firstRun = BuildProvider(tempDirectory, timeProvider, graceSeconds: 30))
            {
                IOAuthStore firstStore = firstRun.GetRequiredService<IOAuthStore>();

                firstStore.StoreRefreshToken("c1-t1", CreateRefreshTokenRecord("mcp_c1", timeProvider.GetUtcNow().AddDays(30)));
                RefreshTokenRotationResult rotated = firstStore.TryRotateRefreshToken(
                    "c1-t1",
                    "mcp_c1",
                    DefaultResource,
                    () => "c1-t2",
                    timeProvider.GetUtcNow().AddDays(30));
                Assert.Equal(RefreshTokenRotationStatus.Succeeded, rotated.Status);

                Assert.True(firstStore.RevokeRefreshToken("c1-t1"));
                Assert.False(firstStore.TryResolveRefreshTokenClientId("c1-t1", out _));
                Assert.False(firstStore.TryResolveRefreshTokenClientId("c1-t2", out _));

                firstStore.StoreRefreshToken("c2-t1", CreateRefreshTokenRecord("mcp_c2", timeProvider.GetUtcNow().AddDays(30)));
                firstStore.StoreRefreshToken("c3-t1", CreateRefreshTokenRecord("mcp_c3", timeProvider.GetUtcNow().AddDays(30)));
                firstStore.RevokeClientTokens("mcp_c2");

                Assert.False(firstStore.TryResolveRefreshTokenClientId("c2-t1", out _));
                Assert.True(firstStore.TryResolveRefreshTokenClientId("c3-t1", out _));
            }

            using ServiceProvider secondRun = BuildProvider(tempDirectory, timeProvider, graceSeconds: 30);
            IOAuthStore secondStore = secondRun.GetRequiredService<IOAuthStore>();

            Assert.False(secondStore.TryResolveRefreshTokenClientId("c1-t2", out _));
            Assert.False(secondStore.TryResolveRefreshTokenClientId("c2-t1", out _));
            Assert.True(secondStore.TryResolveRefreshTokenClientId("c3-t1", out string? remainingClient));
            Assert.Equal("mcp_c3", remainingClient);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(30, true)]
    public void OAuthServerOptionsValidator_ValidatesRefreshTokenRotationGraceSeconds(int graceSeconds, bool expectedValid)
    {
        OAuthServerOptionsValidator validator = new();
        OAuthServerOptions options = new()
        {
            Issuer = "https://mcp.example.com",
            ResourceUri = DefaultResource,
            RefreshTokenRotationGraceSeconds = graceSeconds
        };

        ValidateOptionsResult result = validator.Validate(name: null, options);
        Assert.Equal(expectedValid, result.Succeeded);
    }

    private static RefreshTokenRecord CreateRefreshTokenRecord(string clientId, DateTimeOffset expiresAt) =>
        new()
        {
            TokenHash = string.Empty,
            ClientId = clientId,
            Scope = "mcp:tools",
            Resource = DefaultResource,
            ExpiresAt = expiresAt
        };

    private static ServiceProvider BuildProvider(
        string? keysPath,
        TimeProvider timeProvider,
        int graceSeconds = 30)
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
            options.ResourceUri = DefaultResource;
            options.RefreshTokenRotationGraceSeconds = graceSeconds;
        });
        services.AddSingleton<IOAuthStore, DataProtectionOAuthStore>();

        return services.BuildServiceProvider();
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}
