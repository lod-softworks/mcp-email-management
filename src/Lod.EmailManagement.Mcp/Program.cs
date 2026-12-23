using Lod.EmailManagement.Mcp.Audit;
using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.Mcp;
using Lod.EmailManagement.Mcp.OAuth;
using Lod.EmailManagement.Mcp.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.MicrosoftAccount;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Configuration.AddAzureKeyVault();
builder.Services.AddConfiguredDataProtection(builder.Configuration, "lod-email-management-mcp");
builder.Services.AddConfiguredForwardedHeaders(builder.Configuration);
builder.Services.AddConfiguredHttpLogging(builder.Configuration);
builder.Services.AddConfiguredAuditLogging(builder.Configuration);
builder.Services.AddConfiguredOAuthRateLimiting(builder.Configuration);

builder.Services.AddOptions<OAuthServerOptions>()
    .Bind(builder.Configuration.GetSection(OAuthServerOptions.SectionName))
    .ValidateOnStart();

builder.Services.Configure<MicrosoftAuthOptions>(
    builder.Configuration.GetSection(MicrosoftAuthOptions.SectionName));

builder.Services.AddSingleton<IValidateOptions<OAuthServerOptions>, OAuthServerOptionsValidator>();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddAntiforgery();
builder.Services.AddHealthChecks();
builder.Services.AddRazorPages();

builder.Services.AddSingleton<IOAuthStore, DataProtectionOAuthStore>();
builder.Services.AddSingleton<IOAuthClientStore, DataProtectionOAuthClientStore>();
builder.Services.AddSingleton<IOAuthSigningKeyProvider, DataProtectionOAuthSigningKeyProvider>();
builder.Services.AddSingleton<OAuthClientValidator>();
builder.Services.AddSingleton<OAuthTokenService>();
builder.Services.AddSingleton<MicrosoftUserWhitelistAuthorizer>();
builder.Services.AddSingleton<IAuthorizationHandler, AllowedMicrosoftUserHandler>();
builder.Services.AddSingleton<IMcpToolCatalog, McpToolCatalog>();
builder.Services.AddSingleton<IMailboxCatalog, ConfigurationMailboxCatalog>();
builder.Services.AddSingleton<IToolAccessPolicy, RegisteredClientToolAccessPolicy>();
builder.Services.AddSingleton<IMailboxAccessPolicy, RegisteredClientMailboxAccessPolicy>();
builder.Services.AddSingleton<ToolAuthorizationFilter>();

builder.Services.AddSingleton<IConfigureOptions<JwtBearerOptions>, ConfigureJwtBearerOptions>();
builder.Services.AddSingleton<IConfigureOptions<McpAuthenticationOptions>, ConfigureMcpAuthenticationOptions>();
builder.Services.AddSingleton<IConfigureOptions<AuthenticationOptions>, ConfigureMicrosoftAuthenticationScheme>();
builder.Services.AddSingleton<IConfigureOptions<MicrosoftAccountOptions>, ConfigureMicrosoftAccountOptions>();
builder.Services.TryAddEnumerable(
    ServiceDescriptor.Singleton<IPostConfigureOptions<MicrosoftAccountOptions>, OAuthPostConfigureOptions<MicrosoftAccountOptions, MicrosoftAccountHandler>>());
builder.Services.AddTransient<MicrosoftAccountHandler>();

