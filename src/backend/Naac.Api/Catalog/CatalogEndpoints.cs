using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Api.Organizations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Catalog;

internal static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var organization = endpoints.MapGroup("/api/organizations/{organizationId:guid}")
            .RequireAuthorization()
            .AddEndpointFilter(OrganizationManagementEndpoints.SaveAtomicallyAsync);
        organization.MapGet("/catalog/context", (CatalogService service, HttpContext http) =>
            service.ContextAsync(http));
        var root = organization.MapGroup("/restaurants/{restaurantId:guid}");
        var admin = root.MapGroup("/catalog").WithPermission("catalog.products.manage");
        admin.MapGet("/categories", (CatalogService service) => service.CategoriesAsync());
        admin.MapPost("/categories", (CatalogService service, DefinitionRequest request) =>
            service.SaveCategoryAsync(null, request));
        admin.MapPut("/categories/{categoryId:guid}", (CatalogService service, Guid categoryId, DefinitionRequest request) =>
            service.SaveCategoryAsync(categoryId, request));
        admin.MapGet("/products", (CatalogService service, Guid? categoryId, bool? isActive) =>
            service.ProductsAsync(categoryId, isActive));
        admin.MapPost("/products", (CatalogService service, ProductRequest request) =>
            service.SaveProductAsync(null, request));
        admin.MapPut("/products/{productId:guid}", (CatalogService service, Guid productId, ProductRequest request) =>
            service.SaveProductAsync(productId, request));
        var product = admin.MapGroup("/products/{productId:guid}");
        product.MapGet("/variants", (CatalogService service, Guid productId) => service.VariantsAsync(productId));
        product.MapPost("/variants", (CatalogService service, Guid productId, ItemRequest request) =>
            service.SaveVariantAsync(productId, null, request));
        product.MapPut("/variants/{variantId:guid}", (CatalogService service, Guid productId, Guid variantId, ItemRequest request) =>
            service.SaveVariantAsync(productId, variantId, request));
        product.MapGet("/modifier-groups", (CatalogService service, Guid productId) => service.RulesAsync(productId));
        product.MapPut("/modifier-groups/{groupId:guid}", (CatalogService service, Guid productId, Guid groupId, RuleRequest request) =>
            service.SaveRuleAsync(productId, groupId, request));
        admin.MapGet("/modifier-groups", (CatalogService service) => service.GroupsAsync());
        admin.MapPost("/modifier-groups", (CatalogService service, DefinitionRequest request) =>
            service.SaveGroupAsync(null, request));
        admin.MapPut("/modifier-groups/{groupId:guid}", (CatalogService service, Guid groupId, DefinitionRequest request) =>
            service.SaveGroupAsync(groupId, request));
        var group = admin.MapGroup("/modifier-groups/{groupId:guid}");
        group.MapGet("/options", (CatalogService service, Guid groupId) => service.OptionsAsync(groupId));
        group.MapPost("/options", (CatalogService service, Guid groupId, ItemRequest request) =>
            service.SaveOptionAsync(groupId, null, request));
        group.MapPut("/options/{optionId:guid}", (CatalogService service, Guid groupId, Guid optionId, ItemRequest request) =>
            service.SaveOptionAsync(groupId, optionId, request));

        var branch = root.MapGroup("/branches/{branchId:guid}/catalog");
        branch.MapGroup("").WithPermission("catalog.read")
            .MapGet("", (CatalogService service) => service.SaleAsync());
        var availability = branch.MapGroup("/products").WithPermission("catalog.availability.manage");
        availability.MapGet("", (CatalogService service) => service.PublicationsAsync());
        availability.MapPost("/{productId:guid}", (CatalogService service, Guid productId, ConfigureRequest request) =>
            service.ConfigureAsync(productId));
        availability.MapPut("/{productId:guid}", (CatalogService service, Guid productId, PublicationRequest request) =>
            service.UpdatePublicationAsync(productId, request));

        var pricing = branch.MapGroup("").WithPermission("catalog.prices.manage");
        pricing.MapGet("/price-products", (CatalogService service) => service.PriceProductsAsync());
        var prices = pricing.MapGroup("/products/{productId:guid}");
        prices.MapGet("/prices", (CatalogService service, Guid productId) => service.PricesAsync(productId));
        prices.MapPut("/prices/base", (CatalogService service, Guid productId, PriceRequest request) =>
            service.SetPriceAsync(productId, null, request));
        prices.MapPut("/prices/variants/{variantId:guid}",
            (CatalogService service, Guid productId, Guid variantId, PriceRequest request) =>
                service.SetPriceAsync(productId, variantId, request));
        prices.MapGet("/option-prices", (CatalogService service, Guid productId) => service.OptionPricesAsync(productId));
        prices.MapPut("/modifier-groups/{groupId:guid}/options/{optionId:guid}/price",
            (CatalogService service, Guid productId, Guid groupId, Guid optionId, PriceRequest request) =>
                service.SetOptionPriceAsync(productId, groupId, optionId, request));
    }

    private static RouteGroupBuilder WithPermission(this RouteGroupBuilder group, string permission) =>
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var service = http.RequestServices.GetRequiredService<CatalogService>();
            var denial = await service.AuthorizeAsync(http, permission);
            return denial ?? await next(context);
        });
}

