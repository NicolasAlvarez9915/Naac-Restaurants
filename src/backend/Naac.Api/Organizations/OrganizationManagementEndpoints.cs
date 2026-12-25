using System.Data;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Organizations;

public static partial class OrganizationManagementEndpoints
{
    private const string Settings = "organization.settings.manage";
    private const string Restaurants = "restaurants.manage";
    private const string Branches = "branches.manage";

    public static IEndpointRouteBuilder MapOrganizationManagementEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints.MapGroup("/api/organizations/{organizationId:guid}")
            .RequireAuthorization()
            .AddEndpointFilter(async (context, next) =>
            {
                var tenant = context.HttpContext.RequestServices.GetRequiredService<TenantContext>();
                if (tenant.UserId is null || tenant.OrganizationId is null)
                {
                    return Results.Forbid();
                }

                return await next(context);
            });

        routes.MapGet("/settings", GetSettingsAsync);
        routes.MapGet("/restaurants", ListRestaurantsAsync);
        routes.MapGet("/branches", ListBranchesAsync);
        routes.MapGet("/branches/city-options", SearchCitiesAsync);

        var writes = routes.MapGroup("").AddEndpointFilter(SaveAtomicallyAsync);
        writes.MapPut("/settings", UpdateSettingsAsync);
        writes.MapPost("/restaurants", (Guid organizationId, RestaurantRequest request, HttpContext http,
            NaacDbContext db, PermissionResolver resolver, TenantContext tenant) =>
            SaveRestaurantAsync(organizationId, null, request, http, db, resolver, tenant));
        writes.MapPut("/restaurants/{restaurantId:guid}", (Guid organizationId, Guid restaurantId,
            RestaurantRequest request, HttpContext http, NaacDbContext db, PermissionResolver resolver,
            TenantContext tenant) =>
            SaveRestaurantAsync(organizationId, restaurantId, request, http, db, resolver, tenant));
        writes.MapPost("/restaurants/{restaurantId:guid}/branches", (Guid organizationId, Guid restaurantId,
            BranchRequest request, HttpContext http, NaacDbContext db, PermissionResolver resolver,
            TenantContext tenant) =>
            SaveBranchAsync(organizationId, restaurantId, null, request, http, db, resolver, tenant));
        writes.MapPut("/branches/{branchId:guid}", (Guid organizationId, Guid branchId,
            BranchRequest request, HttpContext http, NaacDbContext db, PermissionResolver resolver,
            TenantContext tenant) =>
            SaveBranchAsync(organizationId, null, branchId, request, http, db, resolver, tenant));
        return endpoints;
    }

    // Serialize the checks as well as the writes (notably deactivation vs. opening a branch).
    internal static async ValueTask<object?> SaveAtomicallyAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<NaacDbContext>();
        var ct = context.HttpContext.RequestAborted;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            var result = await next(context);
            if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            return result;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return Results.Conflict(new { error = "Ya existe un registro con estos datos." });
        }
        // SQL Server's execution strategy can wrap a deadlock in both EF and transient exceptions.
        catch (Exception ex) when (ex is DbUpdateConcurrencyException
            || ex.GetBaseException() is SqlException { Number: 1205 })
        {
            return Results.Conflict(new { error = "Otro cambio coincidió con el tuyo. Actualiza los datos." });
        }
    }

    private static async Task<IResult> GetSettingsAsync(Guid organizationId, ClaimsPrincipal user,
        NaacDbContext db, PermissionResolver resolver, CancellationToken ct)
    {
        if (!await resolver.HasOrganizationPermissionAsync(user, Settings,
            new(organizationId, new OrganizationAuthorizationResource(organizationId)), ct))
        {
            return Results.Forbid();
        }

        var settings = await db.Organizations.AsNoTracking()
            .Where(o => o.OrganizationId == organizationId && o.Status == OrganizationStatus.Active)
            .Select(o => new SettingsRequest(o.LegalName, o.CommercialName, o.TaxIdentifier, o.TimeZoneId))
            .SingleOrDefaultAsync(ct);
        return settings is null ? Results.NotFound() : Results.Ok(settings);
    }

    private static async Task<IResult> UpdateSettingsAsync(Guid organizationId, SettingsRequest request,
        ClaimsPrincipal user, NaacDbContext db, PermissionResolver resolver, TenantContext tenant, CancellationToken ct)
    {
        if (!await resolver.HasOrganizationPermissionAsync(user, Settings,
            new(organizationId, new OrganizationAuthorizationResource(organizationId)), ct))
        {
            return Results.Forbid();
        }

        var legal = Clean(request.LegalName);
        var commercial = Clean(request.CommercialName);
        var tax = Clean(request.TaxIdentifier)?.ToUpperInvariant();
        var zone = Clean(request.TimeZoneId);
        if (legal is null or { Length: > 200 } || commercial?.Length > 200
            || tax?.Length > 32 || tax?.Any(char.IsControl) == true || zone is null || !ValidZone(zone))
        {
            return Results.BadRequest(new { error = "Revisa la razón social, los nombres, la identificación y la zona IANA." });
        }

        var organization = await db.Organizations.SingleAsync(o => o.OrganizationId == organizationId, ct);
        var before = new { organization.LegalName, organization.CommercialName, organization.TimeZoneId };
        var taxChanged = organization.TaxIdentifier != tax;
        organization.LegalName = legal;
        organization.CommercialName = commercial;
        organization.TaxIdentifier = tax;
        organization.TimeZoneId = zone;
        organization.UpdatedAtUtc = DateTime.UtcNow;
        Audit(db, tenant, "organization.settings.updated", nameof(Organization), organizationId,
            new { before, after = new { organization.LegalName, organization.CommercialName, organization.TimeZoneId }, taxChanged });
        return Results.NoContent();
    }

    private static async Task<IResult> SaveRestaurantAsync(Guid organizationId, Guid? restaurantId,
        RestaurantRequest request, HttpContext http, NaacDbContext db, PermissionResolver resolver, TenantContext tenant)
    {
        var ct = http.RequestAborted;
        var restaurant = restaurantId is null
            ? new Restaurant { OrganizationId = organizationId, RestaurantId = Guid.NewGuid() }
            : await db.Restaurants.SingleOrDefaultAsync(r =>
                r.OrganizationId == organizationId && r.RestaurantId == restaurantId, ct);
        if (restaurant is null)
        {
            return Results.NotFound();
        }

        AuthorizationResource resource = restaurantId is null
            ? new OrganizationAuthorizationResource(organizationId)
            : new RestaurantAuthorizationResource(restaurant.RestaurantId);
        if (!await resolver.HasOrganizationPermissionAsync(http.User, Restaurants, new(organizationId, resource), ct))
        {
            return Results.Forbid();
        }

        var name = Clean(request.Name);
        if (name is null or { Length: > 160 })
        {
            return Results.BadRequest(new { error = "Indica un nombre de restaurante de hasta 160 caracteres." });
        }

        if (await db.Restaurants.AnyAsync(r => r.OrganizationId == organizationId
            && r.Name == name && r.RestaurantId != restaurant.RestaurantId, ct))
        {
            return Results.Conflict(new { error = "Ya existe un restaurante con ese nombre en la organización." });
        }

        if (!request.IsActive && restaurantId is not null && await db.Branches.AnyAsync(b =>
            b.OrganizationId == organizationId && b.RestaurantId == restaurantId && b.Status == BranchStatus.Active, ct))
        {
            return Results.Conflict(new { error = "Desactiva primero las sucursales activas del restaurante." });
        }

        var before = restaurantId is null ? null : new { restaurant.Name, restaurant.Status };
        restaurant.Name = name;
        restaurant.Status = request.IsActive ? RestaurantStatus.Active : RestaurantStatus.Inactive;
        restaurant.UpdatedAtUtc = DateTime.UtcNow;
        if (restaurantId is null)
        {
            db.Restaurants.Add(restaurant);
        }

        Audit(db, tenant, restaurantId is null ? "restaurant.created" : "restaurant.updated",
            nameof(Restaurant), restaurant.RestaurantId, new { before, restaurant.Name, restaurant.Status });
        return Results.Ok(new { restaurant.RestaurantId });
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool ValidZone(string zone) =>
        zone.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var info)
        && (info.HasIanaId || zone == "UTC");

    internal static void Audit(NaacDbContext db, TenantContext tenant, string action, string subject,
        Guid id, object details) =>
        db.OrganizationAuditEvents.Add(new OrganizationAuditEvent
        {
            OrganizationId = tenant.OrganizationId!.Value,
            ActorUserId = tenant.UserId!.Value,
            ActionCode = action,
            SubjectType = subject,
            SubjectId = id,
            OccurredAtUtc = DateTime.UtcNow,
            DetailsJson = JsonSerializer.Serialize(details)
        });
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SettingsRequest(string? LegalName, string? CommercialName, string? TaxIdentifier, string? TimeZoneId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RestaurantRequest(string? Name, [property: JsonRequired] bool IsActive);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BranchRequest(string? Name, string? Address, string? TimeZoneId, Guid CityId,
    string? Reason, [property: JsonRequired] bool IsActive);
