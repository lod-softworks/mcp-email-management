using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Lod.EmailManagement.Mcp.Audit;
using Lod.EmailManagement.Mcp.OAuth;
using Lod.EmailManagement.Mcp.Services;
using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using MimeKit;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Moq;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed partial class AuditAndHttpLoggingIntegrationTests
{
    private const string TestIssuer = "http://localhost";
    private const string TestResourceUri = "http://localhost/mcp";
    private const string TestOwnerEmail = "owner@outlook.com";
    private const string HttpLoggingCategory = "Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware";

    [Fact]
    public async Task EndToEnd_AuditLoggingCreatesNestedDirectory_RecordsToolAndUiEvents_AndServesAuditPage()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lod-email-audit-e2e-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempRoot, "sub", "audit.db");
        ConcurrentQueue<string> httpLogs = new();
        using CategoryCaptureLoggerProvider httpLoggerProvider = new(HttpLoggingCategory, httpLogs);

        Mock<ISmtpClient> smtpClientMock = new();
        smtpClientMock.Setup(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), null))
            .ReturnsAsync("OK");

        Mock<ISmtpClientFactory> smtpFactoryMock = new();
        smtpFactoryMock.Setup(f => f.CreateConnectedClient("personal", It.IsAny<CancellationToken>()))
            .ReturnsAsync(smtpClientMock.Object);

        try
        {
            await using AuditedWebApplicationFactory factory = new(dbPath, httpLoggerProvider, smtpFactoryMock.Object);

            // Anonymous request to /audit redirects to /auth/login (triggers lazy host startup)
            HttpClient anonClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            Assert.True(Directory.Exists(Path.GetDirectoryName(dbPath)!));
            Assert.True(File.Exists(dbPath));
            HttpResponseMessage anonAudit = await anonClient.GetAsync("/audit");
            Assert.Equal(HttpStatusCode.Redirect, anonAudit.StatusCode);
            Assert.StartsWith("/auth/login", anonAudit.Headers.Location!.PathAndQuery, StringComparison.OrdinalIgnoreCase);

            // Health and static files should not produce HTTP log lines
            HttpResponseMessage healthResponse = await anonClient.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
            HttpResponseMessage cssResponse = await anonClient.GetAsync("/css/site.css");
            Assert.Equal(HttpStatusCode.OK, cssResponse.StatusCode);

            // Non-whitelisted user gets redirected to access-denied
            HttpClient intruderClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            await SignInTestUser(intruderClient, "intruder@outlook.com");
            HttpResponseMessage intruderAudit = await intruderClient.GetAsync("/audit");
            Assert.Equal(HttpStatusCode.Redirect, intruderAudit.StatusCode);
            Assert.StartsWith("/auth/access-denied", intruderAudit.Headers.Location!.PathAndQuery, StringComparison.OrdinalIgnoreCase);

            // Authorized user registers and approves a client
            HttpClient ownerClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            await SignInTestUser(ownerClient, TestOwnerEmail);

            const string redirectUri = "http://127.0.0.1:41990/callback";
            HttpResponseMessage regResponse = await ownerClient.PostAsJsonAsync(
                OAuthConstants.Endpoints.Register,
                new
                {
                    client_name = "Audit Test Client",
                    redirect_uris = new[] { redirectUri },
                    token_endpoint_auth_method = OAuthConstants.AuthMethods.None
                });
            regResponse.EnsureSuccessStatusCode();
            ClientRegistrationResponse registered = (await regResponse.Content.ReadFromJsonAsync<ClientRegistrationResponse>())!;

            string verifier = "audit-e2e-pkce-verifier-12345678901234567890";
            string challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            string authorizeUrl = QueryHelpers.AddQueryString(
                OAuthConstants.Endpoints.Authorize,
                new Dictionary<string, string?>
                {
                    ["response_type"] = OAuthConstants.ResponseTypeCode,
                    ["client_id"] = registered.ClientId,
                    ["redirect_uri"] = redirectUri,
                    ["scope"] = "mcp:tools",
                    ["state"] = "audit-state",
                    ["code_challenge"] = challenge,
                    ["code_challenge_method"] = OAuthConstants.PkceMethodS256,
                    ["resource"] = TestResourceUri
                });

            HttpResponseMessage consentGet = await ownerClient.GetAsync(authorizeUrl);
            consentGet.EnsureSuccessStatusCode();
            (string fieldName, string tokenValue) = ExtractAntiforgeryInput(await consentGet.Content.ReadAsStringAsync());

            HttpResponseMessage approveResponse = await ownerClient.PostAsync(
                OAuthConstants.Endpoints.Authorize,
                new FormUrlEncodedContent(
                [
                    new KeyValuePair<string, string>(fieldName, tokenValue),
                    new KeyValuePair<string, string>("ClientId", registered.ClientId),
                    new KeyValuePair<string, string>("RedirectUri", redirectUri),
                    new KeyValuePair<string, string>("ResponseType", OAuthConstants.ResponseTypeCode),
                    new KeyValuePair<string, string>("Scope", "mcp:tools"),
                    new KeyValuePair<string, string>("State", "audit-state"),
                    new KeyValuePair<string, string>("CodeChallenge", challenge),
                    new KeyValuePair<string, string>("CodeChallengeMethod", OAuthConstants.PkceMethodS256),
                    new KeyValuePair<string, string>("Resource", TestResourceUri),
                    new KeyValuePair<string, string>("Decision", "approve"),
                    new KeyValuePair<string, string>("SelectedTools", "list_mailboxes"),
                    new KeyValuePair<string, string>("SelectedTools", "send_email"),
                    new KeyValuePair<string, string>("SelectedMailboxes", "personal")
                ]));
            Assert.Equal(HttpStatusCode.Redirect, approveResponse.StatusCode);
            string code = QueryHelpers.ParseQuery(approveResponse.Headers.Location!.Query)["code"].ToString();

            HttpResponseMessage tokenResponse = await ownerClient.PostAsync(
                OAuthConstants.Endpoints.Token,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = OAuthConstants.GrantTypes.AuthorizationCode,
                    ["client_id"] = registered.ClientId,
                    ["code"] = code,
                    ["redirect_uri"] = redirectUri,
                    ["code_verifier"] = verifier,
                    ["resource"] = TestResourceUri
                }));
            tokenResponse.EnsureSuccessStatusCode();
            OAuthTokenResponse tokens = (await tokenResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>())!;

            // Invoke allowed and denied MCP tools
            await using (McpClient mcpClient = await CreateAuthenticatedMcpClient(factory, tokens.AccessToken))
            {
                await mcpClient.CallToolAsync("list_mailboxes", new Dictionary<string, object?>());

                await mcpClient.CallToolAsync(
                    "send_email",
                    new Dictionary<string, object?>
                    {
                        ["mailboxId"] = "personal",
                        ["to"] = new[] { "dest@example.com" },
                        ["subject"] = "Redaction Check",
                        ["bodyText"] = "super-sensitive-email-body",
                        ["bodyHtml"] = "<p>super-sensitive-html-body</p>"
                    });

                await Assert.ThrowsAnyAsync<McpException>(async () =>
                    await mcpClient.CallToolAsync(
                        "send_email",
                        new Dictionary<string, object?>
                        {
                            ["mailboxId"] = "work",
                            ["to"] = new[] { "dest@example.com" },
                            ["subject"] = "Denied Mailbox",
                            ["bodyText"] = "should-not-log"
                        }));

                await Assert.ThrowsAnyAsync<McpException>(async () =>
                    await mcpClient.CallToolAsync(
                        "trash_item",
                        new Dictionary<string, object?>
                        {
                            ["mailboxId"] = "personal",
                            ["folderId"] = "INBOX",
                            ["itemId"] = "1"
                        }));
            }

            // Update permissions and delete client via /clients
            HttpResponseMessage editGet = await ownerClient.GetAsync($"/clients?editClient={Uri.EscapeDataString(registered.ClientId)}");
            editGet.EnsureSuccessStatusCode();
            (string editField, string editToken) = ExtractAntiforgeryInput(await editGet.Content.ReadAsStringAsync());

            HttpResponseMessage updatePost = await ownerClient.PostAsync(
                "/clients?handler=UpdatePermissions",
                new FormUrlEncodedContent(
                [
                    new KeyValuePair<string, string>(editField, editToken),
                    new KeyValuePair<string, string>("clientId", registered.ClientId),
                    new KeyValuePair<string, string>("selectedTools", "list_mailboxes"),
                    new KeyValuePair<string, string>("selectedMailboxes", "personal")
                ]));
            Assert.Equal(HttpStatusCode.Redirect, updatePost.StatusCode);

            // Inspect /audit pages
            HttpResponseMessage toolsAuditPage = await ownerClient.GetAsync("/audit?tab=tools");
            Assert.Equal(HttpStatusCode.OK, toolsAuditPage.StatusCode);
            Assert.True(toolsAuditPage.Headers.CacheControl?.NoCache);
            Assert.True(toolsAuditPage.Headers.CacheControl?.NoStore);
            string toolsHtml = await toolsAuditPage.Content.ReadAsStringAsync();
            Assert.Contains("Audit Test Client", toolsHtml);
            Assert.Contains("send_email", toolsHtml);
            Assert.Contains("DeniedMailbox", toolsHtml);
            Assert.Contains("DeniedTool", toolsHtml);
            Assert.Contains("[REDACTED]", toolsHtml);
            Assert.DoesNotContain("super-sensitive-email-body", toolsHtml);
            Assert.DoesNotContain("super-sensitive-html-body", toolsHtml);

            HttpResponseMessage uiAuditPage = await ownerClient.GetAsync("/audit?tab=ui");
            Assert.Equal(HttpStatusCode.OK, uiAuditPage.StatusCode);
            string uiHtml = await uiAuditPage.Content.ReadAsStringAsync();
            Assert.Contains(AuditConstants.UiActions.ConsentApproved, uiHtml);
            Assert.Contains(AuditConstants.UiActions.ClientPermissionsUpdated, uiHtml);
            Assert.Contains(AuditConstants.UiActions.PageView, uiHtml);

            // Verify HTTP logs were captured without credentials, query secrets, or excluded paths
            string[] capturedHttpLogs = [.. httpLogs];
            Assert.NotEmpty(capturedHttpLogs);
            Assert.DoesNotContain(capturedHttpLogs, static line => line.Contains("/health", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(capturedHttpLogs, static line => line.Contains("/css/site.css", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(capturedHttpLogs, line => line.Contains(tokens.AccessToken, StringComparison.Ordinal));
            Assert.DoesNotContain(capturedHttpLogs, static line => line.Contains("Authorization: Bearer", StringComparison.OrdinalIgnoreCase));
            Assert.All(
                capturedHttpLogs.Where(static line => line.Contains("Authorization:", StringComparison.OrdinalIgnoreCase)),
                static line => Assert.Contains("Authorization: [Redacted]", line, StringComparison.OrdinalIgnoreCase));
            Assert.All(
                capturedHttpLogs.Where(static line => line.Contains("Cookie:", StringComparison.OrdinalIgnoreCase)),
                static line => Assert.Contains("Cookie: [Redacted]", line, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AuditPage_ShowsDisabledNoticeWhenAuditLoggingDisabled()
    {
        await using DisabledAuditWebApplicationFactory factory = new();
        HttpClient ownerClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        await SignInTestUser(ownerClient, TestOwnerEmail);

        HttpResponseMessage response = await ownerClient.GetAsync("/audit");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Database audit logging is disabled", html);
    }

    private static async Task SignInTestUser(HttpClient client, string email)
    {
        HttpResponseMessage response = await client.PostAsync(
            "/test/sign-in",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["email"] = email,
                ["given_name"] = "Test"
            }));
        response.EnsureSuccessStatusCode();
    }

    private static async Task<McpClient> CreateAuthenticatedMcpClient(
        WebApplicationFactory<Program> factory,
        string accessToken)
    {
        HttpClient httpClient = factory.CreateClient();
        httpClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(OAuthConstants.BearerTokenType, accessToken);

        HttpClientTransport transport = new(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(httpClient.BaseAddress!, "/mcp")
            },
            httpClient,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);

        return await McpClient.CreateAsync(transport);
    }

    private static (string FieldName, string TokenValue) ExtractAntiforgeryInput(string html)
    {
        System.Text.RegularExpressions.Match match = AntiforgeryRegex().Match(html);
        Assert.True(match.Success, "Could not find antiforgery hidden input in HTML.");
        return (match.Groups[1].Value, match.Groups[2].Value);
    }

    [GeneratedRegex("<input[^>]*name=\"(__RequestVerificationToken[^\"]*)\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryRegex();

    private sealed class CategoryCaptureLoggerProvider(
        string categoryName,
        ConcurrentQueue<string> logs) : ILoggerProvider
    {
        public ILogger CreateLogger(string category) =>
            string.Equals(category, categoryName, StringComparison.Ordinal)
                ? new CaptureLogger(logs)
                : NullLogger.Instance;

        public void Dispose()
        {
        }

        private sealed class CaptureLogger(ConcurrentQueue<string> logs) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    logs.Enqueue(formatter(state, exception));
                }
            }
        }
    }

    private sealed class TestSignInStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    if (context.Request.Path.Equals("/test/sign-in", StringComparison.OrdinalIgnoreCase)
                        && HttpMethods.IsPost(context.Request.Method))
                    {
                        IFormCollection form = await context.Request.ReadFormAsync();
                        string email = form["email"].FirstOrDefault() ?? string.Empty;
                        ClaimsIdentity identity = new([new Claim(ClaimTypes.Email, email)], CookieAuthenticationDefaults.AuthenticationScheme);
                        await context.SignInAsync(
                            CookieAuthenticationDefaults.AuthenticationScheme,
                            new ClaimsPrincipal(identity));
                        context.Response.StatusCode = StatusCodes.Status200OK;
                        return;
                    }

                    await nextMiddleware();
                });

                next(app);
            };
    }

    private static Dictionary<string, string?> CreateSettings(bool auditEnabled, string? dbPath) =>
        new()
        {
            ["AzureKeyVault:VaultUri"] = string.Empty,
            ["KeyVault:VaultUri"] = string.Empty,
            ["MicrosoftAuth:ClientId"] = "test-ms-client",
            ["MicrosoftAuth:ClientSecret"] = "test-ms-secret",
            ["MicrosoftAuth:Tenant"] = "consumers",
            ["MicrosoftAuth:AllowedUsers:0"] = TestOwnerEmail,
            ["OAuth:Issuer"] = TestIssuer,
            ["OAuth:ResourceUri"] = TestResourceUri,
            ["OAuth:Scope"] = "mcp:tools",
            ["OAuth:RegistrationRateLimitPermits"] = "100",
            ["OAuth:AuthorizeRateLimitPermits"] = "100",
            ["HttpLogging:Enabled"] = "true",
            ["HttpLogging:ExcludeHealthCheck"] = "true",
            ["HttpLogging:ExcludeStaticFiles"] = "true",
            ["AuditLogging:Enabled"] = auditEnabled ? "true" : "false",
            ["AuditLogging:ConnectionString"] = dbPath is null ? string.Empty : $"Data Source={dbPath}",
            ["AuditLogging:LogToolCalls"] = "true",
            ["AuditLogging:LogUiAccess"] = "true",
            ["AuditLogging:IncludeToolArguments"] = "true",
            ["AuditLogging:AutoMigrate"] = "true",
            ["Mailboxes:0:Id"] = "personal",
            ["Mailboxes:0:DisplayName"] = "Personal Email",
            ["Mailboxes:0:EmailAddress"] = "personal@example.com",
            ["Mailboxes:0:SmtpHost"] = "smtp.example.com",
            ["Mailboxes:0:IsActive"] = "true",
            ["Mailboxes:1:Id"] = "work",
            ["Mailboxes:1:DisplayName"] = "Work Email",
            ["Mailboxes:1:EmailAddress"] = "work@example.com",
            ["Mailboxes:1:SmtpHost"] = "smtp.example.com",
            ["Mailboxes:1:IsActive"] = "true"
        };

    private sealed class AuditedWebApplicationFactory(
        string dbPath,
        ILoggerProvider httpLoggerProvider,
        ISmtpClientFactory smtpClientFactory) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configBuilder) =>
                configBuilder.AddInMemoryCollection(CreateSettings(auditEnabled: true, dbPath)));
            builder.ConfigureLogging(logging => logging.AddProvider(httpLoggerProvider));
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter, TestSignInStartupFilter>();
                services.AddSingleton(smtpClientFactory);
            });
        }
    }

    private sealed class DisabledAuditWebApplicationFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration(static (_, configBuilder) =>
                configBuilder.AddInMemoryCollection(CreateSettings(auditEnabled: false, dbPath: null)));
            builder.ConfigureServices(static services =>
                services.AddSingleton<IStartupFilter, TestSignInStartupFilter>());
        }
    }
}
