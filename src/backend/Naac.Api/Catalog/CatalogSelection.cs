using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence.Entities;

namespace Naac.Api.Catalog;

internal sealed partial class CatalogService
{
    internal async Task<IResult> ContextAsync(HttpContext http)
    {
        if (tenant.OrganizationId is null) return Results.Forbid();
        var ct = http.RequestAborted;
        var grants = await resolver.GetEffectivePermissionsAsync(http.User, OrganizationId, ct);
        if (grants is null) return Results.Forbid();

        var products = Access.For(grants, "catalog.products.manage");
        var read = Access.For(grants, "catalog.read");
        var prices = Access.For(grants, "catalog.prices.manage");
        var availability = Access.For(grants, "catalog.availability.manage");
        var active = db.Restaurants.AsNoTracking().Where(r =>
            r.OrganizationId == OrganizationId && r.Status == RestaurantStatus.Active);

        var branches = await (
            from b in db.Branches.AsNoTracking()
            join r in active on b.RestaurantId equals r.RestaurantId
            where b.OrganizationId == OrganizationId && b.Status == BranchStatus.Active
            let canRead = read.All || read.Restaurants.Contains(b.RestaurantId) || read.Branches.Contains(b.BranchId)
            let canManagePrices = prices.All || prices.Restaurants.Contains(b.RestaurantId) || prices.Branches.Contains(b.BranchId)
            let canManageAvailability = availability.All || availability.Restaurants.Contains(b.RestaurantId)
                || availability.Branches.Contains(b.BranchId)
            where canRead || canManagePrices || canManageAvailability
            orderby b.Name, b.BranchId
            select new { b.RestaurantId, b.BranchId, b.Name, canRead, canManagePrices, canManageAvailability }
        ).ToListAsync(ct);

        var parents = branches.ToLookup(b => b.RestaurantId);
        var parentIds = parents.Select(g => g.Key).ToArray();
        var restaurants = await active
            .Where(r => products.All || products.Restaurants.Contains(r.RestaurantId) || parentIds.Contains(r.RestaurantId))
            .OrderBy(r => r.Name).ThenBy(r => r.RestaurantId)
            .Select(r => new { r.RestaurantId, r.Name, CanManageProducts = products.All || products.Restaurants.Contains(r.RestaurantId) })
            .ToListAsync(ct);
        if (restaurants.Count == 0) return Results.Forbid();

        return Results.Ok(restaurants.Select(r => new
        {
            r.RestaurantId, r.Name, r.CanManageProducts,
            Branches = parents[r.RestaurantId].Select(b => new
            {
                b.BranchId, b.Name, b.canRead, b.canManagePrices, b.canManageAvailability
            })
        }));
    }

    private sealed record Access(bool All, Guid[] Restaurants, Guid[] Branches)
    {
        public static Access For(IEnumerable<EffectivePermissionGrant> grants, string key)
        {
            var scopes = grants.Where(g => g.PermissionKey == key).ToLookup(g => g.ScopeType, g => g.ResourceId);
            return new(scopes.Contains(nameof(MembershipRoleScopeType.Organization)),
                scopes[nameof(MembershipRoleScopeType.Restaurant)].ToArray(),
                scopes[nameof(MembershipRoleScopeType.Branch)].ToArray());
        }
    }

    internal async Task<IResult> PriceProductsAsync()
    {
        var rows = await (
            from b in Publications.AsNoTracking()
            join p in Entries<Product>().AsNoTracking() on b.ProductId equals p.ProductId
            join c in Entries<Category>().AsNoTracking() on p.CategoryId equals c.CategoryId
            orderby c.DisplayOrder, c.Name, c.CategoryId, p.DisplayOrder, p.Name, p.ProductId
            select new
            {
                p.ProductId, p.Name, p.CategoryId, CategoryName = c.Name,
                b.IsEnabled, AvailabilityStatus = b.AvailabilityStatus.ToString()
            }
        ).ToListAsync(Ct);
        return Results.Ok(rows);
    }
}
