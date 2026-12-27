using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Api.Organizations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Kitchen;

internal sealed class KitchenRoutingService(
    NaacDbContext db,
    TenantContext tenant,
    PermissionResolver resolver)
{
    private Guid OrganizationId => tenant.OrganizationId!.Value;
    private Guid RestaurantId { get; set; }
    private Guid BranchId { get; set; }
    private CancellationToken Ct { get; set; }

    internal async Task<IResult> BranchContextAsync(Guid organizationId, HttpContext http)
    {
        Ct = http.RequestAborted;
        if (tenant.UserId is null || tenant.OrganizationId != organizationId)
            return Results.Forbid();

        var effective = await resolver.GetEffectivePermissionsAsync(http.User, organizationId, Ct);
        if (effective is null) return Results.Forbid();
        var grants = effective.Where(g => g.PermissionKey == "kitchen.routing.manage").ToArray();
        if (grants.Length == 0) return Results.Forbid();

        var all = grants.Any(g => g.ScopeType == nameof(MembershipRoleScopeType.Organization));
        var restaurantIds = grants.Where(g => g.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
            .Select(g => g.ResourceId).ToArray();
        var branchIds = grants.Where(g => g.ScopeType == nameof(MembershipRoleScopeType.Branch))
            .Select(g => g.ResourceId).ToArray();
        var rows = await (
            from branch in db.Branches.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on new { branch.OrganizationId, branch.RestaurantId }
                equals new { restaurant.OrganizationId, restaurant.RestaurantId }
            where branch.OrganizationId == organizationId
                && (all || restaurantIds.Contains(branch.RestaurantId) || branchIds.Contains(branch.BranchId))
            orderby restaurant.Name, branch.Name
            select new
            {
                restaurant.RestaurantId,
                RestaurantName = restaurant.Name,
                RestaurantIsActive = restaurant.Status == RestaurantStatus.Active,
                branch.BranchId,
                BranchName = branch.Name,
                BranchIsActive = branch.Status == BranchStatus.Active
            }).ToListAsync(Ct);

        var restaurants = rows.GroupBy(row => new
            {
                row.RestaurantId,
                row.RestaurantName,
                row.RestaurantIsActive
            })
            .Select(group => new
            {
                group.Key.RestaurantId,
                Name = group.Key.RestaurantName,
                IsActive = group.Key.RestaurantIsActive,
                Branches = group.Select(row => new
                {
                    row.BranchId,
                    Name = row.BranchName,
                    IsActive = row.BranchIsActive
                }).ToArray()
            }).ToArray();
        return Results.Ok(restaurants);
    }

    internal async Task<IResult> RoutingContextAsync(HttpContext http)
    {
        var denied = await AuthorizeAsync(http);
        if (denied is not null) return denied;

        var stations = await db.KitchenStations.AsNoTracking()
            .Where(s => s.OrganizationId == OrganizationId && s.RestaurantId == RestaurantId
                && s.BranchId == BranchId)
            .OrderBy(s => s.DisplayOrder).ThenBy(s => s.Code)
            .Select(s => new
            {
                stationId = s.KitchenStationId,
                s.Code,
                s.Name,
                s.IsActive,
                s.IsDefault,
                s.DisplayOrder,
                version = s.Version
            }).ToListAsync(Ct);
        var routes = await db.KitchenRoutes.AsNoTracking()
            .Where(r => r.OrganizationId == OrganizationId && r.RestaurantId == RestaurantId
                && r.BranchId == BranchId)
            .OrderBy(r => r.ProductId).ThenBy(r => r.CategoryId)
            .Select(r => new
            {
                routeId = r.KitchenRouteId,
                stationId = r.KitchenStationId,
                r.ProductId,
                r.CategoryId,
                version = r.Version
            }).ToListAsync(Ct);
        var categoryRows = await db.Categories.AsNoTracking()
            .Where(c => c.OrganizationId == OrganizationId && c.RestaurantId == RestaurantId)
            .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Name)
            .Select(c => new { c.CategoryId, c.Name, c.Status, c.DisplayOrder })
            .ToListAsync(Ct);
        var categories = categoryRows.Select(c => new
        {
            c.CategoryId, c.Name, status = c.Status.ToString(), c.DisplayOrder
        }).ToList();
        var productRows = await db.Products.AsNoTracking()
            .Where(p => p.OrganizationId == OrganizationId && p.RestaurantId == RestaurantId)
            .OrderBy(p => p.DisplayOrder).ThenBy(p => p.Name)
            .Select(p => new { p.ProductId, p.CategoryId, p.Name, p.Status, p.DisplayOrder })
            .ToListAsync(Ct);
        var products = productRows.Select(p => new
        {
            p.ProductId, p.CategoryId, p.Name, status = p.Status.ToString(), p.DisplayOrder
        }).ToList();

        return Results.Ok(new { stations, routes, categories, products });
    }

    internal async Task<IResult> CreateStationAsync(CreateStationRequest request, HttpContext http)
    {
        var denied = await AuthorizeAsync(http);
        if (denied is not null) return denied;
        if (!TryStationText(request.Code, request.Name, request.DisplayOrder, out var code, out var name))
            return BadRequest("El código, nombre y orden de la estación no son válidos.");

        var stations = await BranchStations().ToListAsync(Ct);
        var currentDefault = stations.SingleOrDefault(s => s.IsActive && s.IsDefault);
        var makeDefault = request.IsDefault == true || currentDefault is null;
        if (makeDefault && currentDefault is not null)
        {
            var before = StationSnapshot(currentDefault);
            currentDefault.IsDefault = false;
            Touch(currentDefault);
            AuditStation("kitchen.station.default-changed", currentDefault.KitchenStationId,
                before, StationSnapshot(currentDefault));
            await db.SaveChangesAsync(Ct);
        }

        var now = DateTime.UtcNow;
        var station = new KitchenStation
        {
            KitchenStationId = Guid.NewGuid(),
            OrganizationId = OrganizationId,
            RestaurantId = RestaurantId,
            BranchId = BranchId,
            Code = code,
            Name = name,
            IsActive = true,
            IsDefault = makeDefault,
            DisplayOrder = request.DisplayOrder,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = tenant.UserId!.Value,
            UpdatedByUserId = tenant.UserId.Value
        };
        db.KitchenStations.Add(station);
        AuditStation("kitchen.station.created", station.KitchenStationId, null, StationSnapshot(station));
        await db.SaveChangesAsync(Ct);
        return Results.Ok(StationResponse(station));
    }

    internal async Task<IResult> UpdateStationAsync(
        Guid stationId, UpdateStationRequest request, HttpContext http)
    {
        var denied = await AuthorizeAsync(http);
        if (denied is not null) return denied;
        if (!TryStationText(request.Code, request.Name, request.DisplayOrder, out var code, out var name)
            || request.ExpectedVersion is not { Length: 8 }
            || (request.IsDefault && !request.IsActive))
        {
            return BadRequest("Los datos de la estación o expectedVersion no son válidos.");
        }

        var stations = await BranchStations().ToListAsync(Ct);
        var station = stations.SingleOrDefault(s => s.KitchenStationId == stationId);
        if (station is null) return Results.NotFound();
        if (!request.ExpectedVersion.SequenceEqual(station.Version)) return Stale();

        var currentDefault = stations.SingleOrDefault(s => s.IsActive && s.IsDefault);
        var activeAfter = stations.Where(s =>
            s.KitchenStationId == stationId ? request.IsActive : s.IsActive).ToList();
        KitchenStation? desiredDefault = null;
        if (activeAfter.Count > 0)
        {
            if (request.IsDefault)
            {
                desiredDefault = station;
            }
            else if (currentDefault is not null && currentDefault.KitchenStationId != stationId
                && activeAfter.Contains(currentDefault))
            {
                desiredDefault = currentDefault;
            }
            else if (currentDefault?.KitchenStationId == stationId && request.IsActive)
            {
                desiredDefault = activeAfter.Where(s => s.KitchenStationId != stationId)
                    .OrderBy(s => s.DisplayOrder).ThenBy(s => s.KitchenStationId).FirstOrDefault();
                if (desiredDefault is null)
                    return Conflict("La sucursal debe conservar una estación predeterminada activa.");
            }
            else
            {
                desiredDefault = activeAfter.OrderBy(s => s.DisplayOrder)
                    .ThenBy(s => s.KitchenStationId).First();
            }
        }

        var wasActive = station.IsActive;
        var before = StationSnapshot(station);
        var oldDefault = currentDefault;
        var mustPromoteAfterClear = desiredDefault is not null
            && oldDefault?.KitchenStationId != desiredDefault.KitchenStationId;
        if (oldDefault is not null && mustPromoteAfterClear)
        {
            oldDefault.IsDefault = false;
            if (oldDefault.KitchenStationId != stationId)
            {
                Touch(oldDefault);
                AuditStation("kitchen.station.default-changed", oldDefault.KitchenStationId,
                    StationSnapshot(oldDefault, isDefault: true), StationSnapshot(oldDefault));
            }
        }

        station.Code = code;
        station.Name = name;
        station.DisplayOrder = request.DisplayOrder;
        station.IsActive = request.IsActive;
        station.IsDefault = !mustPromoteAfterClear && desiredDefault?.KitchenStationId == stationId;
        Touch(station);
        var action = !request.IsActive && wasActive
            ? "kitchen.station.deactivated"
            : request.IsActive && !wasActive ? "kitchen.station.activated" : "kitchen.station.updated";
        var finalSnapshot = StationSnapshot(station, isDefault: desiredDefault?.KitchenStationId == stationId);
        AuditStation(action, stationId, before, finalSnapshot);
        await db.SaveChangesAsync(Ct);

        if (mustPromoteAfterClear && desiredDefault is not null)
        {
            var beforePromotion = StationSnapshot(desiredDefault);
            desiredDefault.IsDefault = true;
            Touch(desiredDefault);
            if (desiredDefault.KitchenStationId != stationId)
            {
                AuditStation("kitchen.station.default-changed", desiredDefault.KitchenStationId,
                    beforePromotion, StationSnapshot(desiredDefault));
            }
            await db.SaveChangesAsync(Ct);
        }

        return Results.Ok(StationResponse(station));
    }

    internal async Task<IResult> CreateRouteAsync(CreateRouteRequest request, HttpContext http)
    {
        var denied = await AuthorizeAsync(http);
        if (denied is not null) return denied;
        if (!ValidRouteTarget(request.StationId, request.ProductId, request.CategoryId))
            return BadRequest("La ruta requiere una estación y exactamente un producto o categoría válidos.");
        var invalidTarget = await ValidateRouteTargetAsync(request.StationId, request.ProductId, request.CategoryId);
        if (invalidTarget is not null) return invalidTarget;

        var now = DateTime.UtcNow;
        var route = new KitchenRoute
        {
            KitchenRouteId = Guid.NewGuid(),
            OrganizationId = OrganizationId,
            RestaurantId = RestaurantId,
            BranchId = BranchId,
            KitchenStationId = request.StationId,
            ProductId = request.ProductId,
            CategoryId = request.CategoryId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = tenant.UserId!.Value,
            UpdatedByUserId = tenant.UserId.Value
        };
        db.KitchenRoutes.Add(route);
        AuditRoute("kitchen.route.created", route.KitchenRouteId, null, RouteSnapshot(route));
        await db.SaveChangesAsync(Ct);
        return Results.Ok(RouteResponse(route));
    }

    internal async Task<IResult> UpdateRouteAsync(
        Guid routeId, UpdateRouteRequest request, HttpContext http)
    {
        var denied = await AuthorizeAsync(http);
        if (denied is not null) return denied;
        if (!ValidRouteTarget(request.StationId, request.ProductId, request.CategoryId)
            || request.ExpectedVersion is not { Length: 8 })
        {
            return BadRequest("Los datos de la ruta o expectedVersion no son válidos.");
        }

        var route = await BranchRoutes().SingleOrDefaultAsync(r => r.KitchenRouteId == routeId, Ct);
        if (route is null) return Results.NotFound();
        if (!request.ExpectedVersion.SequenceEqual(route.Version)) return Stale();
        var invalidTarget = await ValidateRouteTargetAsync(request.StationId, request.ProductId, request.CategoryId);
        if (invalidTarget is not null) return invalidTarget;

        var before = RouteSnapshot(route);
        route.KitchenStationId = request.StationId;
        route.ProductId = request.ProductId;
        route.CategoryId = request.CategoryId;
        route.UpdatedAtUtc = DateTime.UtcNow;
        route.UpdatedByUserId = tenant.UserId!.Value;
        AuditRoute("kitchen.route.updated", routeId, before, RouteSnapshot(route));
        await db.SaveChangesAsync(Ct);
        return Results.Ok(RouteResponse(route));
    }

    internal async Task<IResult> DeleteRouteAsync(Guid routeId, HttpContext http)
    {
        var denied = await AuthorizeAsync(http);
        if (denied is not null) return denied;
        var route = await BranchRoutes().SingleOrDefaultAsync(r => r.KitchenRouteId == routeId, Ct);
        if (route is null) return Results.NotFound();

        var before = RouteSnapshot(route);
        db.KitchenRoutes.Remove(route);
        AuditRoute("kitchen.route.deleted", routeId, before, null);
        await db.SaveChangesAsync(Ct);
        return Results.NoContent();
    }

    private async Task<IResult?> AuthorizeAsync(HttpContext http)
    {
        Ct = http.RequestAborted;
        if (tenant.UserId is null || tenant.OrganizationId is null
            || !Guid.TryParse(http.GetRouteValue("organizationId")?.ToString(), out var organizationId)
            || organizationId != tenant.OrganizationId.Value
            || !Guid.TryParse(http.GetRouteValue("restaurantId")?.ToString(), out var restaurantId)
            || !Guid.TryParse(http.GetRouteValue("branchId")?.ToString(), out var branchId))
        {
            return Results.Forbid();
        }

        RestaurantId = restaurantId;
        BranchId = branchId;
        var resource = await (
            from branch in db.Branches.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on new { branch.OrganizationId, branch.RestaurantId }
                equals new { restaurant.OrganizationId, restaurant.RestaurantId }
            where branch.OrganizationId == organizationId && branch.RestaurantId == restaurantId
                && branch.BranchId == branchId
            select new { BranchStatus = branch.Status, RestaurantStatus = restaurant.Status })
            .SingleOrDefaultAsync(Ct);
        if (resource is null) return Results.NotFound();
        if (!await resolver.HasOrganizationPermissionAsync(http.User, "kitchen.routing.manage",
            new(organizationId, new BranchAuthorizationResource(branchId)), Ct))
        {
            return Results.Forbid();
        }
        return resource.BranchStatus == BranchStatus.Active
            && resource.RestaurantStatus == RestaurantStatus.Active
            ? null : Conflict("El restaurante y la sucursal deben estar activos.");
    }

    private async Task<IResult?> ValidateRouteTargetAsync(Guid stationId, Guid? productId, Guid? categoryId)
    {
        var station = await BranchStations().AsNoTracking()
            .SingleOrDefaultAsync(s => s.KitchenStationId == stationId, Ct);
        if (station is null) return Results.NotFound();
        if (!station.IsActive) return Conflict("La ruta requiere una estación activa.");

        if (productId is Guid p && !await db.Products.AsNoTracking()
            .AnyAsync(x => x.OrganizationId == OrganizationId && x.RestaurantId == RestaurantId
                && x.ProductId == p, Ct))
        {
            return Results.NotFound();
        }
        if (categoryId is Guid c && !await db.Categories.AsNoTracking()
            .AnyAsync(x => x.OrganizationId == OrganizationId && x.RestaurantId == RestaurantId
                && x.CategoryId == c, Ct))
        {
            return Results.NotFound();
        }
        return null;
    }

    private IQueryable<KitchenStation> BranchStations() =>
        db.KitchenStations.Where(s => s.OrganizationId == OrganizationId
            && s.RestaurantId == RestaurantId && s.BranchId == BranchId);

    private IQueryable<KitchenRoute> BranchRoutes() =>
        db.KitchenRoutes.Where(r => r.OrganizationId == OrganizationId
            && r.RestaurantId == RestaurantId && r.BranchId == BranchId);

    private void AuditStation(string action, Guid stationId, object? before, object? after) =>
        OrganizationManagementEndpoints.Audit(db, tenant, action, "KitchenStation", stationId, new { before, after });

    private void AuditRoute(string action, Guid routeId, object? before, object? after) =>
        OrganizationManagementEndpoints.Audit(db, tenant, action, "KitchenRoute", routeId, new { before, after });

    private static bool TryStationText(
        string? rawCode, string? rawName, int displayOrder, out string code, out string name)
    {
        code = rawCode?.Trim().ToUpperInvariant() ?? "";
        name = rawName?.Trim() ?? "";
        return code.Length is > 0 and <= 40 && name.Length is > 0 and <= 120 && displayOrder >= 0;
    }

    private static bool ValidRouteTarget(Guid stationId, Guid? productId, Guid? categoryId) =>
        stationId != Guid.Empty && (productId.HasValue ^ categoryId.HasValue)
        && productId != Guid.Empty && categoryId != Guid.Empty;

    private void Touch(KitchenStation station)
    {
        station.UpdatedAtUtc = DateTime.UtcNow;
        station.UpdatedByUserId = tenant.UserId!.Value;
    }

    private static object StationSnapshot(KitchenStation station, bool? isDefault = null) => new
    {
        station.KitchenStationId,
        station.Code,
        station.Name,
        station.IsActive,
        IsDefault = isDefault ?? station.IsDefault,
        station.DisplayOrder
    };

    private static object RouteSnapshot(KitchenRoute route) => new
    {
        route.KitchenRouteId,
        route.KitchenStationId,
        route.ProductId,
        route.CategoryId
    };

    private static object StationResponse(KitchenStation station) => new
    {
        stationId = station.KitchenStationId,
        station.Code,
        station.Name,
        station.IsActive,
        station.IsDefault,
        station.DisplayOrder,
        version = station.Version
    };

    private static object RouteResponse(KitchenRoute route) => new
    {
        routeId = route.KitchenRouteId,
        stationId = route.KitchenStationId,
        route.ProductId,
        route.CategoryId,
        version = route.Version
    };

    private static IResult BadRequest(string message) => Results.BadRequest(new { error = message });
    private static IResult Conflict(string message) => Results.Conflict(new { error = message });
    private static IResult Stale() => Conflict("Otro cambio coincidió con el tuyo. Actualiza los datos.");
}
