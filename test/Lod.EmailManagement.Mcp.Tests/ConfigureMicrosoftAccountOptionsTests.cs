using System.Security.Claims;
using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.MicrosoftAccount;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class ConfigureMicrosoftAccountOptionsTests
{
    [Fact]
    public void Configure_ConfiguresIdentityOnlyOptionsAndHardenedCorrelationCookie()
    {
        MicrosoftAuthOptions authConfig = new()
        {
            ClientId = "ms-client",
            ClientSecret = "ms-secret",
            Tenant = "consumers",
            AllowedUsers = ["owner@outlook.com", "partner@live.com"],
            Scopes = ["User.Read"]
        };

        ConfigureMicrosoftAccountOptions configurator = new(
            new TestOptionsMonitor<MicrosoftAuthOptions>(authConfig));

        MicrosoftAccountOptions target = new();
        configurator.Configure(MicrosoftAccountDefaults.AuthenticationScheme, target);

        Assert.False(target.SaveTokens);
        Assert.Contains("User.Read", target.Scope, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("offline_access", target.Scope, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize", target.AuthorizationEndpoint);
        Assert.Equal("https://login.microsoftonline.com/consumers/oauth2/v2.0/token", target.TokenEndpoint);
        Assert.Equal(SameSiteMode.Lax, target.CorrelationCookie.SameSite);
        Assert.Equal(CookieSecurePolicy.SameAsRequest, target.CorrelationCookie.SecurePolicy);
        Assert.True(target.CorrelationCookie.HttpOnly);
        Assert.True(target.CorrelationCookie.IsEssential);
    }

    [Fact]
    public async Task OnTicketReceived_RedirectsUnauthorizedUsersToAccessDeniedAndAllowsWhitelistedUsers()
    {
        MicrosoftAuthOptions authConfig = new()
        {
            ClientId = "ms-client",
            ClientSecret = "ms-secret",
            Tenant = "consumers",
            AllowedUsers = ["owner@outlook.com", "partner@live.com"]
        };

        ConfigureMicrosoftAccountOptions configurator = new(
            new TestOptionsMonitor<MicrosoftAuthOptions>(authConfig));

        MicrosoftAccountOptions accountOptions = new();
        configurator.Configure(MicrosoftAccountDefaults.AuthenticationScheme, accountOptions);

        ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(new MicrosoftUserWhitelistAuthorizer(new TestOptionsMonitor<MicrosoftAuthOptions>(authConfig)))
            .BuildServiceProvider();

        AuthenticationScheme scheme = new(
            MicrosoftAccountDefaults.AuthenticationScheme,
            MicrosoftAccountDefaults.DisplayName,
            typeof(MicrosoftAccountHandler));

        DefaultHttpContext intruderHttpContext = new() { RequestServices = services };
        ClaimsPrincipal intruderPrincipal = new(new ClaimsIdentity(
            [new Claim(ClaimTypes.Email, "intruder@outlook.com")],
            CookieAuthenticationDefaults.AuthenticationScheme));
        AuthenticationTicket intruderTicket = new(
            intruderPrincipal,
            new AuthenticationProperties(),
            MicrosoftAccountDefaults.AuthenticationScheme);
        TicketReceivedContext intruderContext = new(intruderHttpContext, scheme, accountOptions, intruderTicket);

        await accountOptions.Events.OnTicketReceived(intruderContext);
        Assert.True(intruderContext.Result.Handled);
        Assert.Equal(MicrosoftAuthConstants.AccessDeniedPath, intruderHttpContext.Response.Headers.Location.ToString());

        DefaultHttpContext partnerHttpContext = new() { RequestServices = services };
        ClaimsPrincipal partnerPrincipal = new(new ClaimsIdentity(
            [new Claim(ClaimTypes.Email, "partner@live.com")],
            CookieAuthenticationDefaults.AuthenticationScheme));
        AuthenticationTicket partnerTicket = new(
            partnerPrincipal,
            new AuthenticationProperties(),
            MicrosoftAccountDefaults.AuthenticationScheme);
        TicketReceivedContext partnerContext = new(partnerHttpContext, scheme, accountOptions, partnerTicket);

        await accountOptions.Events.OnTicketReceived(partnerContext);
        Assert.False(partnerContext.Result?.Handled ?? false);
    }

    [Fact]
    public async Task OnRemoteFailure_HandlesFailureAndRedirectsHome()
    {
        MicrosoftAuthOptions authConfig = new()
        {
            ClientId = "ms-client",
            ClientSecret = "ms-secret",
            Tenant = "consumers",
            AllowedUsers = ["owner@outlook.com"]
        };

        ConfigureMicrosoftAccountOptions configurator = new(
            new TestOptionsMonitor<MicrosoftAuthOptions>(authConfig));

        MicrosoftAccountOptions accountOptions = new();
        configurator.Configure(MicrosoftAccountDefaults.AuthenticationScheme, accountOptions);

        ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .BuildServiceProvider();

        DefaultHttpContext httpContext = new() { RequestServices = services };
        AuthenticationScheme scheme = new(
            MicrosoftAccountDefaults.AuthenticationScheme,
            MicrosoftAccountDefaults.DisplayName,
            typeof(MicrosoftAccountHandler));

        RemoteFailureContext failureContext = new(
            httpContext,
            scheme,
            accountOptions,
            new AuthenticationFailureException("Correlation failed."));

        await accountOptions.Events.OnRemoteFailure(failureContext);

        Assert.True(failureContext.Result.Handled);
        Assert.Equal("/", httpContext.Response.Headers.Location.ToString());
    }
}
