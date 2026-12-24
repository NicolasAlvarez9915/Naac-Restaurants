using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence;
using Naac.Persistence.Entities;

namespace Naac.Api.Authorization;

public sealed class PermissionResolver(NaacDbContext dbContext)
{
    private const byte PlatformScope = 1;
    private static readonly Regex PermissionKeyPattern = new(
        "^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public async Task<bool> HasOrganizationPermissionAsync(
        ClaimsPrincipal principal,
        string permissionKey,
        OrganizationPermissionContext authorizationContext,
        CancellationToken cancellationToken = default)
    {
        if (!IsLiteralPermissionKey(permissionKey))
        {
            return false;
        }

        var userId = await GetActiveUserIdAsync(principal, cancellationToken);
        if (userId is null)
        {
            return false;
        }

        var membershipId = await GetActiveMembershipIdAsync(
            userId.Value,
            authorizationContext.OrganizationId,
            cancellationToken);
        if (membershipId is null)
        {
            return false;
        }

        var requestedResource = authorizationContext.Resource;
        Guid? restaurantId = null;
        Guid? branchId = null;
        var requestedScope = MembershipRoleScopeType.Organization;

        switch (requestedResource)
        {
            case null:
                break;
            case OrganizationAuthorizationResource organizationResource:
                if (organizationResource.OrganizationId != authorizationContext.OrganizationId)
                {
                    return false;
                }
                break;
            case RestaurantAuthorizationResource restaurantResource:
                restaurantId = restaurantResource.RestaurantId;
                requestedScope = MembershipRoleScopeType.Restaurant;
                if (!await dbContext.Restaurants.AsNoTracking().AnyAsync(
                        restaurant => restaurant.RestaurantId == restaurantId
                            && restaurant.OrganizationId == authorizationContext.OrganizationId,
                        cancellationToken))
                {
                    return false;
                }
                break;
            case BranchAuthorizationResource branchResource:
                branchId = branchResource.BranchId;
                requestedScope = MembershipRoleScopeType.Branch;
                var branchRestaurantId = await dbContext.Branches.AsNoTracking()
                    .Where(branch => branch.BranchId == branchId
                        && branch.OrganizationId == authorizationContext.OrganizationId)
                    .Select(branch => (Guid?)branch.RestaurantId)
                    .SingleOrDefaultAsync(cancellationToken);
                if (branchRestaurantId is null)
                {
                    return false;
                }
                restaurantId = branchRestaurantId;
                break;
            default:
                return false;
        }

        var assignments = dbContext.MembershipRoleAssignments
            .AsNoTracking()
            .Where(assignment =>
                assignment.MembershipId == membershipId.Value
                && assignment.OrganizationId == authorizationContext.OrganizationId
                && (assignment.Role.AllowedScopeMask & (byte)assignment.ScopeType)
                    == (byte)assignment.ScopeType
                && assignment.Role.Permissions.Any(
                    grant => grant.PermissionKey == permissionKey));

        assignments = requestedScope switch
        {
            MembershipRoleScopeType.Organization => assignments.Where(
                assignment => assignment.ScopeType == MembershipRoleScopeType.Organization),
            MembershipRoleScopeType.Restaurant => assignments.Where(
                assignment => assignment.ScopeType == MembershipRoleScopeType.Organization
                    || (assignment.ScopeType == MembershipRoleScopeType.Restaurant
                        && assignment.RestaurantId == restaurantId)),
            MembershipRoleScopeType.Branch => assignments.Where(
                assignment => assignment.ScopeType == MembershipRoleScopeType.Organization
                    || (assignment.ScopeType == MembershipRoleScopeType.Restaurant
                        && assignment.RestaurantId == restaurantId)
                    || (assignment.ScopeType == MembershipRoleScopeType.Branch
                        && assignment.BranchId == branchId)),
            _ => assignments.Where(_ => false)
        };

        return await assignments.AnyAsync(cancellationToken);
    }

    public async Task<bool> HasPlatformPermissionAsync(
        ClaimsPrincipal principal,
        string permissionKey,
        CancellationToken cancellationToken = default)
    {
        if (!IsLiteralPermissionKey(permissionKey))
        {
            return false;
        }

        var userId = await GetActiveUserIdAsync(principal, cancellationToken);
        if (userId is null)
        {
            return false;
        }

        return await dbContext.UserPlatformRoleTemplateAssignments
            .AsNoTracking()
            .Where(assignment => assignment.UserId == userId.Value)
            .AnyAsync(
                assignment =>
                    (assignment.RoleTemplate.AllowedScopeMask & PlatformScope) == PlatformScope
                    && assignment.RoleTemplate.RoleTemplatePermissions.Any(
                        grant => grant.PermissionKey == permissionKey),
                cancellationToken);
    }

    public async Task<IReadOnlyList<EffectivePermissionGrant>?> GetEffectivePermissionsAsync(
        ClaimsPrincipal principal,
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        var userId = await GetActiveUserIdAsync(principal, cancellationToken);
        if (userId is null)
        {
            return null;
        }

        var membershipId = await GetActiveMembershipIdAsync(
            userId.Value,
            organizationId,
            cancellationToken);
        if (membershipId is null)
        {
            return null;
        }

        var grants = await dbContext.MembershipRoleAssignments
            .AsNoTracking()
            .Where(assignment =>
                assignment.MembershipId == membershipId.Value
                && assignment.OrganizationId == organizationId
                && (assignment.Role.AllowedScopeMask & (byte)assignment.ScopeType)
                    == (byte)assignment.ScopeType)
            .SelectMany(
                assignment => assignment.Role.Permissions,
                (assignment, grant) => new
                {
                    grant.PermissionKey,
                    assignment.ScopeType,
                    assignment.RestaurantId,
                    assignment.BranchId
                })
            .Distinct()
            .ToListAsync(cancellationToken);

        return grants
            .Select(grant => new EffectivePermissionGrant(
                grant.PermissionKey,
                grant.ScopeType.ToString(),
                grant.ScopeType switch
                {
                    MembershipRoleScopeType.Organization => organizationId,
                    MembershipRoleScopeType.Restaurant => grant.RestaurantId!.Value,
                    MembershipRoleScopeType.Branch => grant.BranchId!.Value,
                    _ => throw new InvalidOperationException("La asignación contiene un scope desconocido.")
                }))
            .ToArray();
    }

    private async Task<Guid?> GetActiveUserIdAsync(
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var value = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(value, out var userId))
        {
            return null;
        }

        return await dbContext.Users
            .AsNoTracking()
            .Where(user => user.Id == userId && user.Status == NaacUserStatus.Active)
            .Select(user => (Guid?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<Guid?> GetActiveMembershipIdAsync(
        Guid userId,
        Guid organizationId,
        CancellationToken cancellationToken) =>
        await dbContext.OrganizationMemberships
            .AsNoTracking()
            .Where(membership =>
                membership.UserId == userId
                && membership.OrganizationId == organizationId
                && membership.Status == OrganizationMembershipStatus.Active
                && membership.Organization.Status == OrganizationStatus.Active)
            .Select(membership => (Guid?)membership.MembershipId)
            .SingleOrDefaultAsync(cancellationToken);

    private static bool IsLiteralPermissionKey(string permissionKey) =>
        !string.IsNullOrEmpty(permissionKey)
        && permissionKey.Length <= 100
        && PermissionKeyPattern.IsMatch(permissionKey);
}
