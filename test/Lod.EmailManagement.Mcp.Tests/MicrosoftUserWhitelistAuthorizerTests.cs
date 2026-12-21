using System.Security.Claims;
using Lod.EmailManagement.Mcp.Configuration;
using Lod.EmailManagement.Mcp.OAuth;
using Microsoft.AspNetCore.Authorization;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class MicrosoftUserWhitelistAuthorizerTests
{
    [Fact]
    public void IsPrincipalAuthorized_DeniesWhenAllowedUsersIsEmptyOrWhitespace()
    {
        MicrosoftUserWhitelistAuthorizer emptyAuthorizer = CreateAuthorizer([]);
        MicrosoftUserWhitelistAuthorizer whitespaceAuthorizer = CreateAuthorizer(["", "   "]);
        ClaimsPrincipal user = CreateAuthenticatedPrincipal(ClaimTypes.Email, "user@outlook.com");

        Assert.False(emptyAuthorizer.IsPrincipalAuthorized(user));
        Assert.False(whitespaceAuthorizer.IsPrincipalAuthorized(user));
    }

    [Fact]
    public void IsPrincipalAuthorized_MatchesMultipleUsersCaseInsensitiveAndTrimmedAcrossSupportedClaims()
    {
        MicrosoftUserWhitelistAuthorizer authorizer = CreateAuthorizer(["  Owner@Outlook.com  ", "partner@live.com"]);

        Assert.True(authorizer.IsPrincipalAuthorized(CreateAuthenticatedPrincipal(ClaimTypes.Email, "owner@outlook.com")));
        Assert.True(authorizer.IsPrincipalAuthorized(CreateAuthenticatedPrincipal("email", "PARTNER@LIVE.COM")));
        Assert.True(authorizer.IsPrincipalAuthorized(CreateAuthenticatedPrincipal("preferred_username", "  owner@outlook.com")));
        Assert.True(authorizer.IsPrincipalAuthorized(CreateAuthenticatedPrincipal(ClaimTypes.Upn, "OWNER@OUTLOOK.COM")));
    }

    [Fact]
    public void IsPrincipalAuthorized_DeniesNonWhitelistedOrUnauthenticatedUsers()
    {
        MicrosoftUserWhitelistAuthorizer authorizer = CreateAuthorizer(["owner@outlook.com", "partner@live.com"]);

        Assert.False(authorizer.IsPrincipalAuthorized(CreateAuthenticatedPrincipal(ClaimTypes.Email, "intruder@outlook.com")));
        Assert.False(authorizer.IsPrincipalAuthorized(null));

        ClaimsIdentity unauthenticatedIdentity = new([new Claim(ClaimTypes.Email, "owner@outlook.com")]);
        Assert.False(authorizer.IsPrincipalAuthorized(new ClaimsPrincipal(unauthenticatedIdentity)));
    }

    [Fact]
    public void GetUserFirstName_PrefersGivenNameThenFullNameThenEmailPrefix()
    {
        Assert.Null(MicrosoftUserWhitelistAuthorizer.GetUserFirstName(null));

        ClaimsPrincipal givenNamePrincipal = new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.GivenName, "  Zach  "),
            new Claim(ClaimTypes.Name, "Zach Cutler"),
            new Claim(ClaimTypes.Email, "zach@live.com")
        ], "Cookies"));
        Assert.Equal("Zach", MicrosoftUserWhitelistAuthorizer.GetUserFirstName(givenNamePrincipal));

        ClaimsPrincipal shortGivenNamePrincipal = CreateAuthenticatedPrincipal("given_name", "Alice");
        Assert.Equal("Alice", MicrosoftUserWhitelistAuthorizer.GetUserFirstName(shortGivenNamePrincipal));

        ClaimsPrincipal fullNamePrincipal = new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "  Zachary Cutler "),
            new Claim(ClaimTypes.Email, "zachary@live.com")
        ], "Cookies"));
        Assert.Equal("Zachary", MicrosoftUserWhitelistAuthorizer.GetUserFirstName(fullNamePrincipal));

        ClaimsPrincipal emailOnlyPrincipal = CreateAuthenticatedPrincipal(ClaimTypes.Email, "zacharytcutler@live.com");
        Assert.Equal("zacharytcutler", MicrosoftUserWhitelistAuthorizer.GetUserFirstName(emailOnlyPrincipal));
    }

    [Fact]
    public async Task AllowedMicrosoftUserHandler_SucceedsOnlyForAuthorizedPrincipals()
    {
        MicrosoftUserWhitelistAuthorizer authorizer = CreateAuthorizer(["owner@outlook.com", "partner@live.com"]);
        AllowedMicrosoftUserHandler handler = new(authorizer);
        AllowedMicrosoftUserRequirement requirement = new();

        ClaimsPrincipal allowedPrincipal = CreateAuthenticatedPrincipal(ClaimTypes.Email, "partner@live.com");
        AuthorizationHandlerContext allowedContext = new([requirement], allowedPrincipal, resource: null);
        await handler.HandleAsync(allowedContext);
        Assert.True(allowedContext.HasSucceeded);

        ClaimsPrincipal deniedPrincipal = CreateAuthenticatedPrincipal(ClaimTypes.Email, "intruder@outlook.com");
        AuthorizationHandlerContext deniedContext = new([requirement], deniedPrincipal, resource: null);
        await handler.HandleAsync(deniedContext);
        Assert.False(deniedContext.HasSucceeded);
    }

    private static MicrosoftUserWhitelistAuthorizer CreateAuthorizer(List<string> allowedUsers)
    {
        TestOptionsMonitor<MicrosoftAuthOptions> options = new(new MicrosoftAuthOptions
        {
            ClientId = "client-id",
            ClientSecret = "client-secret",
            Tenant = "consumers",
            AllowedUsers = allowedUsers
        });
        return new MicrosoftUserWhitelistAuthorizer(options);
    }

    private static ClaimsPrincipal CreateAuthenticatedPrincipal(string claimType, string email)
    {
        ClaimsIdentity identity = new([new Claim(claimType, email)], "Cookies");
        return new ClaimsPrincipal(identity);
    }
}
