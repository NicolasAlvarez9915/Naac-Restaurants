using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Tenancy;

/// <summary>
/// Resolves the tenant for routes with an <c>organizationId</c> parameter. Every organizational
/// route must use that name; otherwise RLS keeps the tenant tables empty for the request.
/// </summary>
public sealed class TenantContextMiddleware(RequestDelegate next)
{
    private const string OrganizationRouteKey = "organizationId";

    public async Task InvokeAsync(
        HttpContext context,
        TenantContext tenantContext,
        PermissionResolver permissionResolver)
    {
        // Anonymous requests keep an empty context and are rejected later by authorization.
        if (context.User.Identity?.IsAuthenticated == true
            && Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            tenantContext.SetUser(userId);

            if (context.GetRouteValue(OrganizationRouteKey) is { } routeValue)
            {
                if (!Guid.TryParse(routeValue.ToString(), out var organizationId))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                var isPlatformAdmin = await permissionResolver.IsPlatformAdminAsync(
                    context.User,
                    context.RequestAborted);
                var hasTenantAccess = isPlatformAdmin
                    ? await HasActiveOrganizationAsync(context, organizationId)
                    : await HasActiveMembershipAsync(context, userId, organizationId);
                if (!hasTenantAccess)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                tenantContext.SetValidatedOrganization(organizationId);
            }
        }

        await next(context);
    }

    // Runs without an organization, when RLS only exposes the user's own memberships.
    private static Task<bool> HasActiveMembershipAsync(
        HttpContext context,
        Guid userId,
        Guid organizationId) =>
        context.RequestServices.GetRequiredService<NaacDbContext>()
            .OrganizationMemberships
            .AsNoTracking()
            .AnyAsync(
                membership => membership.UserId == userId
                    && membership.OrganizationId == organizationId
                    && membership.Status == OrganizationMembershipStatus.Active
                    && membership.User.Status == NaacUserStatus.Active
                    && membership.Organization.Status == OrganizationStatus.Active,
                context.RequestAborted);

    private static Task<bool> HasActiveOrganizationAsync(
        HttpContext context,
        Guid organizationId) =>
        context.RequestServices.GetRequiredService<NaacDbContext>()
            .Organizations
            .AsNoTracking()
            .AnyAsync(
                organization => organization.OrganizationId == organizationId
                    && organization.Status == OrganizationStatus.Active,
                context.RequestAborted);
}