builder.Services.AddSingleton<IImapClientFactory, ImapClientFactory>();
builder.Services.AddSingleton<ISmtpClientFactory, SmtpClientFactory>();
builder.Services.AddScoped<IMailboxService, ImapMailboxService>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme;
    })
    .AddJwtBearer()
    .AddMcp()
    .AddCookie(options =>
    {
        options.LoginPath = MicrosoftAuthConstants.LoginPath;
        options.LogoutPath = MicrosoftAuthConstants.LogoutPath;
        options.AccessDeniedPath = MicrosoftAuthConstants.AccessDeniedPath;
        options.Cookie.Name = MicrosoftAuthConstants.CookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(MicrosoftAuthConstants.OwnerPolicy, policy =>
    {
        policy.AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.Requirements.Add(new AllowedMicrosoftUserRequirement());
    });

builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithTools<EmailMcpTools>()
    .WithRequestFilters(filters =>
    {
        filters.AddListToolsFilter(next =>
            async (RequestContext<ListToolsRequestParams> context, CancellationToken cancellationToken) =>
            {
                ToolAuthorizationFilter filter = context.Services?.GetRequiredService<ToolAuthorizationFilter>()
                    ?? throw new InvalidOperationException("ToolAuthorizationFilter is not registered.");
                return await filter.FilterListTools(context, next, cancellationToken);
            });

        filters.AddCallToolFilter(next =>
            async (RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken) =>
            {
                ToolAuthorizationFilter filter = context.Services?.GetRequiredService<ToolAuthorizationFilter>()
                    ?? throw new InvalidOperationException("ToolAuthorizationFilter is not registered.");
                return await filter.Execute(context, next, cancellationToken);
            });
    });

WebApplication app = builder.Build();

await app.InitializeAuditDatabase();

OAuthServerOptions startupOAuth = app.Services.GetRequiredService<IOptionsMonitor<OAuthServerOptions>>().CurrentValue;
HttpLoggingSettings startupHttpLogging = app.Services.GetRequiredService<IOptionsMonitor<HttpLoggingSettings>>().CurrentValue;
AuditLoggingOptions startupAuditLogging = app.Services.GetRequiredService<IOptionsMonitor<AuditLoggingOptions>>().CurrentValue;
IMailboxCatalog startupMailboxCatalog = app.Services.GetRequiredService<IMailboxCatalog>();

app.Logger.LogInformation(
    "Starting Email Management MCP (Environment={Environment}, Issuer={Issuer}, ResourceUri={ResourceUri}, MailboxCount={MailboxCount}, HttpLoggingEnabled={HttpLoggingEnabled}, AuditLoggingEnabled={AuditLoggingEnabled}).",
    app.Environment.EnvironmentName,
    startupOAuth.Issuer,
    startupOAuth.ResourceUri,
    startupMailboxCatalog.GetMailboxes().Count,
    startupHttpLogging.Enabled,
    startupAuditLogging.Enabled);

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

if (startupHttpLogging.Enabled)
{
    app.UseHttpLogging();
}

app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<UiAuditLoggingMiddleware>();
app.UseAntiforgery();

app.MapRazorPages();
app.MapOAuthEndpoints();
app.MapMcp("/mcp").RequireAuthorization();
app.MapHealthChecks("/health").AllowAnonymous();

app.MapGet(MicrosoftAuthConstants.LoginPath, async (
        HttpContext httpContext,
        string? returnUrl,
        IOptionsMonitor<MicrosoftAuthOptions> authOptions,
        IAuditLogService auditLogService,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory) =>
    {
        ILogger logger = loggerFactory.CreateLogger("MicrosoftAuth");
        if (!authOptions.CurrentValue.IsConfigured)
        {
            logger.LogWarning("Microsoft login requested while MicrosoftAuth is not configured.");
            await auditLogService.RecordUiAccess(
                new UiAuditLogEntry
                {
                    TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                    Action = AuditConstants.UiActions.LoginDenied,
                    Path = httpContext.Request.Path.Value ?? MicrosoftAuthConstants.LoginPath,
                    HttpMethod = httpContext.Request.Method,
                    StatusCode = StatusCodes.Status302Found,
                    Outcome = AuditConstants.Outcomes.Denied,
                    Detail = "MicrosoftAuth is not configured.",
                    RemoteIp = httpContext.Connection.RemoteIpAddress?.ToString()
                },
                httpContext.RequestAborted);
            return Results.Redirect(MicrosoftAuthConstants.AccessDeniedPath);
        }

        string safeReturnUrl = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
        logger.LogInformation("Initiating Microsoft OAuth login challenge (ReturnUrl={ReturnUrl}).", safeReturnUrl);
        await auditLogService.RecordUiAccess(
            new UiAuditLogEntry
            {
                TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                Action = AuditConstants.UiActions.LoginInitiated,
                Path = httpContext.Request.Path.Value ?? MicrosoftAuthConstants.LoginPath,
                HttpMethod = httpContext.Request.Method,
                StatusCode = StatusCodes.Status302Found,
                Outcome = AuditConstants.Outcomes.Redirect,
                Detail = $"Challenged Microsoft OAuth (returnUrl: {safeReturnUrl}).",
                RemoteIp = httpContext.Connection.RemoteIpAddress?.ToString()
            },
            httpContext.RequestAborted);

        return Results.Challenge(
            new MicrosoftChallengeProperties
            {
                RedirectUri = safeReturnUrl,
                Prompt = MicrosoftAuthConstants.SelectAccountPrompt
            },
            [MicrosoftAccountDefaults.AuthenticationScheme]);
    })
    .AllowAnonymous();

app.MapPost(MicrosoftAuthConstants.LogoutPath, async (
        HttpContext httpContext,
        IAuditLogService auditLogService,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory) =>
    {
        ILogger logger = loggerFactory.CreateLogger("MicrosoftAuth");
        ClaimsPrincipal? principal = await MicrosoftUserWhitelistAuthorizer.ResolveOwnerPrincipal(httpContext);
        string? email = MicrosoftUserWhitelistAuthorizer.GetUserEmail(principal);

        await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        logger.LogInformation("Signed out Microsoft auth session for '{Email}'.", email ?? "<unknown>");

        await auditLogService.RecordUiAccess(
            new UiAuditLogEntry
            {
                TimestampUtc = timeProvider.GetUtcNow().UtcDateTime,
                UserEmail = email,
                Action = AuditConstants.UiActions.Logout,
                Path = httpContext.Request.Path.Value ?? MicrosoftAuthConstants.LogoutPath,
                HttpMethod = httpContext.Request.Method,
                StatusCode = StatusCodes.Status302Found,
                Outcome = AuditConstants.Outcomes.Allowed,
                Detail = "Signed out console session.",
                RemoteIp = httpContext.Connection.RemoteIpAddress?.ToString()
            },
            httpContext.RequestAborted);

        return Results.Redirect("/");
    })
    .AllowAnonymous();

await app.RunAsync();

static bool IsSafeLocalReturnUrl(string? url) =>
    !string.IsNullOrWhiteSpace(url)
    && url.StartsWith('/')
    && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
