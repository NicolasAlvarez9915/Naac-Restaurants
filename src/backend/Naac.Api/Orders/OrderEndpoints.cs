using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Orders;

internal static class OrderEndpoints
{
    internal static void MapOrderEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var branch = endpoints.MapGroup(
                "/api/organizations/{organizationId:guid}/restaurants/{restaurantId:guid}/branches/{branchId:guid}/orders")
            .RequireAuthorization();

        branch.MapGet("", (OrderService service, Guid organizationId, Guid restaurantId, Guid branchId,
            Guid? cursor, int? limit, HttpContext http) =>
            service.ListAsync(organizationId, restaurantId, branchId, cursor, limit, http));
        branch.MapGet("/{orderId:guid}", (OrderService service, Guid organizationId, Guid restaurantId,
            Guid branchId, Guid orderId, HttpContext http) =>
            service.DetailAsync(organizationId, restaurantId, branchId, orderId, http));
        branch.MapPost("", (OrderService service, Guid organizationId, Guid restaurantId, Guid branchId,
            CreateOrderRequest request, HttpContext http) =>
            service.CreateAsync(organizationId, restaurantId, branchId, request, http));
    }
}

internal sealed partial class OrderService(
    NaacDbContext db,
    TenantContext tenant,
    PermissionResolver resolver)
{
    private Guid OrganizationId => tenant.OrganizationId!.Value;
    private Guid RestaurantId { get; set; }
    private Guid BranchId { get; set; }
    private ClaimsPrincipal Principal { get; set; } = null!;
    private CancellationToken Ct { get; set; }

    internal async Task<IResult> ListAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid? cursor,
        int? limit,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "orders.read", http);
        if (denial is not null) return denial;

        var pageSize = Math.Clamp(limit ?? 50, 1, 100);
        long? beforeOrderNumber = null;
        if (cursor.HasValue)
        {
            beforeOrderNumber = await db.Orders.AsNoTracking()
                .Where(order => order.OrganizationId == organizationId
                    && order.RestaurantId == restaurantId
                    && order.BranchId == branchId
                    && order.OrderId == cursor.Value)
                .Select(order => (long?)order.OrderNumber)
                .SingleOrDefaultAsync(Ct);
            if (beforeOrderNumber is null)
                return Results.BadRequest(new { error = "El cursor no corresponde a un pedido de esta sucursal." });
        }

        var canReadCustomers = await HasPermissionAsync(
            organizationId, branchId, "customers.read", Principal);
        var query = db.Orders.AsNoTracking().Where(order =>
            order.OrganizationId == organizationId
            && order.RestaurantId == restaurantId
            && order.BranchId == branchId);
        if (beforeOrderNumber.HasValue)
            query = query.Where(order => order.OrderNumber < beforeOrderNumber.Value);

        var orders = await query.OrderByDescending(order => order.OrderNumber)
            .ThenByDescending(order => order.OrderId)
            .Take(pageSize + 1)
            .ToListAsync(Ct);
        var hasMore = orders.Count > pageSize;
        if (hasMore) orders.RemoveAt(pageSize);

        var items = orders.Select(order => Header(order, canReadCustomers, null)).ToArray();
        return Results.Ok(new
        {
            items,
            nextCursor = hasMore && orders.Count > 0 ? orders[^1].OrderId : (Guid?)null
        });
    }

    internal async Task<IResult> DetailAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "orders.read", http);
        if (denial is not null) return denial;

        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(row =>
            row.OrganizationId == organizationId
            && row.RestaurantId == restaurantId
            && row.BranchId == branchId
            && row.OrderId == orderId, Ct);
        if (order is null) return Results.NotFound();

        var canReadCustomers = await HasPermissionAsync(
            organizationId, branchId, "customers.read", Principal);
        return Results.Ok(await FullResponseAsync(order, canReadCustomers));
    }

    private async Task<IResult?> AuthorizeBranchAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        string permission,
        HttpContext http)
    {
        Ct = http.RequestAborted;
        Principal = http.User;
        if (tenant.UserId is null || tenant.OrganizationId != organizationId)
            return Results.Forbid();

        var scope = await (
            from branch in db.Branches.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on new { branch.OrganizationId, branch.RestaurantId }
                equals new { restaurant.OrganizationId, restaurant.RestaurantId }
            where branch.OrganizationId == organizationId
                && branch.RestaurantId == restaurantId
                && branch.BranchId == branchId
            select new { BranchStatus = branch.Status, RestaurantStatus = restaurant.Status })
            .SingleOrDefaultAsync(Ct);
        if (scope is null) return Results.NotFound();

        if (!await HasPermissionAsync(organizationId, branchId, permission, Principal))
            return Results.Forbid();
        if (scope.BranchStatus != BranchStatus.Active
            || scope.RestaurantStatus != RestaurantStatus.Active)
            return Results.Conflict(new { error = "La sucursal y su restaurante deben estar activos." });

        RestaurantId = restaurantId;
        BranchId = branchId;
        return null;
    }

    private Task<bool> HasPermissionAsync(
        Guid organizationId,
        Guid branchId,
        string permission,
        ClaimsPrincipal principal) =>
        resolver.HasOrganizationPermissionAsync(
            principal,
            permission,
            new(organizationId, new BranchAuthorizationResource(branchId)),
            Ct);

    private static OrderResponse Header(Order order, bool canReadCustomers, IReadOnlyList<OrderLineResponse>? lines) =>
        new(
            order.OrderId,
            order.OrderNumber,
            order.Channel.ToString(),
            order.Status.ToString(),
            order.PaymentStatus.ToString(),
            canReadCustomers ? order.CustomerId : null,
            order.CustomerId is not null,
            order.CurrencyCode,
            order.SubtotalAmount,
            order.TotalAmount,
            order.Note,
            DateTime.SpecifyKind(order.CreatedAtUtc, DateTimeKind.Utc),
            lines);

    private async Task<OrderResponse> FullResponseAsync(Order order, bool canReadCustomers)
    {
        var lines = await db.OrderLines.AsNoTracking()
            .Where(line => line.OrganizationId == order.OrganizationId
                && line.RestaurantId == order.RestaurantId
                && line.OrderId == order.OrderId)
            .OrderBy(line => line.CreatedAtUtc)
            .ThenBy(line => line.OrderLineId)
            .ToListAsync(Ct);
        var lineIds = lines.Select(line => line.OrderLineId).ToArray();
        var modifiers = await db.OrderLineModifiers.AsNoTracking()
            .Where(modifier => modifier.OrganizationId == order.OrganizationId
                && modifier.RestaurantId == order.RestaurantId
                && modifier.OrderId == order.OrderId
                && lineIds.Contains(modifier.OrderLineId))
            .OrderBy(modifier => modifier.GroupNameSnapshot)
            .ThenBy(modifier => modifier.OptionNameSnapshot)
            .ThenBy(modifier => modifier.OrderLineModifierId)
            .ToListAsync(Ct);
        var byLine = modifiers.ToLookup(modifier => modifier.OrderLineId);
        var details = lines.Select(line => new OrderLineResponse(
            line.OrderLineId,
            line.ProductId,
            line.ProductVariantId,
            line.ProductNameSnapshot,
            line.VariantNameSnapshot,
            line.Quantity,
            line.UnitAmount,
            line.LineTotalAmount,
            line.Note,
            line.Status.ToString(),
            byLine[line.OrderLineId].Select(modifier => new OrderLineModifierResponse(
                modifier.ModifierGroupId,
                modifier.ModifierOptionId,
                modifier.GroupNameSnapshot,
                modifier.OptionNameSnapshot,
                modifier.UnitAmount)).ToArray())).ToArray();
        return Header(order, canReadCustomers, details);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateOrderRequest(
    [property: JsonRequired] string? Channel,
    Guid? CustomerId,
    string? Note,
    [property: JsonRequired] Guid IdempotencyKey,
    [property: JsonRequired] CreateOrderLineRequest[]? Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateOrderLineRequest(
    [property: JsonRequired] Guid ProductId,
    Guid? ProductVariantId,
    [property: JsonRequired] int Quantity,
    string? Note,
    [property: JsonRequired] Guid[]? ModifierOptionIds);

internal sealed record OrderResponse(
    Guid OrderId,
    long OrderNumber,
    string Channel,
    string Status,
    string PaymentStatus,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? CustomerId,
    bool HasCustomer,
    string CurrencyCode,
    decimal SubtotalAmount,
    decimal TotalAmount,
    string? Note,
    DateTime CreatedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<OrderLineResponse>? Lines);

internal sealed record OrderLineResponse(
    Guid OrderLineId,
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string? VariantName,
    int Quantity,
    decimal UnitAmount,
    decimal LineTotalAmount,
    string? Note,
    string Status,
    IReadOnlyList<OrderLineModifierResponse> Modifiers);

internal sealed record OrderLineModifierResponse(
    Guid ModifierGroupId,
    Guid ModifierOptionId,
    string GroupName,
    string OptionName,
    decimal UnitAmount);
