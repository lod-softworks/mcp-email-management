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

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapRazorPages();
app.MapOAuthEndpoints();
app.MapMcp("/mcp").RequireAuthorization();
app.MapHealthChecks("/health").AllowAnonymous();

app.MapGet(MicrosoftAuthConstants.LoginPath, (string? returnUrl, IOptionsMonitor<MicrosoftAuthOptions> authOptions) =>
    {
        if (!authOptions.CurrentValue.IsConfigured)
        {
            return Results.Redirect(MicrosoftAuthConstants.AccessDeniedPath);
        }

        string safeReturnUrl = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
        return Results.Challenge(
            new AuthenticationProperties { RedirectUri = safeReturnUrl },
            [MicrosoftAccountDefaults.AuthenticationScheme]);
    })
    .AllowAnonymous();

app.MapPost(MicrosoftAuthConstants.LogoutPath, async (HttpContext httpContext) =>
    {
        await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.Redirect("/");
    })
    .AllowAnonymous();

await app.RunAsync();

static bool IsSafeLocalReturnUrl(string? url) =>
    !string.IsNullOrWhiteSpace(url)
    && url.StartsWith('/')
    && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
