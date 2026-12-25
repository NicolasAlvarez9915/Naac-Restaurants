using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Api.Organizations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Inventory;

internal static class InventoryEndpoints
{
    public static void MapInventoryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var organization = endpoints.MapGroup("/api/organizations/{organizationId:guid}")
            .RequireAuthorization()
            .AddEndpointFilter(OrganizationManagementEndpoints.SaveAtomicallyAsync);
        organization.MapGet("/inventory/context", (InventoryService service, HttpContext http, Guid organizationId) =>
            service.ContextAsync(http, organizationId));
        var items = organization.MapGroup("/inventory/items").AuthorizeInventory(false);
        items.MapGet("", (InventoryService service) => service.ItemsAsync());
        items.MapPost("", (InventoryService service, CreateItemRequest request) =>
            service.SaveItemAsync(null, request, true));
        items.MapPut("/{inventoryItemId:guid}", (InventoryService service, Guid inventoryItemId, UpdateItemRequest request) =>
            service.SaveItemAsync(inventoryItemId, request, request.IsActive));
        items.MapPost("/{inventoryItemId:guid}/units", (InventoryService service, Guid inventoryItemId, AddUnitRequest request) =>
            service.SaveUnitAsync(inventoryItemId, request.UnitOfMeasureId, request.BaseQuantityPerUnit, true, true));
        items.MapPut("/{inventoryItemId:guid}/units/{unitOfMeasureId:guid}",
            (InventoryService service, Guid inventoryItemId, Guid unitOfMeasureId, UpdateUnitRequest request) =>
                service.SaveUnitAsync(inventoryItemId, unitOfMeasureId, request.BaseQuantityPerUnit, request.IsActive, false));

        var product = organization.MapGroup("/restaurants/{restaurantId:guid}/inventory/products/{productId:guid}")
            .AuthorizeInventory(true);
        product.MapGet("/tracking", (InventoryService service) => service.TrackingAsync());
        product.MapPut("/tracking", (InventoryService service, TrackingRequest request) => service.SetTrackingAsync(request));
        var recipes = product.MapGroup("/recipes");
        recipes.MapGet("", (InventoryService service) => service.RecipesAsync());
        recipes.MapPost("", (InventoryService service, DraftRequest request) => service.CreateDraftAsync(request));
        recipes.MapGet("/{recipeId:guid}", (InventoryService service, Guid recipeId) => service.RecipeAsync(recipeId));
        recipes.MapPut("/{recipeId:guid}/lines", (InventoryService service, Guid recipeId, LinesRequest request) =>
            service.ReplaceLinesAsync(recipeId, request));
        recipes.MapPost("/{recipeId:guid}/activate", (InventoryService service, Guid recipeId, ActivationRequest request) =>
            service.ActivateAsync(recipeId, request.ExpectedVersion));
        organization.MapBranchInventory();
    }

    private static RouteGroupBuilder AuthorizeInventory(this RouteGroupBuilder group, bool productScope) =>
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var service = http.RequestServices.GetRequiredService<InventoryService>();
            var denial = await service.AuthorizeAsync(http, productScope);
            return denial ?? await next(context);
        });
}

internal sealed partial class InventoryService(NaacDbContext db, TenantContext tenant, PermissionResolver resolver)
{
    private Guid Org => tenant.OrganizationId!.Value;
    private Guid Actor => tenant.UserId!.Value;
    private Guid RestaurantId { get; set; }
    private Guid ProductId { get; set; }
    private CancellationToken Ct { get; set; }

    internal async Task<IResult?> AuthorizeAsync(HttpContext http, bool productScope)
    {
        Ct = http.RequestAborted;
        if (tenant.OrganizationId is null || tenant.UserId is null) return Results.Forbid();
        if (!productScope)
        {
            var permission = HttpMethods.IsGet(http.Request.Method) ? "inventory.read" : "inventory.record_movement";
            return await resolver.HasOrganizationPermissionAsync(http.User, permission,
                new(Org, new OrganizationAuthorizationResource(Org)), Ct) ? null : Results.Forbid();
        }

        if (!Guid.TryParse(http.GetRouteValue("restaurantId")?.ToString(), out var restaurantId)
            || !Guid.TryParse(http.GetRouteValue("productId")?.ToString(), out var productId)) return Results.NotFound();
        RestaurantId = restaurantId;
        ProductId = productId;
        var status = await db.Restaurants.AsNoTracking()
            .Where(r => r.OrganizationId == Org && r.RestaurantId == RestaurantId)
            .Select(r => (RestaurantStatus?)r.Status).SingleOrDefaultAsync(Ct);
        if (status is null) return Results.NotFound();
        if (!await resolver.HasOrganizationPermissionAsync(http.User, "recipes.manage",
            new(Org, new RestaurantAuthorizationResource(RestaurantId)), Ct)) return Results.Forbid();
        if (status != RestaurantStatus.Active) return Conflict("El restaurante está inactivo.");
        return await db.Products.AsNoTracking().AnyAsync(p => p.OrganizationId == Org &&
            p.RestaurantId == RestaurantId && p.ProductId == ProductId, Ct) ? null : Results.NotFound();
    }

    private IQueryable<T> Entries<T>() where T : class, IInventoryEntry =>
        db.Set<T>().Where(x => x.OrganizationId == Org);

    private void Audit(string action, string type, Guid id, object details) =>
        OrganizationManagementEndpoints.Audit(db, tenant, $"inventory.{action}", type, id, details);

    private static IResult Invalid(string error) => Results.BadRequest(new { error });
    private static IResult Conflict(string error) => Results.Conflict(new { error });
    private static IResult Stale() => Conflict("La versión cambió. Actualiza los datos antes de reintentar.");
    private static bool ValidDecimal(decimal value, int scale) =>
        value > 0 && decimal.Round(value, scale) == value &&
        value < (scale == 9 ? 10000000000m : 10000000000000m);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal record CreateItemRequest(string? Name, string? Description, string? ItemKind,
    [property: JsonRequired] Guid BaseUnitOfMeasureId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UpdateItemRequest(string? Name, string? Description, string? ItemKind,
    Guid BaseUnitOfMeasureId, [property: JsonRequired] bool IsActive)
    : CreateItemRequest(Name, Description, ItemKind, BaseUnitOfMeasureId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AddUnitRequest([property: JsonRequired] Guid UnitOfMeasureId, decimal BaseQuantityPerUnit);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UpdateUnitRequest(decimal BaseQuantityPerUnit, [property: JsonRequired] bool IsActive);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record TrackingRequest(string? TrackingMode, [property: JsonRequired] Guid? DirectInventoryItemId,
    [property: JsonRequired] byte[]? ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record DraftRequest(string? Name);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RecipeLineRequest([property: JsonRequired] Guid InventoryItemId,
    [property: JsonRequired] Guid UnitOfMeasureId, decimal Quantity, [property: JsonRequired] int DisplayOrder);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record LinesRequest([property: JsonRequired] byte[]? ExpectedVersion, RecipeLineRequest[]? Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ActivationRequest([property: JsonRequired] byte[]? ExpectedVersion);