internal sealed partial class CatalogService(NaacDbContext db, TenantContext tenant, PermissionResolver resolver)
{
    private Guid OrganizationId => tenant.OrganizationId!.Value;
    private Guid RestaurantId { get; set; }
    private Guid BranchId { get; set; }
    private CancellationToken Ct { get; set; }

    internal async Task<IResult?> AuthorizeAsync(
        HttpContext http,
        string permission,
        Guid? expectedOrganizationId = null)
    {
        Ct = http.RequestAborted;
        if (tenant.UserId is null || tenant.OrganizationId is null
            || expectedOrganizationId.HasValue && tenant.OrganizationId.Value != expectedOrganizationId.Value
            || !Guid.TryParse(http.GetRouteValue("restaurantId")?.ToString(), out var restaurantId))
        {
            return Results.Forbid();
        }

        RestaurantId = restaurantId;
        var restaurant = await db.Restaurants.AsNoTracking().SingleOrDefaultAsync(r =>
            r.OrganizationId == OrganizationId && r.RestaurantId == restaurantId, Ct);
        if (restaurant is null) return Results.NotFound();
        AuthorizationResource resource = new RestaurantAuthorizationResource(restaurantId);
        var active = restaurant.Status == RestaurantStatus.Active;
        if (permission != "catalog.products.manage")
        {
            if (!Guid.TryParse(http.GetRouteValue("branchId")?.ToString(), out var branchId)) return Results.NotFound();
            var branch = await db.Branches.AsNoTracking().SingleOrDefaultAsync(b =>
                b.OrganizationId == OrganizationId && b.RestaurantId == restaurantId && b.BranchId == branchId, Ct);
            if (branch is null) return Results.NotFound();
            BranchId = branchId;
            resource = new BranchAuthorizationResource(branchId);
            active &= branch.Status == BranchStatus.Active;
        }

        if (!await resolver.HasOrganizationPermissionAsync(http.User, permission, new(OrganizationId, resource), Ct))
        {
            return Results.Forbid();
        }

        return active ? null : Conflict("El restaurante y la sucursal deben estar activos.");
    }

    private IQueryable<T> Entries<T>() where T : class, ICatalogEntry =>
        db.Set<T>().Where(x => x.OrganizationId == OrganizationId && x.RestaurantId == RestaurantId);

    private T Add<T>(T entry) where T : class, ICatalogEntry
    {
        entry.OrganizationId = OrganizationId;
        entry.RestaurantId = RestaurantId;
        db.Add(entry);
        return entry;
    }

    private void Audit(string action, string type, Guid id, object details) =>
        OrganizationManagementEndpoints.Audit(db, tenant, $"catalog.{action}", type, id,
            new { RestaurantId, details });

    private static IResult Invalid(string error) => Results.BadRequest(new { error });
    private static IResult Conflict(string error) => Results.Conflict(new { error });
    private static DateTime Now() => DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).UtcDateTime;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record DefinitionRequest(string? Name, string? Description, [property: JsonRequired] int DisplayOrder,
    [property: JsonRequired] bool IsActive);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProductRequest([property: JsonRequired] Guid CategoryId, string? Name, string? Description,
    [property: JsonRequired] int DisplayOrder, [property: JsonRequired] bool IsActive);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ItemRequest(string? Name, [property: JsonRequired] int DisplayOrder, [property: JsonRequired] bool IsActive);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RuleRequest([property: JsonRequired] short MinimumSelections,
    [property: JsonRequired] short MaximumSelections, [property: JsonRequired] int DisplayOrder);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ConfigureRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PublicationRequest([property: JsonRequired] bool IsEnabled, string? AvailabilityStatus);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PriceRequest([property: JsonRequired] decimal Amount, [property: JsonRequired] Guid? ExpectedPriceId);
