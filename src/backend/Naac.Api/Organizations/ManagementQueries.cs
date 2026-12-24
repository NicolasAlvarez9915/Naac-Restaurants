using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;

namespace Naac.Api.Organizations;

public static partial class OrganizationManagementEndpoints
{
    // Resolve the grants once per list, then restrict the SQL query before projecting any data.
    private static async Task<EffectivePermissionGrant[]> GrantsAsync(Guid organizationId,
        ClaimsPrincipal user, PermissionResolver resolver, string permission, CancellationToken ct)
    {
        var grants = await resolver.GetEffectivePermissionsAsync(user, organizationId, ct);
        return grants?.Where(g => g.PermissionKey == permission).ToArray() ?? [];
    }

    private static async Task<IResult> ListRestaurantsAsync(Guid organizationId, ClaimsPrincipal user,
        NaacDbContext db, PermissionResolver resolver, CancellationToken ct)
    {
        var grants = await GrantsAsync(organizationId, user, resolver, Restaurants, ct);
        var all = grants.Any(g => g.ScopeType == nameof(MembershipRoleScopeType.Organization));
        var ids = grants.Where(g => g.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
            .Select(g => g.ResourceId).ToArray();
        if (!all && ids.Length == 0)
        {
            return Results.Forbid();
        }

        return Results.Ok(await db.Restaurants.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId && (all || ids.Contains(r.RestaurantId)))
            .OrderBy(r => r.Name)
            .Select(r => new { r.RestaurantId, r.Name, IsActive = r.Status == RestaurantStatus.Active })
            .ToListAsync(ct));
    }

    private static async Task<IResult> ListBranchesAsync(Guid organizationId, ClaimsPrincipal user,
        NaacDbContext db, PermissionResolver resolver, CancellationToken ct)
    {
        var grants = await GrantsAsync(organizationId, user, resolver, Branches, ct);
        if (grants.Length == 0)
        {
            return Results.Forbid();
        }

        var all = grants.Any(g => g.ScopeType == nameof(MembershipRoleScopeType.Organization));
        var restaurants = grants.Where(g => g.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
            .Select(g => g.ResourceId).ToArray();
        var branches = grants.Where(g => g.ScopeType == nameof(MembershipRoleScopeType.Branch))
            .Select(g => g.ResourceId).ToArray();
        var parents = await db.Restaurants.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId && r.Status == RestaurantStatus.Active
                && (all || restaurants.Contains(r.RestaurantId)))
            .OrderBy(r => r.Name)
            .Select(r => new { r.RestaurantId, r.Name })
            .ToListAsync(ct);
        var items = await db.Branches.AsNoTracking()
            .Where(b => b.OrganizationId == organizationId
                && (all || restaurants.Contains(b.RestaurantId) || branches.Contains(b.BranchId)))
            .OrderBy(b => b.Restaurant.Name).ThenBy(b => b.Name)
            .Select(b => new
            {
                b.BranchId,
                b.RestaurantId,
                RestaurantName = b.Restaurant.Name,
                RestaurantActive = b.Restaurant.Status == RestaurantStatus.Active,
                b.Name,
                b.Address,
                b.TimeZoneId,
                b.CityId,
                CityName = b.City.Name + ", " + b.City.DepartmentName,
                IsActive = b.Status == BranchStatus.Active,
                History = b.CityHistory.OrderByDescending(h => h.ValidFromUtc).Select(h => new
                {
                    CityName = h.City.Name + ", " + h.City.DepartmentName,
                    ValidFromUtc = DateTime.SpecifyKind(h.ValidFromUtc, DateTimeKind.Utc),
                    ValidToUtc = h.ValidToUtc.HasValue
                        ? DateTime.SpecifyKind(h.ValidToUtc.Value, DateTimeKind.Utc) : (DateTime?)null,
                    h.Reason
                }).ToArray()
            }).ToListAsync(ct);
        return Results.Ok(new { parents, items });
    }

    private static async Task<IResult> SearchCitiesAsync(Guid organizationId, string q, ClaimsPrincipal user,
        NaacDbContext db, PermissionResolver resolver, CancellationToken ct)
    {
        if ((await GrantsAsync(organizationId, user, resolver, Branches, ct)).Length == 0)
        {
            return Results.Forbid();
        }

        var prefix = q.Trim();
        if (prefix.Length is < 2 or > 120)
        {
            return Results.BadRequest(new { error = "Escribe de 2 a 120 caracteres de la ciudad." });
        }

        return Results.Ok(await db.PlatformCities.AsNoTracking()
            .Where(c => c.Status == PlatformCityStatus.Active && c.Name.StartsWith(prefix))
            .OrderBy(c => c.Name).ThenBy(c => c.DepartmentName).ThenBy(c => c.CountryCode)
            .Take(20)
            .Select(c => new { c.CityId, Label = c.Name + ", " + c.DepartmentName + " (" + c.CountryCode + ")" })
            .ToListAsync(ct));
    }
}
