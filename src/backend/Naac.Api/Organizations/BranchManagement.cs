using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Organizations;

public static partial class OrganizationManagementEndpoints
{
    private static async Task<IResult> SaveBranchAsync(Guid organizationId, Guid? restaurantId, Guid? branchId,
        BranchRequest request, HttpContext http, NaacDbContext db, PermissionResolver resolver, TenantContext tenant)
    {
        var ct = http.RequestAborted;
        var creating = branchId is null;
        var branch = creating
            ? new Branch { BranchId = Guid.NewGuid(), OrganizationId = organizationId, RestaurantId = restaurantId!.Value }
            : await db.Branches.SingleOrDefaultAsync(b =>
                b.OrganizationId == organizationId && b.BranchId == branchId, ct);
        if (branch is null)
        {
            return Results.NotFound();
        }

        var restaurant = await db.Restaurants.AsNoTracking().SingleOrDefaultAsync(r =>
            r.OrganizationId == organizationId && r.RestaurantId == branch.RestaurantId, ct);
        if (restaurant is null)
        {
            return Results.NotFound();
        }

        AuthorizationResource resource = creating
            ? new RestaurantAuthorizationResource(branch.RestaurantId)
            : new BranchAuthorizationResource(branch.BranchId);
        if (!await resolver.HasOrganizationPermissionAsync(http.User, Branches, new(organizationId, resource), ct))
        {
            return Results.Forbid();
        }

        if ((creating || request.IsActive) && restaurant.Status != RestaurantStatus.Active)
        {
            return Results.Conflict(new { error = "Activa el restaurante antes de crear o activar una sucursal." });
        }

        var name = Clean(request.Name);
        var address = Clean(request.Address);
        var zone = Clean(request.TimeZoneId);
        if (name is null or { Length: > 120 } || address is null or { Length: > 300 }
            || (zone is not null && !ValidZone(zone)))
        {
            return Results.BadRequest(new { error = "Revisa el nombre, la dirección y la zona horaria IANA." });
        }

        if (await db.Branches.AnyAsync(b => b.OrganizationId == organizationId
            && b.RestaurantId == branch.RestaurantId && b.Name == name && b.BranchId != branch.BranchId, ct))
        {
            return Results.Conflict(new { error = "Ya existe una sucursal con ese nombre en el restaurante." });
        }

        var moving = !creating && request.CityId != branch.CityId;
        var reason = creating ? "Asignación inicial" : Clean(request.Reason);
        if (moving && reason is null or { Length: > 500 })
        {
            return Results.BadRequest(new { error = "Indica el motivo de la mudanza (hasta 500 caracteres)." });
        }

        if ((creating || moving) && !await db.PlatformCities.AnyAsync(c =>
            c.CityId == request.CityId && c.Status == PlatformCityStatus.Active, ct))
        {
            return Results.BadRequest(new { error = "Selecciona una ciudad activa." });
        }

        var now = DateTime.UtcNow;
        if (moving)
        {
            var current = await db.BranchCityHistory.SingleOrDefaultAsync(h =>
                h.OrganizationId == organizationId && h.BranchId == branch.BranchId && h.ValidToUtc == null, ct);
            if (current is null || current.CityId != branch.CityId || current.ValidFromUtc.AddMilliseconds(1) > now)
            {
                return Results.Conflict(new { error = "No se puede cerrar el historial vigente. Revisa la ciudad y su vigencia." });
            }

            // Release the filtered unique key before inserting its successor, inside the same transaction.
            current.ValidToUtc = now;
            await db.SaveChangesAsync(ct);
            Audit(db, tenant, "branch.city.changed", nameof(Branch), branch.BranchId,
                new { previousCityId = branch.CityId, request.CityId, reason });
        }

        var before = creating ? null : new { branch.Name, branch.Address, branch.TimeZoneId, branch.Status };
        branch.Name = name;
        branch.Address = address;
        branch.TimeZoneId = zone;
        branch.Status = request.IsActive ? BranchStatus.Active : BranchStatus.Inactive;
        branch.UpdatedAtUtc = now;
        if (creating)
        {
            db.Branches.Add(branch);
        }

        if (creating || moving)
        {
            branch.CityId = request.CityId;
            branch.CityHistory.Add(new BranchCityHistory
            {
                OrganizationId = organizationId,
                BranchId = branch.BranchId,
                CityId = branch.CityId,
                ValidFromUtc = now,
                ChangedByUserId = tenant.UserId,
                Reason = reason!
            });
        }

        Audit(db, tenant, creating ? "branch.created" : "branch.updated", nameof(Branch), branch.BranchId,
            new { before, branch.RestaurantId, branch.Name, branch.Address, branch.TimeZoneId, branch.CityId, branch.Status });
        return Results.Ok(new { branch.BranchId });
    }
}
