using Microsoft.AspNetCore.Authorization;

namespace Naac.Api.Authorization;

public sealed class PermissionAuthorizationHandler(PermissionResolver permissionResolver)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        var isAuthorized = context.Resource switch
        {
            OrganizationPermissionContext organizationContext =>
                await permissionResolver.HasOrganizationPermissionAsync(
                    context.User,
                    requirement.PermissionKey,
                    organizationContext),
            PlatformPermissionContext =>
                await permissionResolver.HasPlatformPermissionAsync(
                    context.User,
                    requirement.PermissionKey),
            _ => false
        };

        if (isAuthorized)
        {
            context.Succeed(requirement);
        }
    }
}
