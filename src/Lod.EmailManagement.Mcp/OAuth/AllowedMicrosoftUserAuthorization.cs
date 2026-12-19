using Microsoft.AspNetCore.Authorization;

namespace Lod.EmailManagement.Mcp.OAuth;

/// <summary>
/// Authorization requirement verifying the signed-in Microsoft account matches <see cref="Configuration.MicrosoftAuthOptions.AllowedUsers"/>.
/// </summary>
public sealed class AllowedMicrosoftUserRequirement : IAuthorizationRequirement;

/// <summary>
/// Evaluates <see cref="AllowedMicrosoftUserRequirement"/> via <see cref="MicrosoftUserWhitelistAuthorizer"/>.
/// </summary>
public sealed class AllowedMicrosoftUserHandler(MicrosoftUserWhitelistAuthorizer authorizer)
    : AuthorizationHandler<AllowedMicrosoftUserRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AllowedMicrosoftUserRequirement requirement)
    {
        if (authorizer.IsPrincipalAuthorized(context.User))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
