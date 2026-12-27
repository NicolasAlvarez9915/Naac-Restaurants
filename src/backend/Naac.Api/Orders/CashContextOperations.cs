using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Orders;

internal static class CashContextEndpoints
{
    internal static void MapCashContextEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/organizations/{organizationId:guid}")
            .RequireAuthorization()
            .MapGet("/cash/context", (
                CashContextService service,
                Guid organizationId,
                HttpContext http) => service.GetAsync(organizationId, http));
    }
}

internal sealed class CashContextService(
    NaacDbContext db,
    TenantContext tenant,
    PermissionResolver resolver)
{
    internal async Task<IResult> GetAsync(Guid organizationId, HttpContext http)
    {
        var cancellationToken = http.RequestAborted;
        if (tenant.OrganizationId != organizationId || tenant.UserId is null)
            return Results.Forbid();

        var grants = await resolver.GetEffectivePermissionsAsync(
            http.User, organizationId, cancellationToken);
        if (grants is null)
            return Results.Forbid();

        var access = CashAccess.From(grants);
        if (!access.HasAny)
            return Results.Ok(Array.Empty<CashRestaurantContext>());

        var branchRows = await (
            from branch in db.Branches.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on new { branch.OrganizationId, branch.RestaurantId }
                equals new { restaurant.OrganizationId, restaurant.RestaurantId }
            where branch.OrganizationId == organizationId
                && branch.Status == BranchStatus.Active
                && restaurant.Status == RestaurantStatus.Active
            orderby restaurant.Name, restaurant.RestaurantId, branch.Name, branch.BranchId
            select new
            {
                restaurant.RestaurantId,
                RestaurantName = restaurant.Name,
                branch.BranchId,
                BranchName = branch.Name
            }).ToListAsync(cancellationToken);

        var branches = branchRows
            .Where(branch => access.Includes(branch.RestaurantId, branch.BranchId))
            .Select(branch => new
            {
                branch.RestaurantId,
                branch.RestaurantName,
                branch.BranchId,
                branch.BranchName,
                CanOpen = access.Open.Includes(branch.RestaurantId, branch.BranchId),
                CanRecordMovement = access.RecordMovement.Includes(
                    branch.RestaurantId, branch.BranchId),
                CanClose = access.Close.Includes(branch.RestaurantId, branch.BranchId),
                CanCloseWithDifference = access.CloseWithDifference.Includes(
                    branch.RestaurantId, branch.BranchId)
            }).ToArray();

        var result = branches
            .GroupBy(branch => new { branch.RestaurantId, branch.RestaurantName })
            .Select(restaurant => new CashRestaurantContext(
                restaurant.Key.RestaurantId,
                restaurant.Key.RestaurantName,
                restaurant.Select(branch => new CashBranchContext(
                    branch.BranchId,
                    branch.BranchName,
                    branch.CanOpen,
                    branch.CanRecordMovement,
                    branch.CanClose,
                    branch.CanCloseWithDifference)).ToArray()))
            .ToArray();
        return Results.Ok(result);
    }

    private sealed record CashAccess(
        CashPermissionScope Open,
        CashPermissionScope RecordMovement,
        CashPermissionScope Close,
        CashPermissionScope CloseWithDifference)
    {
        public bool HasAny =>
            Open.HasAny || RecordMovement.HasAny || Close.HasAny || CloseWithDifference.HasAny;

        public bool Includes(Guid restaurantId, Guid branchId) =>
            Open.Includes(restaurantId, branchId)
            || RecordMovement.Includes(restaurantId, branchId)
            || Close.Includes(restaurantId, branchId)
            || CloseWithDifference.Includes(restaurantId, branchId);

        public static CashAccess From(IReadOnlyList<EffectivePermissionGrant> grants) => new(
            CashPermissionScope.From(grants, "cash.open"),
            CashPermissionScope.From(grants, "cash.record_movement"),
            CashPermissionScope.From(grants, "cash.close"),
            CashPermissionScope.From(grants, "cash.close_with_difference"));
    }

    private sealed record CashPermissionScope(
        bool Organization,
        Guid[] Restaurants,
        Guid[] Branches)
    {
        public bool HasAny => Organization || Restaurants.Length > 0 || Branches.Length > 0;

        public bool Includes(Guid restaurantId, Guid branchId) =>
            Organization || Restaurants.Contains(restaurantId) || Branches.Contains(branchId);

        public static CashPermissionScope From(
            IReadOnlyList<EffectivePermissionGrant> grants,
            string permissionKey)
        {
            var permissions = grants.Where(grant => grant.PermissionKey == permissionKey).ToArray();
            return new CashPermissionScope(
                permissions.Any(grant =>
                    grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                permissions.Where(grant =>
                        grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                permissions.Where(grant =>
                        grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray());
        }
    }
}

internal sealed record CashRestaurantContext(
    Guid RestaurantId,
    string Name,
    IReadOnlyList<CashBranchContext> Branches);

internal sealed record CashBranchContext(
    Guid BranchId,
    string Name,
    bool CanOpen,
    bool CanRecordMovement,
    bool CanClose,
    bool CanCloseWithDifference);
