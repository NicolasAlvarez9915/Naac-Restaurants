using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Orders;

internal static class OrderContextEndpoints
{
    internal static void MapOrderContextEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/organizations/{organizationId:guid}")
            .RequireAuthorization()
            .MapGet("/orders/context", (
                OrderContextService service,
                Guid organizationId,
                HttpContext http) => service.GetAsync(organizationId, http));
    }
}

internal sealed class OrderContextService(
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

        var access = OrderAccess.From(grants);
        if (!access.HasAny)
            return Results.Ok(Array.Empty<OrderRestaurantContext>());

        var branches = await (
            from branch in db.Branches.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on new { branch.OrganizationId, branch.RestaurantId }
                equals new { restaurant.OrganizationId, restaurant.RestaurantId }
            where branch.OrganizationId == organizationId
                && branch.Status == BranchStatus.Active
                && restaurant.Status == RestaurantStatus.Active
                && (access.ReadOrganization || access.CreateOrganization || access.SubmitOrganization
                    || access.MarkDeliveredOrganization || access.CancelUnservedLinesOrganization
                    || access.CorrectDeliveryErrorOrganization
                    || access.ReadRestaurants.Contains(restaurant.RestaurantId)
                    || access.CreateRestaurants.Contains(restaurant.RestaurantId)
                    || access.SubmitRestaurants.Contains(restaurant.RestaurantId)
                    || access.MarkDeliveredRestaurants.Contains(restaurant.RestaurantId)
                    || access.CancelUnservedLinesRestaurants.Contains(restaurant.RestaurantId)
                    || access.CorrectDeliveryErrorRestaurants.Contains(restaurant.RestaurantId)
                    || access.ReadBranches.Contains(branch.BranchId)
                    || access.CreateBranches.Contains(branch.BranchId)
                    || access.SubmitBranches.Contains(branch.BranchId)
                    || access.MarkDeliveredBranches.Contains(branch.BranchId)
                    || access.CancelUnservedLinesBranches.Contains(branch.BranchId)
                    || access.CorrectDeliveryErrorBranches.Contains(branch.BranchId))
            orderby restaurant.Name, restaurant.RestaurantId, branch.Name, branch.BranchId
            select new
            {
                restaurant.RestaurantId,
                RestaurantName = restaurant.Name,
                branch.BranchId,
                BranchName = branch.Name,
                CanRead = access.ReadOrganization
                    || access.ReadRestaurants.Contains(restaurant.RestaurantId)
                    || access.ReadBranches.Contains(branch.BranchId),
                CanCreate = access.CreateOrganization
                    || access.CreateRestaurants.Contains(restaurant.RestaurantId)
                    || access.CreateBranches.Contains(branch.BranchId),
                CanSubmit = access.SubmitOrganization
                    || access.SubmitRestaurants.Contains(restaurant.RestaurantId)
                    || access.SubmitBranches.Contains(branch.BranchId),
                CanCancelUnservedLines = access.CancelUnservedLinesOrganization
                    || access.CancelUnservedLinesRestaurants.Contains(restaurant.RestaurantId)
                    || access.CancelUnservedLinesBranches.Contains(branch.BranchId),
                CanCorrectDeliveryError = access.CorrectDeliveryErrorOrganization
                    || access.CorrectDeliveryErrorRestaurants.Contains(restaurant.RestaurantId)
                    || access.CorrectDeliveryErrorBranches.Contains(branch.BranchId),
                CanMarkDelivered = access.MarkDeliveredOrganization
                    || access.MarkDeliveredRestaurants.Contains(restaurant.RestaurantId)
                    || access.MarkDeliveredBranches.Contains(branch.BranchId),
                CanReadCustomers = access.ReadCustomersOrganization
                    || access.ReadCustomersRestaurants.Contains(restaurant.RestaurantId)
                    || access.ReadCustomersBranches.Contains(branch.BranchId)
            }).ToListAsync(cancellationToken);

        var result = branches.GroupBy(branch => new { branch.RestaurantId, branch.RestaurantName })
            .Select(restaurant => new OrderRestaurantContext(
                restaurant.Key.RestaurantId,
                restaurant.Key.RestaurantName,
                restaurant.Select(branch => new OrderBranchContext(
                    branch.BranchId, branch.BranchName, branch.CanRead, branch.CanCreate, branch.CanSubmit,
                        branch.CanCancelUnservedLines, branch.CanCorrectDeliveryError,
                        branch.CanMarkDelivered, branch.CanReadCustomers)).ToArray()))
            .ToArray();
        return Results.Ok(result);
    }

    private sealed record OrderAccess(
        bool ReadOrganization,
        bool CreateOrganization,
        bool SubmitOrganization,
        bool MarkDeliveredOrganization,
        bool CancelUnservedLinesOrganization,
        bool CorrectDeliveryErrorOrganization,
        Guid[] ReadRestaurants,
        Guid[] CreateRestaurants,
        Guid[] SubmitRestaurants,
        Guid[] MarkDeliveredRestaurants,
        Guid[] CancelUnservedLinesRestaurants,
        Guid[] CorrectDeliveryErrorRestaurants,
        Guid[] ReadBranches,
        Guid[] CreateBranches,
        Guid[] SubmitBranches,
        Guid[] MarkDeliveredBranches,
        Guid[] CancelUnservedLinesBranches,
        Guid[] CorrectDeliveryErrorBranches,
        bool ReadCustomersOrganization,
        Guid[] ReadCustomersRestaurants,
        Guid[] ReadCustomersBranches)
    {
        public bool HasAny => ReadOrganization || CreateOrganization || SubmitOrganization
            || MarkDeliveredOrganization || CancelUnservedLinesOrganization || CorrectDeliveryErrorOrganization
            || ReadRestaurants.Length > 0 || CreateRestaurants.Length > 0
            || SubmitRestaurants.Length > 0 || MarkDeliveredRestaurants.Length > 0
            || CancelUnservedLinesRestaurants.Length > 0 || CorrectDeliveryErrorRestaurants.Length > 0
            || ReadBranches.Length > 0 || CreateBranches.Length > 0
            || SubmitBranches.Length > 0 || MarkDeliveredBranches.Length > 0
            || CancelUnservedLinesBranches.Length > 0 || CorrectDeliveryErrorBranches.Length > 0;

        public static OrderAccess From(IReadOnlyList<EffectivePermissionGrant> grants)
        {
            var read = grants.Where(grant => grant.PermissionKey == "orders.read");
            var create = grants.Where(grant => grant.PermissionKey == "orders.create");
            var submit = grants.Where(grant => grant.PermissionKey == "orders.submit");
            var markDelivered = grants.Where(grant => grant.PermissionKey == "kitchen.mark_delivered");
            var cancelUnservedLines = grants.Where(grant =>
                grant.PermissionKey == "orders.cancel_unserved_lines");
            var correctDeliveryError = grants.Where(grant =>
                grant.PermissionKey == "orders.correct_delivery_error");
            var readCustomers = grants.Where(grant => grant.PermissionKey == "customers.read");
            return new OrderAccess(
                read.Any(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                create.Any(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                submit.Any(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                markDelivered.Any(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                cancelUnservedLines.Any(grant =>
                    grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                correctDeliveryError.Any(grant =>
                    grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                read.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                create.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                submit.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                markDelivered.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                cancelUnservedLines.Where(grant =>
                    grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                correctDeliveryError.Where(grant =>
                    grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                read.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                create.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                submit.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                markDelivered.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                cancelUnservedLines.Where(grant =>
                    grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                correctDeliveryError.Where(grant =>
                    grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                readCustomers.Any(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                readCustomers.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                readCustomers.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray());
        }
    }
}

internal sealed record OrderRestaurantContext(
    Guid RestaurantId,
    string Name,
    IReadOnlyList<OrderBranchContext> Branches);

internal sealed record OrderBranchContext(
    Guid BranchId,
    string Name,
    bool CanRead,
    bool CanCreate,
    bool CanSubmit,
    bool CanCancelUnservedLines,
    bool CanCorrectDeliveryError,
    bool CanMarkDelivered,
    bool CanReadCustomers);
