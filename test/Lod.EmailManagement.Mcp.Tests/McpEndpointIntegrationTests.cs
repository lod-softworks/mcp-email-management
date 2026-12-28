using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.Models;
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

public sealed partial class McpEndpointIntegrationTests : IClassFixture<McpEndpointIntegrationTests.TestWebApplicationFactory>
{
    private const string TestIssuer = "http://localhost";
    private const string TestResourceUri = "http://localhost/mcp";
    private const string TestOwnerEmail = "owner@outlook.com";
    private const string TestPartnerEmail = "partner@live.com";
    private const string TestMicrosoftClientId = "test-microsoft-client-id";
    private const string TestMicrosoftClientSecret = "test-microsoft-client-secret";

    private readonly TestWebApplicationFactory _factory;

    public McpEndpointIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LandingPageAndBrandAssets_Return200WithIconAndLegalLinks()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage homeResponse = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, homeResponse.StatusCode);
        string homeHtml = await homeResponse.Content.ReadAsStringAsync();

        Assert.Contains("/images/lod-softworks-32x106.png", homeHtml);
        Assert.Contains("/favicon.ico?v=", homeHtml);
        Assert.Contains("/images/favicon-32x32.png?v=", homeHtml);
        Assert.Contains("/images/favicon-16x16.png?v=", homeHtml);
        Assert.Contains("/images/lod-softworks-512x512.png?v=", homeHtml);
        Assert.Contains("https://lodsoftworks.com/privacy", homeHtml);
        Assert.Contains("https://lodsoftworks.com/terms", homeHtml);
        Assert.Contains("app-footer-version", homeHtml);
        Assert.Contains(ApplicationVersion.Current, homeHtml);
        Assert.Contains("/auth/login", homeHtml);
        Assert.Contains("Registered client", homeHtml);
        Assert.DoesNotContain(OAuthConstants.Endpoints.Register, homeHtml);
        Assert.DoesNotContain(OAuthConstants.Endpoints.Token, homeHtml);
        Assert.DoesNotContain("list_mailboxes", homeHtml);
        Assert.DoesNotContain("Configured Mailboxes", homeHtml);
        Assert.DoesNotContain("app-sidebar", homeHtml);

        foreach (string assetPath in new[]
        {
            "/images/lod-softworks-32x106.png",
            "/favicon.ico",
            "/images/favicon-32x32.png",
            "/images/favicon-16x16.png",
            "/images/lod-softworks-512x512.png"
        })
        {
            HttpResponseMessage assetResponse = await client.GetAsync(assetPath);
            Assert.Equal(HttpStatusCode.OK, assetResponse.StatusCode);
            Assert.StartsWith("image/", assetResponse.Content.Headers.ContentType?.MediaType, StringComparison.OrdinalIgnoreCase);
        }

        HttpResponseMessage cssResponse = await client.GetAsync("/css/site.css");
        Assert.Equal(HttpStatusCode.OK, cssResponse.StatusCode);
    }

    [Fact]
    public async Task HealthCheck_ReturnsHealthy()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LegacyAttachmentDownloadEndpoint_Returns404()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/attachments/download?mailboxId=work&folderId=INBOX&itemId=1&attachmentId=0");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UnauthenticatedMcpRequest_Returns401WithProtectedResourceMetadata()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using HttpRequestMessage request = new(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };

        HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        string wwwAuthenticate = string.Join(" ", response.Headers.WwwAuthenticate.Select(static h => h.ToString()));
        System.Text.RegularExpressions.Match match = ResourceMetadataRegex().Match(wwwAuthenticate);
        Assert.True(match.Success, $"Expected resource_metadata in WWW-Authenticate header, got: {wwwAuthenticate}");

        Uri metadataUri = new(match.Groups[1].Value, UriKind.Absolute);
        HttpResponseMessage metadataResponse = await client.GetAsync(metadataUri.PathAndQuery);
        Assert.Equal(HttpStatusCode.OK, metadataResponse.StatusCode);

        using JsonDocument metadataDoc = JsonDocument.Parse(await metadataResponse.Content.ReadAsStringAsync());
        string? resource = metadataDoc.RootElement.GetProperty("resource").GetString();
        string? authServer = metadataDoc.RootElement.GetProperty("authorization_servers")[0].GetString();

        Assert.Equal(TestResourceUri, resource);
        Assert.Equal(TestIssuer, authServer);
    }

    [Fact]
    public async Task OAuthAuthorizationServerMetadata_AdvertisesRegistrationEndpointAndOmitsClientCredentials()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(OAuthConstants.Endpoints.Metadata);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        OAuthAuthorizationServerMetadata? metadata =
            await response.Content.ReadFromJsonAsync<OAuthAuthorizationServerMetadata>();

        Assert.NotNull(metadata);
        Assert.Equal(TestIssuer, metadata.Issuer);
        Assert.Equal($"{TestIssuer}{OAuthConstants.Endpoints.Authorize}", metadata.AuthorizationEndpoint);
        Assert.Equal($"{TestIssuer}{OAuthConstants.Endpoints.Token}", metadata.TokenEndpoint);
        Assert.Equal($"{TestIssuer}{OAuthConstants.Endpoints.Register}", metadata.RegistrationEndpoint);
        Assert.Contains(OAuthConstants.PkceMethodS256, metadata.CodeChallengeMethodsSupported);
        Assert.DoesNotContain("client_credentials", metadata.GrantTypesSupported);
    }

    [Fact]
    public async Task DynamicClientRegistration_ValidatesMetadataAndRejectsPendingClientAtTokenEndpoint()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage invalidGrant = await client.PostAsJsonAsync(
            OAuthConstants.Endpoints.Register,
            new
            {
                client_name = "Bad Service",
                redirect_uris = new[] { "https://bad.example.com/cb" },
                grant_types = new[] { "authorization_code", "client_credentials" }
            });
        Assert.Equal(HttpStatusCode.BadRequest, invalidGrant.StatusCode);
        OAuthErrorResponse? grantError = await invalidGrant.Content.ReadFromJsonAsync<OAuthErrorResponse>();
        Assert.Equal(OAuthConstants.Errors.InvalidClientMetadata, grantError?.Error);

        HttpResponseMessage invalidRedirect = await client.PostAsJsonAsync(
            OAuthConstants.Endpoints.Register,
            new
            {
                client_name = "Insecure Redirect",
                redirect_uris = new[] { "http://evil.example.com/cb" }
            });
        Assert.Equal(HttpStatusCode.BadRequest, invalidRedirect.StatusCode);
        OAuthErrorResponse? redirectError = await invalidRedirect.Content.ReadFromJsonAsync<OAuthErrorResponse>();
        Assert.Equal(OAuthConstants.Errors.InvalidRedirectUri, redirectError?.Error);

        HttpResponseMessage validResponse = await client.PostAsJsonAsync(
            OAuthConstants.Endpoints.Register,
            new
            {
                client_name = "Pending Test Client",
                redirect_uris = new[] { "http://127.0.0.1:41200/callback" },
                token_endpoint_auth_method = "none",
                logo_uri = "http://169.254.169.254/latest/meta-data"
            });
        Assert.Equal(HttpStatusCode.Created, validResponse.StatusCode);
        ClientRegistrationResponse? registered =
            await validResponse.Content.ReadFromJsonAsync<ClientRegistrationResponse>();
        Assert.NotNull(registered);
        Assert.StartsWith("mcp_", registered.ClientId, StringComparison.Ordinal);
        Assert.Null(registered.ClientSecret);

        HttpResponseMessage tokenAttempt = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.AuthorizationCode,
                ["client_id"] = registered.ClientId,
                ["code"] = "nonexistent",
                ["redirect_uri"] = "http://127.0.0.1:41200/callback",
                ["code_verifier"] = "verifier"
            }));
        Assert.Equal(HttpStatusCode.Unauthorized, tokenAttempt.StatusCode);
    }

    [Fact]
    public async Task AuthorizationCodeFlow_WithDcrToolAndMailboxAssignmentAndRefreshRotation_WorksEndToEnd()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string redirectUri = "http://localhost:41234/callback";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            client,
            "Muse Desktop",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        string codeVerifier = "verifier-for-muse-pkce-end-to-end-flow-1234567890";
        string codeChallenge = ComputeS256Challenge(codeVerifier);
        string state = "state-xyz";
        string authorizeUrl = BuildAuthorizeUrl(registered.ClientId, redirectUri, codeChallenge, state);

        // Sign in using the second whitelisted user in MicrosoftAuth:AllowedUsers
        await SignInTestUser(client, TestPartnerEmail, "Partner");

        HttpResponseMessage getAuthorize = await client.GetAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.OK, getAuthorize.StatusCode);
        Assert.Equal("DENY", string.Join(",", getAuthorize.Headers.GetValues("X-Frame-Options")));
        Assert.Contains("no-store", getAuthorize.Headers.CacheControl?.ToString());

        string html = await getAuthorize.Content.ReadAsStringAsync();
        Assert.Contains("Muse Desktop", html);
        Assert.Contains("/images/lod-softworks-32x106.png", html);
        Assert.Contains("https://lodsoftworks.com/privacy", html);
        Assert.Contains("https://lodsoftworks.com/terms", html);
        Assert.Contains("list_mailboxes", html);
        Assert.Contains("send_email", html);
        Assert.Contains("personal", html);
        Assert.Contains("work", html);
        Assert.Contains("localhost:41234", html);
        Assert.Contains(TestPartnerEmail, html);

        (string fieldName, string tokenValue) = ExtractAntiforgeryInput(html);

        // Selecting 0 tools must return 400 Bad Request
        HttpResponseMessage noToolsResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Authorize,
            BuildConsentForm(fieldName, tokenValue, registered.ClientId, redirectUri, state, codeChallenge, [], ["personal"]));
        Assert.Equal(HttpStatusCode.BadRequest, noToolsResponse.StatusCode);
        (fieldName, tokenValue) = ExtractAntiforgeryInput(await noToolsResponse.Content.ReadAsStringAsync());

        // Selecting 0 mailboxes must return 400 Bad Request
        HttpResponseMessage noMailboxesResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Authorize,
            BuildConsentForm(fieldName, tokenValue, registered.ClientId, redirectUri, state, codeChallenge, ["list_mailboxes"], []));
        Assert.Equal(HttpStatusCode.BadRequest, noMailboxesResponse.StatusCode);
        (fieldName, tokenValue) = ExtractAntiforgeryInput(await noMailboxesResponse.Content.ReadAsStringAsync());

        // Signed-in whitelisted user approves and redirects with code and state
        HttpResponseMessage approveResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Authorize,
            BuildConsentForm(
                fieldName,
                tokenValue,
                registered.ClientId,
                redirectUri,
                state,
                codeChallenge,
                ["list_mailboxes", "list_folders"],
                ["personal"]));

        Assert.Equal(HttpStatusCode.Redirect, approveResponse.StatusCode);
        Uri? redirectLocation = approveResponse.Headers.Location;
        Assert.NotNull(redirectLocation);
        Assert.StartsWith(redirectUri, redirectLocation.ToString(), StringComparison.Ordinal);

        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> callbackQuery =
            QueryHelpers.ParseQuery(redirectLocation.Query);
        Assert.Equal(state, callbackQuery["state"].ToString());
        string code = callbackQuery["code"].ToString();
        Assert.False(string.IsNullOrEmpty(code));

        HttpResponseMessage tokenResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.AuthorizationCode,
                ["client_id"] = registered.ClientId,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = codeVerifier,
                ["resource"] = TestResourceUri
            }));

        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
        OAuthTokenResponse? tokens = await tokenResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>();
        Assert.NotNull(tokens);
        Assert.False(string.IsNullOrEmpty(tokens.AccessToken));
        Assert.False(string.IsNullOrEmpty(tokens.RefreshToken));

        // Replaying the same authorization code must fail
        HttpResponseMessage replayResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.AuthorizationCode,
                ["client_id"] = registered.ClientId,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = codeVerifier
            }));
        Assert.Equal(HttpStatusCode.BadRequest, replayResponse.StatusCode);

        // Refresh token rotates and allows idempotent grace replay until the replacement rotates
        HttpResponseMessage refreshResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = registered.ClientId,
                ["refresh_token"] = tokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);
        OAuthTokenResponse? rotatedTokens = await refreshResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>();
        Assert.NotNull(rotatedTokens);
        Assert.NotEqual(tokens.RefreshToken, rotatedTokens.RefreshToken);

        HttpResponseMessage graceReplayResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = registered.ClientId,
                ["refresh_token"] = tokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.OK, graceReplayResponse.StatusCode);
        OAuthTokenResponse? graceReplayTokens = await graceReplayResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>();
        Assert.Equal(rotatedTokens.RefreshToken, graceReplayTokens!.RefreshToken);

        HttpResponseMessage secondRefreshResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = registered.ClientId,
                ["refresh_token"] = rotatedTokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.OK, secondRefreshResponse.StatusCode);
        OAuthTokenResponse? thirdTokens = await secondRefreshResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>();
        Assert.NotEqual(rotatedTokens.RefreshToken, thirdTokens!.RefreshToken);

        HttpResponseMessage oldRefreshReplay = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = registered.ClientId,
                ["refresh_token"] = tokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.BadRequest, oldRefreshReplay.StatusCode);
        OAuthErrorResponse? oldReplayError = await oldRefreshReplay.Content.ReadFromJsonAsync<OAuthErrorResponse>();
        Assert.Equal(OAuthConstants.Errors.InvalidGrant, oldReplayError?.Error);

        // Revoking the active refresh token invalidates it
        HttpResponseMessage revokeResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Revoke,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = thirdTokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.OK, revokeResponse.StatusCode);

        HttpResponseMessage refreshAfterRevoke = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = registered.ClientId,
                ["refresh_token"] = thirdTokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.BadRequest, refreshAfterRevoke.StatusCode);
    }

    [Fact]
    public async Task AuthorizeDeny_RedirectsWithAccessDenied()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string redirectUri = "https://client.example.com/callback";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            client,
            "Deny Test",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        await SignInTestUser(client);

        string challenge = ComputeS256Challenge("deny-verifier-1234567890123456789012345");
        HttpResponseMessage getAuthorize = await client.GetAsync(
            BuildAuthorizeUrl(registered.ClientId, redirectUri, challenge, "deny-state"));
        string html = await getAuthorize.Content.ReadAsStringAsync();
        (string fieldName, string tokenValue) = ExtractAntiforgeryInput(html);

        HttpResponseMessage denyResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Authorize,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [fieldName] = tokenValue,
                ["ClientId"] = registered.ClientId,
                ["RedirectUri"] = redirectUri,
                ["ResponseType"] = OAuthConstants.ResponseTypeCode,
                ["Scope"] = "mcp:tools",
                ["State"] = "deny-state",
                ["CodeChallenge"] = challenge,
                ["CodeChallengeMethod"] = OAuthConstants.PkceMethodS256,
                ["Resource"] = TestResourceUri,
                ["Decision"] = "deny"
            }));

        Assert.Equal(HttpStatusCode.Redirect, denyResponse.StatusCode);
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query =
            QueryHelpers.ParseQuery(denyResponse.Headers.Location!.Query);
        Assert.Equal(OAuthConstants.Errors.AccessDenied, query["error"].ToString());
        Assert.Equal("deny-state", query["state"].ToString());
    }

    [Fact]
    public async Task TokenEndpoint_RejectsWrongPkceVerifier()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string redirectUri = "http://localhost:41236/callback";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            client,
            "PKCE Test",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        string verifier = "pkce-verifier-muse-correct-12345678901234567890";
        string code = await ObtainAuthorizationCode(client, registered.ClientId, redirectUri, verifier, ["list_mailboxes"], ["personal"]);

        HttpResponseMessage response = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.AuthorizationCode,
                ["client_id"] = registered.ClientId,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = "wrong-pkce-verifier-value",
                ["resource"] = TestResourceUri
            }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        OAuthErrorResponse? error = await response.Content.ReadFromJsonAsync<OAuthErrorResponse>();
        Assert.NotNull(error);
        Assert.Equal(OAuthConstants.Errors.InvalidGrant, error.Error);
    }

    [Fact]
    public async Task McpClient_AsDynamicPublicClient_EnforcesToolAndMailboxAllowlists()
    {
        Mock<ISmtpClient> smtpClientMock = new();
        smtpClientMock.Setup(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), null))
            .ReturnsAsync("OK");

        Mock<ISmtpClientFactory> smtpFactoryMock = new();
        smtpFactoryMock.Setup(f => f.CreateConnectedClient("personal", It.IsAny<CancellationToken>()))
            .ReturnsAsync(smtpClientMock.Object);

        using WebApplicationFactory<Program> customFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ISmtpClientFactory>(smtpFactoryMock.Object);
            });
        });

        HttpClient authClient = customFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string redirectUri = "http://localhost:41235/callback";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            authClient,
            "Muse",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        string accessToken = await ObtainTokenViaAuthorizationCode(
            authClient,
            registered.ClientId,
            clientSecret: null,
            redirectUri,
            ["list_mailboxes", "create_folder", "send_email"],
            ["personal"]);

        await using McpClient mcpClient = await CreateAuthenticatedMcpClient(customFactory, accessToken);

        IList<McpClientTool> tools = await mcpClient.ListToolsAsync();
        string[] toolNames = tools.Select(static t => t.Name).ToArray();

        Assert.Equal(["create_folder", "list_mailboxes", "send_email"], toolNames.OrderBy(static n => n).ToArray());

        // list_mailboxes returns only the client's allowed mailbox ("personal"), excluding "work"
        CallToolResult mailboxesResult = await mcpClient.CallToolAsync("list_mailboxes", new Dictionary<string, object?>());
        Assert.NotEqual(true, mailboxesResult.IsError);
        string mailboxesText = ExtractText(mailboxesResult);
        Assert.Contains("personal", mailboxesText);
        Assert.DoesNotContain("work@example.com", mailboxesText);

        // create_folder on allowed mailbox "personal" executes validation in ImapMailboxService
        CallToolResult createFolderResult = await mcpClient.CallToolAsync(
            "create_folder",
            new Dictionary<string, object?>
            {
                ["mailboxId"] = "personal",
                ["folderName"] = "   "
            });
        Assert.Contains("Folder name cannot be empty", ExtractText(createFolderResult));

        // send_email on allowed mailbox "personal" succeeds without any global EmailSending flag
        CallToolResult sendResult = await mcpClient.CallToolAsync(
            "send_email",
            new Dictionary<string, object?>
            {
                ["mailboxId"] = "personal",
                ["to"] = new[] { "recipient@example.com" },
                ["subject"] = "Integration Test",
                ["bodyText"] = "Hello from OAuth MCP client"
            });
        Assert.NotEqual(true, sendResult.IsError);
        Assert.Contains("Email successfully sent", ExtractText(sendResult));
        smtpClientMock.Verify(c => c.SendAsync(It.IsAny<MimeMessage>(), It.IsAny<CancellationToken>(), null), Times.Once);

        // Calling an allowed tool on an unauthorized mailbox ("work") must be denied
        await Assert.ThrowsAnyAsync<McpException>(async () =>
            await mcpClient.CallToolAsync(
                "create_folder",
                new Dictionary<string, object?>
                {
                    ["mailboxId"] = "work",
                    ["folderName"] = "Test"
                }));

        // Calling an unauthorized tool ("trash_item") must be denied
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

    [Fact]
    public async Task McpClient_DownloadAttachmentTool_ReturnsAttachmentOverMcp()
    {
        Mock<IMailboxService> mailboxServiceMock = new();
        EmailAttachmentContent attachment = new("0", "sample.pdf", "application/pdf", 4, "AQIDBA==");
        mailboxServiceMock.Setup(s => s.GetAttachment("work", "INBOX", "42", "0", It.IsAny<CancellationToken>()))
            .ReturnsAsync(attachment);

        using WebApplicationFactory<Program> customFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddScoped<IMailboxService>(_ => mailboxServiceMock.Object);
            });
        });

        HttpClient authClient = customFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string redirectUri = "http://localhost:41240/callback";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            authClient,
            "Attachment Client",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        string accessToken = await ObtainTokenViaAuthorizationCode(
            authClient,
            registered.ClientId,
            clientSecret: null,
            redirectUri,
            ["download_attachment"],
            ["work"]);

        await using McpClient mcpClient = await CreateAuthenticatedMcpClient(customFactory, accessToken);

        CallToolResult result = await mcpClient.CallToolAsync(
            "download_attachment",
            new Dictionary<string, object?>
            {
                ["mailboxId"] = "work",
                ["folderId"] = "INBOX",
                ["itemId"] = "42",
                ["attachmentId"] = "0"
            });

        Assert.NotEqual(true, result.IsError);
        string text = ExtractText(result);
        Assert.Contains("sample.pdf", text);
        Assert.Contains("application/pdf", text);
        Assert.Contains("AQIDBA==", text);
    }

    [Fact]
    public async Task McpClient_ListTools_ExposesTitlesAndAnnotationHintsOverHttp()
    {
        Dictionary<string, (string Title, bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld)> expectedTools =
            new(StringComparer.Ordinal)
            {
                ["list_mailboxes"] = ("List Mailboxes", true, false, true, false),
                ["list_folders"] = ("List Folders", true, false, true, false),
                ["list_folder_items"] = ("List Folder Items", true, false, true, false),
                ["get_item"] = ("Get Item", true, false, true, false),
                ["download_attachment"] = ("Download Attachment", true, false, true, false),
                ["move_item"] = ("Move Item", false, false, false, false),
                ["trash_item"] = ("Trash Item", false, true, false, false),
                ["archive_item"] = ("Archive Item", false, false, false, false),
                ["send_email"] = ("Send Email", false, true, false, true),
                ["create_folder"] = ("Create Folder", false, false, false, false),
                ["mark_item_read"] = ("Mark Item Read", false, false, true, false),
                ["mark_item_unread"] = ("Mark Item Unread", false, false, true, false),
                ["mark_item_flagged"] = ("Mark Item Flagged", false, false, true, false),
                ["mark_item_unflagged"] = ("Mark Item Unflagged", false, false, true, false)
            };

        HttpClient authClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string redirectUri = "http://localhost:41241/callback";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            authClient,
            "Annotations Client",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        string accessToken = await ObtainTokenViaAuthorizationCode(
            authClient,
            registered.ClientId,
            clientSecret: null,
            redirectUri,
            expectedTools.Keys.ToArray(),
            ["work"]);

        await using McpClient mcpClient = await CreateAuthenticatedMcpClient(accessToken);

        IList<McpClientTool> listedTools = await mcpClient.ListToolsAsync();
        Assert.Equal(expectedTools.Count, listedTools.Count);

        foreach (McpClientTool clientTool in listedTools)
        {
            Assert.True(expectedTools.TryGetValue(clientTool.Name, out (string Title, bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld) expected),
                $"Unexpected tool '{clientTool.Name}'.");

            Tool protocolTool = clientTool.ProtocolTool;
            Assert.Equal(expected.Title, protocolTool.Title);
            Assert.NotNull(protocolTool.Annotations);
            Assert.Equal(expected.ReadOnly, protocolTool.Annotations.ReadOnlyHint);
            Assert.Equal(expected.Destructive, protocolTool.Annotations.DestructiveHint);
            Assert.Equal(expected.Idempotent, protocolTool.Annotations.IdempotentHint);
            Assert.Equal(expected.OpenWorld, protocolTool.Annotations.OpenWorldHint);
        }
    }

    [Fact]
    public async Task McpClient_AsDynamicConfidentialClient_EnforcesConsentAssignedTools_AndUpdatesOnReauthorization()
    {
        HttpClient authClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string redirectUri = "https://chatgpt.com/connector_platform_oauth_redirect";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            authClient,
            "ChatGPT",
            [redirectUri],
            OAuthConstants.AuthMethods.ClientSecretPost);
        Assert.False(string.IsNullOrEmpty(registered.ClientSecret));

        string accessToken = await ObtainTokenViaAuthorizationCode(
            authClient,
            registered.ClientId,
            registered.ClientSecret,
            redirectUri,
            ["list_folders", "get_item"],
            ["work"]);

        await using (McpClient mcpClient = await CreateAuthenticatedMcpClient(accessToken))
        {
            IList<McpClientTool> tools = await mcpClient.ListToolsAsync();
            string[] toolNames = tools.Select(static t => t.Name).ToArray();

            Assert.DoesNotContain("list_mailboxes", toolNames);
            Assert.Contains("list_folders", toolNames);
            Assert.Contains("get_item", toolNames);

            await Assert.ThrowsAnyAsync<McpException>(async () =>
                await mcpClient.CallToolAsync("list_mailboxes", new Dictionary<string, object?>()));
        }

        // Re-authorize the same client and update its allowed tools and mailboxes
        string updatedToken = await ObtainTokenViaAuthorizationCode(
            authClient,
            registered.ClientId,
            registered.ClientSecret,
            redirectUri,
            ["list_mailboxes"],
            ["personal"]);

        await using McpClient updatedMcpClient = await CreateAuthenticatedMcpClient(updatedToken);
        IList<McpClientTool> updatedTools = await updatedMcpClient.ListToolsAsync();
        Assert.Equal(["list_mailboxes"], updatedTools.Select(static t => t.Name).ToArray());

        CallToolResult mailboxesResult = await updatedMcpClient.CallToolAsync("list_mailboxes", new Dictionary<string, object?>());
        string mailboxesText = ExtractText(mailboxesResult);
        Assert.Contains("personal", mailboxesText);
        Assert.DoesNotContain("work@example.com", mailboxesText);
    }

    [Fact]
    public async Task RateLimiting_Returns429WhenRegistrationOrAuthorizePostLimitExceeded()
    {
        await using StrictRateLimitWebApplicationFactory strictFactory = new();
        HttpClient client = strictFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        ClientRegistrationResponse? registered = null;
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            HttpResponseMessage okReg = await client.PostAsJsonAsync(
                OAuthConstants.Endpoints.Register,
                new
                {
                    client_name = $"Rate Client {attempt}",
                    redirect_uris = new[] { "http://127.0.0.1:49000/cb" }
                });
            Assert.Equal(HttpStatusCode.Created, okReg.StatusCode);
            registered = await okReg.Content.ReadFromJsonAsync<ClientRegistrationResponse>();
        }

        HttpResponseMessage throttledReg = await client.PostAsJsonAsync(
            OAuthConstants.Endpoints.Register,
            new
            {
                client_name = "Rate Client 3",
                redirect_uris = new[] { "http://127.0.0.1:49000/cb" }
            });
        Assert.Equal(HttpStatusCode.TooManyRequests, throttledReg.StatusCode);
        OAuthErrorResponse? regError = await throttledReg.Content.ReadFromJsonAsync<OAuthErrorResponse>();
        Assert.Equal(OAuthConstants.Errors.TemporarilyUnavailable, regError?.Error);

        await SignInTestUser(client);

        string challenge = ComputeS256Challenge("rate-limit-verifier-12345678901234567890123");
        string authorizeUrl = BuildAuthorizeUrl(registered!.ClientId, "http://127.0.0.1:49000/cb", challenge, "s1");

        HttpResponseMessage getResponse = await client.GetAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        string html = await getResponse.Content.ReadAsStringAsync();
        (string fieldName, string tokenValue) = ExtractAntiforgeryInput(html);

        for (int attempt = 1; attempt <= 2; attempt++)
        {
            HttpResponseMessage invalidSelection = await client.PostAsync(
                OAuthConstants.Endpoints.Authorize,
                BuildConsentForm(
                    fieldName,
                    tokenValue,
                    registered.ClientId,
                    "http://127.0.0.1:49000/cb",
                    "s1",
                    challenge,
                    [],
                    []));
            Assert.Equal(HttpStatusCode.BadRequest, invalidSelection.StatusCode);
            (fieldName, tokenValue) = ExtractAntiforgeryInput(await invalidSelection.Content.ReadAsStringAsync());
        }

        HttpResponseMessage throttledAuth = await client.PostAsync(
            OAuthConstants.Endpoints.Authorize,
            BuildConsentForm(
                fieldName,
                tokenValue,
                registered.ClientId,
                "http://127.0.0.1:49000/cb",
                "s1",
                challenge,
                [],
                []));
        Assert.Equal(HttpStatusCode.TooManyRequests, throttledAuth.StatusCode);

        HttpResponseMessage getAfterThrottle = await client.GetAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.OK, getAfterThrottle.StatusCode);
    }

    [Fact]
    public async Task UnauthenticatedAuthorize_RedirectsToMicrosoftOAuthChallenge_WithConsumersTenantAndIdentityOnlyScopes()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string redirectUri = "http://127.0.0.1:49300/cb";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            client,
            "Challenge Test Client",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        string challenge = ComputeS256Challenge("challenge-verifier-12345678901234567890123");
        string authorizeUrl = BuildAuthorizeUrl(registered.ClientId, redirectUri, challenge, "state-1");

        HttpResponseMessage authorizeResponse = await client.GetAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.Redirect, authorizeResponse.StatusCode);
        Assert.NotNull(authorizeResponse.Headers.Location);
        Assert.StartsWith("/auth/login", authorizeResponse.Headers.Location.PathAndQuery, StringComparison.OrdinalIgnoreCase);

        HttpResponseMessage loginResponse = await client.GetAsync(authorizeResponse.Headers.Location.PathAndQuery);
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        Uri? microsoftUri = loginResponse.Headers.Location;
        Assert.NotNull(microsoftUri);
        Assert.Equal("login.microsoftonline.com", microsoftUri.Host);
        Assert.StartsWith("/consumers/oauth2/v2.0/authorize", microsoftUri.AbsolutePath, StringComparison.Ordinal);

        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query = QueryHelpers.ParseQuery(microsoftUri.Query);
        Assert.Equal(TestMicrosoftClientId, query["client_id"].ToString());
        Assert.Equal(MicrosoftAuthConstants.SelectAccountPrompt, query["prompt"].ToString());
        Assert.DoesNotContain("offline_access", query["scope"].ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthLogin_IncludesSelectAccountPromptForAccountSelection()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        HttpResponseMessage loginResponse = await client.GetAsync(MicrosoftAuthConstants.LoginPath);
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        Uri? microsoftUri = loginResponse.Headers.Location;
        Assert.NotNull(microsoftUri);
        Assert.Equal("login.microsoftonline.com", microsoftUri.Host);

        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query = QueryHelpers.ParseQuery(microsoftUri.Query);
        Assert.Equal(MicrosoftAuthConstants.SelectAccountPrompt, query["prompt"].ToString());
    }

    [Fact]
    public async Task AuthLogin_RejectsExternalOpenRedirectReturnUrl()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        HttpResponseMessage response = await client.GetAsync("/auth/login?returnUrl=https://evil.example.com/phish");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        Assert.Equal("login.microsoftonline.com", response.Headers.Location.Host);
        Assert.DoesNotContain("evil.example.com", response.Headers.Location.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NonWhitelistedMicrosoftUser_IsRedirectedToAccessDeniedOnAuthorize()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string redirectUri = "http://127.0.0.1:49301/cb";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            client,
            "Intruder Test Client",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        await SignInTestUser(client, "intruder@outlook.com", "Intruder");

        string challenge = ComputeS256Challenge("intruder-verifier-123456789012345678901234");
        string authorizeUrl = BuildAuthorizeUrl(registered.ClientId, redirectUri, challenge, "state-x");

        HttpResponseMessage authorizeGet = await client.GetAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.Redirect, authorizeGet.StatusCode);
        Assert.NotNull(authorizeGet.Headers.Location);
        Assert.StartsWith("/auth/access-denied", authorizeGet.Headers.Location.PathAndQuery, StringComparison.OrdinalIgnoreCase);

        HttpResponseMessage deniedPage = await client.GetAsync("/auth/access-denied");
        Assert.Equal(HttpStatusCode.OK, deniedPage.StatusCode);
        string deniedHtml = await deniedPage.Content.ReadAsStringAsync();
        Assert.Contains("You Shall Not Pass", deniedHtml);
        Assert.Contains("MicrosoftAuth:AllowedUsers", deniedHtml);
        Assert.Contains("you-shall-not-pass.jpg", deniedHtml);

        HttpResponseMessage illustrationResponse = await client.GetAsync("/images/you-shall-not-pass.jpg");
        Assert.Equal(HttpStatusCode.OK, illustrationResponse.StatusCode);
        Assert.StartsWith("image/", illustrationResponse.Content.Headers.ContentType?.MediaType, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthLogout_ClearsCookieSession()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        await SignInTestUser(client);

        HttpResponseMessage signedInHome = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, signedInHome.StatusCode);
        string signedInHtml = await signedInHome.Content.ReadAsStringAsync();
        Assert.Contains("Zach", signedInHtml);
        Assert.Contains("Sign out", signedInHtml);

        (string fieldName, string tokenValue) = ExtractAntiforgeryInput(signedInHtml);
        HttpResponseMessage logoutResponse = await client.PostAsync(
            "/auth/logout",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [fieldName] = tokenValue
            }));
        Assert.Equal(HttpStatusCode.Redirect, logoutResponse.StatusCode);

        HttpResponseMessage homeAfterLogout = await client.GetAsync("/");
        string afterHtml = await homeAfterLogout.Content.ReadAsStringAsync();
        Assert.Contains("/auth/login", afterHtml);
        Assert.DoesNotContain("Sign out", afterHtml);
    }

    [Fact]
    public async Task UnconfiguredMicrosoftAuth_ServesOverviewAndRedirectsLoginToSetupMessage()
    {
        await using UnconfiguredMicrosoftAuthWebApplicationFactory unconfiguredFactory = new();
        HttpClient client = unconfiguredFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        HttpResponseMessage homeResponse = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, homeResponse.StatusCode);
        string homeHtml = await homeResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("/auth/login", homeHtml);

        HttpResponseMessage loginResponse = await client.GetAsync("/auth/login");
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        Assert.Equal("/auth/access-denied", loginResponse.Headers.Location?.OriginalString);

        HttpResponseMessage deniedPage = await client.GetAsync("/auth/access-denied");
        Assert.Equal(HttpStatusCode.OK, deniedPage.StatusCode);
        string deniedHtml = await deniedPage.Content.ReadAsStringAsync();
        Assert.Contains("Microsoft OAuth Not Configured", deniedHtml);
    }

    [Fact]
    public async Task AuthenticatedUserDashboard_ShowsServerInfoEndpointsMailboxesToolsAndClients()
    {
        HttpClient anonClient = _factory.CreateClient();
        HttpClient ownerClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string redirectUri = "http://127.0.0.1:41950/callback";
        const string clientName = "Dashboard Inspection Client";
        ClientRegistrationResponse registered = await RegisterClientAsync(
            ownerClient,
            clientName,
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        string verifier = "dashboard-inspector-pkce-verifier-12345678901234";
        await ObtainAuthorizationCode(ownerClient, registered.ClientId, redirectUri, verifier, ["list_mailboxes"], ["personal"]);

        IOAuthClientStore clientStore = _factory.Services.GetRequiredService<IOAuthClientStore>();
        int expectedClientCount = clientStore.GetApprovedClients().Count;
        Assert.True(expectedClientCount >= 1);

        HttpResponseMessage anonHome = await anonClient.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, anonHome.StatusCode);
        string anonHtml = await anonHome.Content.ReadAsStringAsync();
        Assert.Contains($">{expectedClientCount}<", anonHtml);
        Assert.Contains("/auth/login", anonHtml);
        Assert.DoesNotContain(clientName, anonHtml);
        Assert.DoesNotContain(OAuthConstants.Endpoints.Register, anonHtml);
        Assert.DoesNotContain("list_mailboxes", anonHtml);
        Assert.DoesNotContain("app-sidebar", anonHtml);

        HttpResponseMessage ownerHome = await ownerClient.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, ownerHome.StatusCode);
        string ownerHtml = await ownerHome.Content.ReadAsStringAsync();
        Assert.Contains("app-sidebar", ownerHtml);
        Assert.Contains("app-brand-logo", ownerHtml);
        Assert.DoesNotContain("app-sidebar-logo", ownerHtml);
        Assert.Contains("Server Info", ownerHtml);
        Assert.Contains(TestResourceUri, ownerHtml);
        Assert.Contains(OAuthConstants.Endpoints.Register, ownerHtml);
        Assert.Contains(OAuthConstants.Endpoints.Authorize, ownerHtml);
        Assert.Contains(OAuthConstants.Endpoints.Token, ownerHtml);
        Assert.Contains(OAuthConstants.Endpoints.Revoke, ownerHtml);
        Assert.Contains("/health", ownerHtml);
        Assert.Contains("Configured Mailboxes", ownerHtml);
        Assert.Contains("personal@example.com", ownerHtml);
        Assert.Contains("work@example.com", ownerHtml);
        Assert.Contains("list_mailboxes", ownerHtml);
        Assert.Contains("send_email", ownerHtml);
        Assert.Contains(clientName, ownerHtml);
        Assert.Contains(registered.ClientId, ownerHtml);
        Assert.DoesNotContain("super-secret-password", ownerHtml);
    }

    [Fact]
    public async Task NonWhitelistedAuthenticatedUser_SeesUnauthenticatedLandingViewOnHomePage()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        await SignInTestUser(client, "intruder@outlook.com", "Intruder");

        HttpResponseMessage homeResponse = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, homeResponse.StatusCode);
        string homeHtml = await homeResponse.Content.ReadAsStringAsync();
        Assert.Contains("/auth/login", homeHtml);
        Assert.Contains("Registered client", homeHtml);
        Assert.DoesNotContain("app-sidebar", homeHtml);
        Assert.DoesNotContain(OAuthConstants.Endpoints.Register, homeHtml);
        Assert.DoesNotContain("Configured Mailboxes", homeHtml);
    }

    [Fact]
    public async Task ClientsPage_RequiresWhitelistedUserAuthentication()
    {
        HttpClient anonClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        HttpResponseMessage anonGet = await anonClient.GetAsync("/clients");
        Assert.Equal(HttpStatusCode.Redirect, anonGet.StatusCode);
        Assert.NotNull(anonGet.Headers.Location);
        Assert.StartsWith("/auth/login", anonGet.Headers.Location.PathAndQuery, StringComparison.OrdinalIgnoreCase);

        HttpClient intruderClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        await SignInTestUser(intruderClient, "intruder@outlook.com", "Intruder");

        HttpResponseMessage intruderGet = await intruderClient.GetAsync("/clients");
        Assert.Equal(HttpStatusCode.Redirect, intruderGet.StatusCode);
        Assert.NotNull(intruderGet.Headers.Location);
        Assert.StartsWith("/auth/access-denied", intruderGet.Headers.Location.PathAndQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ClientsPage_AuthorizedUserCanManageToolsAndMailboxesImmediatelyAndDeleteClients()
    {
        HttpClient ownerClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string approvedRedirectUri = "http://127.0.0.1:41960/callback";
        const string approvedName = "Claude Desktop";
        ClientRegistrationResponse approvedReg = await RegisterClientAsync(
            ownerClient,
            approvedName,
            [approvedRedirectUri],
            OAuthConstants.AuthMethods.None);

        string verifier = "clients-page-pkce-verifier-123456789012345678";
        string code = await ObtainAuthorizationCode(
            ownerClient,
            approvedReg.ClientId,
            approvedRedirectUri,
            verifier,
            ["list_mailboxes"],
            ["personal"]);

        HttpResponseMessage tokenResponse = await ownerClient.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.AuthorizationCode,
                ["client_id"] = approvedReg.ClientId,
                ["code"] = code,
                ["redirect_uri"] = approvedRedirectUri,
                ["code_verifier"] = verifier,
                ["resource"] = TestResourceUri
            }));
        tokenResponse.EnsureSuccessStatusCode();
        OAuthTokenResponse? tokens = await tokenResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>();
        Assert.NotNull(tokens);
        Assert.NotNull(tokens.RefreshToken);

        const string pendingName = "Cursor IDE";
        ClientRegistrationResponse pendingReg = await RegisterClientAsync(
            ownerClient,
            pendingName,
            ["http://127.0.0.1:41961/callback"],
            OAuthConstants.AuthMethods.None);

        HttpResponseMessage clientsPage = await ownerClient.GetAsync("/clients");
        Assert.Equal(HttpStatusCode.OK, clientsPage.StatusCode);
        string clientsHtml = await clientsPage.Content.ReadAsStringAsync();
        Assert.Contains(approvedName, clientsHtml);
        Assert.Contains(approvedReg.ClientId, clientsHtml);
        Assert.Contains("client-icon--claude", clientsHtml);
        Assert.Contains(pendingName, clientsHtml);
        Assert.Contains(pendingReg.ClientId, clientsHtml);
        Assert.Contains("client-icon--cursor", clientsHtml);

        // Open access editor for Claude Desktop and update both tools and mailboxes
        HttpResponseMessage editGet = await ownerClient.GetAsync($"/clients?editClient={Uri.EscapeDataString(approvedReg.ClientId)}");
        Assert.Equal(HttpStatusCode.OK, editGet.StatusCode);
        string editHtml = await editGet.Content.ReadAsStringAsync();
        (string fieldName, string tokenValue) = ExtractAntiforgeryInput(editHtml);

        HttpResponseMessage updatePost = await ownerClient.PostAsync(
            "/clients?handler=UpdatePermissions",
            new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>(fieldName, tokenValue),
                new KeyValuePair<string, string>("clientId", approvedReg.ClientId),
                new KeyValuePair<string, string>("selectedTools", "list_mailboxes"),
                new KeyValuePair<string, string>("selectedTools", "list_folders"),
                new KeyValuePair<string, string>("selectedMailboxes", "work")
            ]));
        Assert.Equal(HttpStatusCode.Redirect, updatePost.StatusCode);

        // Updated tool + mailbox selections take effect immediately on the client's existing access token
        await using (McpClient mcpClient = await CreateAuthenticatedMcpClient(tokens.AccessToken))
        {
            IList<McpClientTool> listedTools = await mcpClient.ListToolsAsync();
            Assert.Equal(["list_folders", "list_mailboxes"], listedTools.Select(static t => t.Name).OrderBy(static n => n).ToArray());

            CallToolResult mailboxesResult = await mcpClient.CallToolAsync("list_mailboxes", new Dictionary<string, object?>());
            string mailboxesText = ExtractText(mailboxesResult);
            Assert.Contains("work@example.com", mailboxesText);
            Assert.DoesNotContain("personal@example.com", mailboxesText);
        }

        // Delete approved client via /clients
        HttpResponseMessage refreshedGet = await ownerClient.GetAsync("/clients");
        string refreshedHtml = await refreshedGet.Content.ReadAsStringAsync();
        (string deleteField, string deleteToken) = ExtractAntiforgeryInput(refreshedHtml);

        HttpResponseMessage deleteApprovedPost = await ownerClient.PostAsync(
            "/clients?handler=DeleteClient",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [deleteField] = deleteToken,
                ["clientId"] = approvedReg.ClientId
            }));
        Assert.Equal(HttpStatusCode.Redirect, deleteApprovedPost.StatusCode);

        // Deleted client's access token has no tools and refresh token is revoked
        await using (McpClient deletedMcpClient = await CreateAuthenticatedMcpClient(tokens.AccessToken))
        {
            IList<McpClientTool> listedTools = await deletedMcpClient.ListToolsAsync();
            Assert.Empty(listedTools);
        }

        HttpResponseMessage refreshAfterDelete = await ownerClient.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = approvedReg.ClientId,
                ["refresh_token"] = tokens.RefreshToken,
                ["resource"] = TestResourceUri
            }));
        Assert.Equal(HttpStatusCode.Unauthorized, refreshAfterDelete.StatusCode);
        OAuthErrorResponse? refreshError = await refreshAfterDelete.Content.ReadFromJsonAsync<OAuthErrorResponse>();
        Assert.Equal(OAuthConstants.Errors.InvalidClient, refreshError?.Error);

        // Delete pending client as well
        HttpResponseMessage afterDeleteGet = await ownerClient.GetAsync("/clients");
        string afterDeleteHtml = await afterDeleteGet.Content.ReadAsStringAsync();
        Assert.DoesNotContain(approvedReg.ClientId, afterDeleteHtml);
        (string pendingDeleteField, string pendingDeleteToken) = ExtractAntiforgeryInput(afterDeleteHtml);

        HttpResponseMessage deletePendingPost = await ownerClient.PostAsync(
            "/clients?handler=DeleteClient",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [pendingDeleteField] = pendingDeleteToken,
                ["clientId"] = pendingReg.ClientId
            }));
        Assert.Equal(HttpStatusCode.Redirect, deletePendingPost.StatusCode);

        HttpResponseMessage finalClientsGet = await ownerClient.GetAsync("/clients");
        string finalHtml = await finalClientsGet.Content.ReadAsStringAsync();
        Assert.DoesNotContain(pendingReg.ClientId, finalHtml);
    }

    [Fact]
    public async Task ClientsAndAuthorizePages_DoNotTriggerAntiforgeryCacheHeaderOverrideWarnings()
    {
        ConcurrentQueue<CapturedLog> antiforgeryWarnings = new();
        using AntiforgeryWarningCaptureLoggerProvider loggerProvider = new(antiforgeryWarnings);
        using WebApplicationFactory<Program> factory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(loggerProvider)));

        HttpClient ownerClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        await SignInTestUser(ownerClient);

        string redirectUri = "http://127.0.0.1:49650/callback";
        ClientRegistrationResponse pendingReg = await RegisterClientAsync(
            ownerClient,
            "Cache Header Test Client",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        HttpResponseMessage clientsGet = await ownerClient.GetAsync("/clients");
        Assert.Equal(HttpStatusCode.OK, clientsGet.StatusCode);
        AssertNoCacheHeaders(clientsGet);
        string clientsHtml = await clientsGet.Content.ReadAsStringAsync();
        (string deleteField, string deleteToken) = ExtractAntiforgeryInput(clientsHtml);

        string challenge = ComputeS256Challenge("antiforgery-cache-verifier-12345678901234567890");
        string authorizeUrl = BuildAuthorizeUrl(pendingReg.ClientId, redirectUri, challenge, "cache-state");

        HttpResponseMessage authorizeGet = await ownerClient.GetAsync(authorizeUrl);
        Assert.Equal(HttpStatusCode.OK, authorizeGet.StatusCode);
        AssertNoCacheHeaders(authorizeGet);
        string authorizeHtml = await authorizeGet.Content.ReadAsStringAsync();
        (string authorizeField, string authorizeToken) = ExtractAntiforgeryInput(authorizeHtml);

        HttpResponseMessage authorizeInvalidPost = await ownerClient.PostAsync(
            OAuthConstants.Endpoints.Authorize,
            BuildConsentForm(
                authorizeField,
                authorizeToken,
                pendingReg.ClientId,
                redirectUri,
                "cache-state",
                challenge,
                [],
                []));
        Assert.Equal(HttpStatusCode.BadRequest, authorizeInvalidPost.StatusCode);
        AssertNoCacheHeaders(authorizeInvalidPost);

        HttpResponseMessage deletePost = await ownerClient.PostAsync(
            "/clients?handler=DeleteClient",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                [deleteField] = deleteToken,
                ["clientId"] = pendingReg.ClientId
            }));
        Assert.Equal(HttpStatusCode.Redirect, deletePost.StatusCode);
        AssertNoCacheHeaders(deletePost);

        Assert.Empty(antiforgeryWarnings);
    }

    [Fact]
    public async Task RefreshTokenGrant_AllowsPublicClientWithoutClientId_AndRejectsConfidentialClientWithoutClientId()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string publicRedirect = "http://127.0.0.1:49710/callback";
        ClientRegistrationResponse publicReg = await RegisterClientAsync(
            client,
            "Public Omitted ClientId",
            [publicRedirect],
            OAuthConstants.AuthMethods.None);

        OAuthTokenResponse publicInitialTokens = await ObtainTokenResponseViaAuthorizationCode(
            client,
            publicReg.ClientId,
            clientSecret: null,
            publicRedirect,
            ["list_mailboxes"],
            ["personal"]);

        HttpResponseMessage publicRefresh = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["refresh_token"] = publicInitialTokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.OK, publicRefresh.StatusCode);
        OAuthTokenResponse? publicRefreshed = await publicRefresh.Content.ReadFromJsonAsync<OAuthTokenResponse>();
        Assert.NotNull(publicRefreshed);
        Assert.NotEqual(publicInitialTokens.RefreshToken, publicRefreshed.RefreshToken);

        const string confidentialRedirect = "https://confidential-refresh.example.com/callback";
        ClientRegistrationResponse confidentialReg = await RegisterClientAsync(
            client,
            "Confidential Omitted ClientId",
            [confidentialRedirect],
            OAuthConstants.AuthMethods.ClientSecretPost);

        OAuthTokenResponse confidentialInitialTokens = await ObtainTokenResponseViaAuthorizationCode(
            client,
            confidentialReg.ClientId,
            confidentialReg.ClientSecret,
            confidentialRedirect,
            ["list_mailboxes"],
            ["personal"]);

        HttpResponseMessage confidentialRefreshWithoutClientId = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["refresh_token"] = confidentialInitialTokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.Unauthorized, confidentialRefreshWithoutClientId.StatusCode);
        OAuthErrorResponse? confidentialError =
            await confidentialRefreshWithoutClientId.Content.ReadFromJsonAsync<OAuthErrorResponse>();
        Assert.Equal(OAuthConstants.Errors.InvalidClient, confidentialError?.Error);

        HttpResponseMessage confidentialRefreshWithCreds = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = confidentialReg.ClientId,
                ["client_secret"] = confidentialReg.ClientSecret!,
                ["refresh_token"] = confidentialInitialTokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.OK, confidentialRefreshWithCreds.StatusCode);
    }

    [Fact]
    public async Task RefreshTokenGrant_InvalidTargetDoesNotConsumeRefreshToken()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string redirectUri = "http://127.0.0.1:49720/callback";
        ClientRegistrationResponse reg = await RegisterClientAsync(
            client,
            "Target Validation Client",
            [redirectUri],
            OAuthConstants.AuthMethods.None);

        OAuthTokenResponse initialTokens = await ObtainTokenResponseViaAuthorizationCode(
            client,
            reg.ClientId,
            clientSecret: null,
            redirectUri,
            ["list_mailboxes"],
            ["personal"]);

        HttpResponseMessage invalidTargetResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = reg.ClientId,
                ["refresh_token"] = initialTokens.RefreshToken!,
                ["resource"] = "https://other.example.com/mcp"
            }));
        Assert.Equal(HttpStatusCode.BadRequest, invalidTargetResponse.StatusCode);
        OAuthErrorResponse? targetError = await invalidTargetResponse.Content.ReadFromJsonAsync<OAuthErrorResponse>();
        Assert.Equal(OAuthConstants.Errors.InvalidTarget, targetError?.Error);

        HttpResponseMessage validRefreshResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = reg.ClientId,
                ["refresh_token"] = initialTokens.RefreshToken!,
                ["resource"] = TestResourceUri
            }));
        Assert.Equal(HttpStatusCode.OK, validRefreshResponse.StatusCode);
    }

    [Fact]
    public async Task RefreshToken_PersistsAcrossServerRestart_AndGrantsScopedMcpAccess()
    {
        string tempKeysPath = Path.Combine(Path.GetTempPath(), $"lod-email-mcp-restart-test-{Guid.NewGuid():N}");

        try
        {
            string clientId;
            string refreshToken;

            await using (PersistedKeysWebApplicationFactory firstServer = new(tempKeysPath))
            {
                HttpClient authClient = firstServer.CreateClient(new WebApplicationFactoryClientOptions
                {
                    AllowAutoRedirect = false,
                    HandleCookies = true
                });

                const string redirectUri = "http://127.0.0.1:49730/callback";
                ClientRegistrationResponse reg = await RegisterClientAsync(
                    authClient,
                    "Restart Persistence Client",
                    [redirectUri],
                    OAuthConstants.AuthMethods.None);
                clientId = reg.ClientId;

                OAuthTokenResponse initialTokens = await ObtainTokenResponseViaAuthorizationCode(
                    authClient,
                    clientId,
                    clientSecret: null,
                    redirectUri,
                    ["list_mailboxes"],
                    ["personal"]);
                refreshToken = initialTokens.RefreshToken!;
            }

            await using PersistedKeysWebApplicationFactory restartedServer = new(tempKeysPath);
            HttpClient restartedClient = restartedServer.CreateClient();

            HttpResponseMessage refreshResponse = await restartedClient.PostAsync(
                OAuthConstants.Endpoints.Token,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                    ["client_id"] = clientId,
                    ["refresh_token"] = refreshToken,
                    ["resource"] = TestResourceUri
                }));
            Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);

            OAuthTokenResponse? refreshedTokens = await refreshResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>();
            Assert.NotNull(refreshedTokens);
            Assert.NotEqual(refreshToken, refreshedTokens.RefreshToken);

            await using McpClient mcpClient = await CreateAuthenticatedMcpClient(restartedServer, refreshedTokens.AccessToken);
            IList<McpClientTool> tools = await mcpClient.ListToolsAsync();
            Assert.Equal(["list_mailboxes"], tools.Select(static t => t.Name).ToArray());

            CallToolResult mailboxesResult = await mcpClient.CallToolAsync("list_mailboxes", new Dictionary<string, object?>());
            string mailboxesText = ExtractText(mailboxesResult);
            Assert.Contains("personal", mailboxesText);
            Assert.DoesNotContain("work@example.com", mailboxesText);
        }
        finally
        {
            if (Directory.Exists(tempKeysPath))
            {
                Directory.Delete(tempKeysPath, recursive: true);
            }
        }
    }

    [Fact]
    public async Task OAuthEndpoints_LogRegistrationTokenAndRefreshEvents_WithoutLoggingSecrets()
    {
        ConcurrentQueue<CapturedLog> oauthLogs = new();
        using CategoryCaptureLoggerProvider loggerProvider = new(typeof(OAuthEndpoints).FullName!, oauthLogs);
        using WebApplicationFactory<Program> factory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(loggerProvider)));

        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string redirectUri = "https://logging-check.example.com/callback";
        ClientRegistrationResponse reg = await RegisterClientAsync(
            client,
            "Logging Check Client",
            [redirectUri],
            OAuthConstants.AuthMethods.ClientSecretPost);
        Assert.False(string.IsNullOrEmpty(reg.ClientSecret));

        OAuthTokenResponse initialTokens = await ObtainTokenResponseViaAuthorizationCode(
            client,
            reg.ClientId,
            reg.ClientSecret,
            redirectUri,
            ["list_mailboxes"],
            ["personal"]);

        HttpResponseMessage refreshOk = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = reg.ClientId,
                ["client_secret"] = reg.ClientSecret!,
                ["refresh_token"] = initialTokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.OK, refreshOk.StatusCode);

        HttpResponseMessage refreshFail = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = OAuthConstants.GrantTypes.RefreshToken,
                ["client_id"] = reg.ClientId,
                ["client_secret"] = "wrong-client-secret-value",
                ["refresh_token"] = initialTokens.RefreshToken!
            }));
        Assert.Equal(HttpStatusCode.Unauthorized, refreshFail.StatusCode);

        CapturedLog[] logs = [.. oauthLogs];
        Assert.Contains(logs, log => log.Level == LogLevel.Information && log.Message.Contains(reg.ClientId, StringComparison.Ordinal) && log.Message.Contains("Registered pending OAuth client", StringComparison.Ordinal));
        Assert.Contains(logs, log => log.Level == LogLevel.Information && log.Message.Contains(reg.ClientId, StringComparison.Ordinal) && log.Message.Contains("Issued OAuth tokens via authorization_code", StringComparison.Ordinal));
        Assert.Contains(logs, log => log.Level == LogLevel.Information && log.Message.Contains(reg.ClientId, StringComparison.Ordinal) && log.Message.Contains("Refreshed OAuth tokens", StringComparison.Ordinal));
        Assert.Contains(logs, log => log.Level == LogLevel.Warning && log.Message.Contains(reg.ClientId, StringComparison.Ordinal) && log.Message.Contains("credential validation failed", StringComparison.Ordinal));

        foreach (CapturedLog log in logs)
        {
            Assert.DoesNotContain(reg.ClientSecret!, log.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("wrong-client-secret-value", log.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(initialTokens.RefreshToken!, log.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(initialTokens.AccessToken, log.Message, StringComparison.Ordinal);
        }
    }

    private static void AssertNoCacheHeaders(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.NoCache);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Contains(
            response.Headers.Pragma,
            static value => string.Equals(value.Name, "no-cache", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<ClientRegistrationResponse> RegisterClientAsync(
        HttpClient client,
        string clientName,
        IReadOnlyList<string> redirectUris,
        string authMethod)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            OAuthConstants.Endpoints.Register,
            new
            {
                client_name = clientName,
                redirect_uris = redirectUris,
                token_endpoint_auth_method = authMethod
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        ClientRegistrationResponse? payload = await response.Content.ReadFromJsonAsync<ClientRegistrationResponse>();
        Assert.NotNull(payload);
        return payload;
    }

    private async Task<string> ObtainTokenViaAuthorizationCode(
        HttpClient client,
        string clientId,
        string? clientSecret,
        string redirectUri,
        IReadOnlyList<string> selectedTools,
        IReadOnlyList<string> selectedMailboxes)
    {
        OAuthTokenResponse payload = await ObtainTokenResponseViaAuthorizationCode(
            client,
            clientId,
            clientSecret,
            redirectUri,
            selectedTools,
            selectedMailboxes);
        return payload.AccessToken;
    }

    private static async Task<OAuthTokenResponse> ObtainTokenResponseViaAuthorizationCode(
        HttpClient client,
        string clientId,
        string? clientSecret,
        string redirectUri,
        IReadOnlyList<string> selectedTools,
        IReadOnlyList<string> selectedMailboxes)
    {
        string verifier = $"pkce-verifier-{clientId}-12345678901234567890";
        string code = await ObtainAuthorizationCode(client, clientId, redirectUri, verifier, selectedTools, selectedMailboxes);

        Dictionary<string, string> tokenRequest = new()
        {
            ["grant_type"] = OAuthConstants.GrantTypes.AuthorizationCode,
            ["client_id"] = clientId,
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier,
            ["resource"] = TestResourceUri
        };

        if (!string.IsNullOrEmpty(clientSecret))
        {
            tokenRequest["client_secret"] = clientSecret;
        }

        HttpResponseMessage tokenResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Token,
            new FormUrlEncodedContent(tokenRequest));

        tokenResponse.EnsureSuccessStatusCode();
        OAuthTokenResponse? payload = await tokenResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>();
        Assert.NotNull(payload);
        return payload;
    }

    private static async Task SignInTestUser(
        HttpClient client,
        string email = TestOwnerEmail,
        string? givenName = "Zach")
    {
        Dictionary<string, string> fields = new()
        {
            ["email"] = email
        };

        if (!string.IsNullOrWhiteSpace(givenName))
        {
            fields["given_name"] = givenName;
        }

        HttpResponseMessage response = await client.PostAsync(
            "/test/sign-in",
            new FormUrlEncodedContent(fields));
        response.EnsureSuccessStatusCode();
    }

    private static async Task<string> ObtainAuthorizationCode(
        HttpClient client,
        string clientId,
        string redirectUri,
        string verifier,
        IReadOnlyList<string> selectedTools,
        IReadOnlyList<string> selectedMailboxes)
    {
        await SignInTestUser(client);

        string challenge = ComputeS256Challenge(verifier);
        string authorizeUrl = BuildAuthorizeUrl(clientId, redirectUri, challenge, "test-state");

        HttpResponseMessage consentResponse = await client.GetAsync(authorizeUrl);
        consentResponse.EnsureSuccessStatusCode();
        string html = await consentResponse.Content.ReadAsStringAsync();
        (string fieldName, string tokenValue) = ExtractAntiforgeryInput(html);

        HttpResponseMessage approveResponse = await client.PostAsync(
            OAuthConstants.Endpoints.Authorize,
            BuildConsentForm(
                fieldName,
                tokenValue,
                clientId,
                redirectUri,
                "test-state",
                challenge,
                selectedTools,
                selectedMailboxes));

        Assert.Equal(HttpStatusCode.Redirect, approveResponse.StatusCode);
        return QueryHelpers.ParseQuery(approveResponse.Headers.Location!.Query)["code"].ToString();
    }

    private static string BuildAuthorizeUrl(
        string clientId,
        string redirectUri,
        string codeChallenge,
        string state) =>
        QueryHelpers.AddQueryString(
            OAuthConstants.Endpoints.Authorize,
            new Dictionary<string, string?>
            {
                ["response_type"] = OAuthConstants.ResponseTypeCode,
                ["client_id"] = clientId,
                ["redirect_uri"] = redirectUri,
                ["scope"] = "mcp:tools",
                ["state"] = state,
                ["code_challenge"] = codeChallenge,
                ["code_challenge_method"] = OAuthConstants.PkceMethodS256,
                ["resource"] = TestResourceUri
            });

    private static FormUrlEncodedContent BuildConsentForm(
        string antiforgeryFieldName,
        string antiforgeryToken,
        string clientId,
        string redirectUri,
        string state,
        string codeChallenge,
        IReadOnlyList<string> selectedTools,
        IReadOnlyList<string> selectedMailboxes)
    {
        List<KeyValuePair<string, string>> fields =
        [
            new(antiforgeryFieldName, antiforgeryToken),
            new("ClientId", clientId),
            new("RedirectUri", redirectUri),
            new("ResponseType", OAuthConstants.ResponseTypeCode),
            new("Scope", "mcp:tools"),
            new("State", state),
            new("CodeChallenge", codeChallenge),
            new("CodeChallengeMethod", OAuthConstants.PkceMethodS256),
            new("Resource", TestResourceUri),
            new("Decision", "approve")
        ];

        foreach (string tool in selectedTools)
        {
            fields.Add(new KeyValuePair<string, string>("SelectedTools", tool));
        }

        foreach (string mailbox in selectedMailboxes)
        {
            fields.Add(new KeyValuePair<string, string>("SelectedMailboxes", mailbox));
        }

        return new FormUrlEncodedContent(fields);
    }

    private Task<McpClient> CreateAuthenticatedMcpClient(string accessToken) =>
        CreateAuthenticatedMcpClient(_factory, accessToken);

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

    private static string ExtractText(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(static b => b.Text));

    private static string ComputeS256Challenge(string verifier) =>
        Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static (string FieldName, string TokenValue) ExtractAntiforgeryInput(string html)
    {
        System.Text.RegularExpressions.Match match = AntiforgeryRegex().Match(html);
        Assert.True(match.Success, "Could not find antiforgery hidden input in consent page HTML.");
        return (match.Groups[1].Value, match.Groups[2].Value);
    }

    [GeneratedRegex("resource_metadata=\"([^\"]+)\"")]
    private static partial Regex ResourceMetadataRegex();

    [GeneratedRegex("<input[^>]*name=\"(__RequestVerificationToken[^\"]*)\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryRegex();

    private sealed record class CapturedLog(LogLevel Level, EventId EventId, string Message);

    private sealed class AntiforgeryWarningCaptureLoggerProvider(ConcurrentQueue<CapturedLog> warnings) : ILoggerProvider
    {
        private const string DefaultAntiforgeryCategory = "Microsoft.AspNetCore.Antiforgery.DefaultAntiforgery";

        public ILogger CreateLogger(string categoryName) =>
            string.Equals(categoryName, DefaultAntiforgeryCategory, StringComparison.Ordinal)
                ? new WarningCaptureLogger(warnings)
                : NullLogger.Instance;

        public void Dispose()
        {
        }

        private sealed class WarningCaptureLogger(ConcurrentQueue<CapturedLog> warnings) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    warnings.Enqueue(new CapturedLog(logLevel, eventId, formatter(state, exception)));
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
                    if (context.Request.Path.Equals("/test/sign-in", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!HttpMethods.IsPost(context.Request.Method))
                        {
                            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                            return;
                        }

                        IFormCollection form = await context.Request.ReadFormAsync();
                        string email = form["email"].FirstOrDefault() ?? string.Empty;
                        string? givenName = form["given_name"].FirstOrDefault();

                        List<Claim> claims = [new Claim(ClaimTypes.Email, email)];
                        if (!string.IsNullOrWhiteSpace(givenName))
                        {
                            claims.Add(new Claim(ClaimTypes.GivenName, givenName));
                        }

                        ClaimsIdentity identity = new(claims, CookieAuthenticationDefaults.AuthenticationScheme);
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

    private static Dictionary<string, string?> CreateBaseTestSettings(string? keysPath = null)
    {
        Dictionary<string, string?> values = new()
        {
            ["AzureKeyVault:VaultUri"] = string.Empty,
            ["KeyVault:VaultUri"] = string.Empty,
            ["MicrosoftAuth:ClientId"] = TestMicrosoftClientId,
            ["MicrosoftAuth:ClientSecret"] = TestMicrosoftClientSecret,
            ["MicrosoftAuth:Tenant"] = "consumers",
            ["MicrosoftAuth:AllowedUsers:0"] = TestOwnerEmail,
            ["MicrosoftAuth:AllowedUsers:1"] = TestPartnerEmail,
            ["OAuth:Issuer"] = TestIssuer,
            ["OAuth:ResourceUri"] = TestResourceUri,
            ["OAuth:Scope"] = "mcp:tools",
            ["OAuth:RegistrationRateLimitPermits"] = "100",
            ["OAuth:AuthorizeRateLimitPermits"] = "100",
            ["Mailboxes:0:Id"] = "personal",
            ["Mailboxes:0:DisplayName"] = "Personal Email",
            ["Mailboxes:0:EmailAddress"] = "personal@example.com",
            ["Mailboxes:0:ImapHost"] = "imap.example.com",
            ["Mailboxes:0:ImapPort"] = "993",
            ["Mailboxes:0:ImapUseSsl"] = "true",
            ["Mailboxes:0:SmtpHost"] = "smtp.example.com",
            ["Mailboxes:0:SmtpPort"] = "587",
            ["Mailboxes:0:SmtpUseSsl"] = "true",
            ["Mailboxes:0:IsActive"] = "true",
            ["Mailboxes:1:Id"] = "work",
            ["Mailboxes:1:DisplayName"] = "Work Email",
            ["Mailboxes:1:EmailAddress"] = "work@example.com",
            ["Mailboxes:1:ImapHost"] = "imap.example.com",
            ["Mailboxes:1:ImapPort"] = "993",
            ["Mailboxes:1:ImapUseSsl"] = "true",
            ["Mailboxes:1:SmtpHost"] = "smtp.example.com",
            ["Mailboxes:1:SmtpPort"] = "587",
            ["Mailboxes:1:SmtpUseSsl"] = "true",
            ["Mailboxes:1:IsActive"] = "true",
            ["Passwords:personal"] = "super-secret-password",
            ["Passwords:work"] = "super-secret-password"
        };

        if (keysPath is not null)
        {
            values["DataProtection:KeysPath"] = keysPath;
        }

        return values;
    }

    public sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration(static (_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(CreateBaseTestSettings());
            });
            builder.ConfigureServices(static services =>
            {
                services.AddSingleton<IStartupFilter, TestSignInStartupFilter>();
            });
        }
    }

    private sealed class StrictRateLimitWebApplicationFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration(static (_, configBuilder) =>
            {
                Dictionary<string, string?> settings = CreateBaseTestSettings();
                settings["OAuth:RegistrationRateLimitPermits"] = "2";
                settings["OAuth:RegistrationRateLimitWindowMinutes"] = "15";
                settings["OAuth:AuthorizeRateLimitPermits"] = "2";
                settings["OAuth:AuthorizeRateLimitWindowMinutes"] = "15";
                configBuilder.AddInMemoryCollection(settings);
            });
            builder.ConfigureServices(static services =>
            {
                services.AddSingleton<IStartupFilter, TestSignInStartupFilter>();
            });
        }
    }

    private sealed class CategoryCaptureLoggerProvider(
        string categoryName,
        ConcurrentQueue<CapturedLog> capturedLogs,
        LogLevel minLevel = LogLevel.Information) : ILoggerProvider
    {
        public ILogger CreateLogger(string category) =>
            string.Equals(category, categoryName, StringComparison.Ordinal)
                ? new CaptureLogger(capturedLogs, minLevel)
                : NullLogger.Instance;

        public void Dispose()
        {
        }

        private sealed class CaptureLogger(ConcurrentQueue<CapturedLog> capturedLogs, LogLevel minLevel) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= minLevel;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    capturedLogs.Enqueue(new CapturedLog(logLevel, eventId, formatter(state, exception)));
                }
            }
        }
    }

    private sealed class PersistedKeysWebApplicationFactory(string keysPath) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(CreateBaseTestSettings(keysPath));
            });
            builder.ConfigureServices(static services =>
            {
                services.AddSingleton<IStartupFilter, TestSignInStartupFilter>();
            });
        }
    }

    private sealed class UnconfiguredMicrosoftAuthWebApplicationFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration(static (_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AzureKeyVault:VaultUri"] = string.Empty,
                    ["KeyVault:VaultUri"] = string.Empty,
                    ["MicrosoftAuth:ClientId"] = string.Empty,
                    ["MicrosoftAuth:ClientSecret"] = string.Empty,
                    ["OAuth:Issuer"] = TestIssuer,
                    ["OAuth:ResourceUri"] = TestResourceUri
                });
            });
        }
    }
}
