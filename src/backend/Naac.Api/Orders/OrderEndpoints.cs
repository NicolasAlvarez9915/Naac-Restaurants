using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Naac.Api.Authorization;
using Naac.Api.Catalog;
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
        var payments = endpoints.MapGroup(
                "/api/organizations/{organizationId:guid}/restaurants/{restaurantId:guid}/branches/{branchId:guid}/payments")
            .RequireAuthorization();

        payments.MapGet("/{paymentId:guid}/refund-context", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid paymentId,
            HttpContext http) => service.PaymentRefundContextAsync(
                organizationId, restaurantId, branchId, paymentId, http));
        payments.MapPost("/{paymentId:guid}/refunds", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid paymentId,
            [FromBody] RecordPaymentRefundRequest request,
            HttpContext http) => service.RecordPaymentRefundAsync(
                organizationId, restaurantId, branchId, paymentId, request, http));

        branch.MapGet("", (OrderService service, Guid organizationId, Guid restaurantId, Guid branchId,
            Guid? cursor, int? limit, HttpContext http) =>
            service.ListAsync(organizationId, restaurantId, branchId, cursor, limit, http));
        branch.MapGet("/customers", (OrderService service, Guid organizationId, Guid restaurantId,
            Guid branchId, string? q, HttpContext http) =>
            service.CustomersAsync(organizationId, restaurantId, branchId, q, http));
        branch.MapGet("/{orderId:guid}", (OrderService service, Guid organizationId, Guid restaurantId,
            Guid branchId, Guid orderId, HttpContext http) =>
            service.DetailAsync(organizationId, restaurantId, branchId, orderId, http));
        branch.MapPut("/{orderId:guid}/discount", (
            OrderService service, Guid organizationId, Guid restaurantId, Guid branchId, Guid orderId,
            [FromBody] ApplyOrderDiscountRequest request, HttpContext http) =>
            service.ApplyOrderDiscountAsync(organizationId, restaurantId, branchId, orderId,
                null, request.Percentage, request.ExpectedVersion, http));
        branch.MapDelete("/{orderId:guid}/discount", (
            OrderService service, Guid organizationId, Guid restaurantId, Guid branchId, Guid orderId,
            [FromBody] RemoveOrderDiscountRequest request, HttpContext http) =>
            service.ApplyOrderDiscountAsync(organizationId, restaurantId, branchId, orderId,
                null, null, request.ExpectedVersion, http));
        branch.MapPut("/{orderId:guid}/lines/{orderLineId:guid}/discount", (
            OrderService service, Guid organizationId, Guid restaurantId, Guid branchId,
            Guid orderId, Guid orderLineId, [FromBody] ApplyLineOrderDiscountRequest request, HttpContext http) =>
            service.ApplyOrderDiscountAsync(organizationId, restaurantId, branchId, orderId,
                orderLineId, request.Percentage, request.ExpectedOrderVersion, http));
        branch.MapDelete("/{orderId:guid}/lines/{orderLineId:guid}/discount", (
            OrderService service, Guid organizationId, Guid restaurantId, Guid branchId,
            Guid orderId, Guid orderLineId, [FromBody] RemoveLineOrderDiscountRequest request, HttpContext http) =>
            service.ApplyOrderDiscountAsync(organizationId, restaurantId, branchId, orderId,
                orderLineId, null, request.ExpectedOrderVersion, http));
        branch.MapGet("/{orderId:guid}/payment-summary", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid orderId,
            HttpContext http) => service.OrderPaymentSummaryAsync(
                organizationId, restaurantId, branchId, orderId, http));
        branch.MapPost("/{orderId:guid}/payments", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid orderId,
            RecordPaymentRequest request,
            HttpContext http) => service.RecordCounterPaymentAsync(
                organizationId, restaurantId, branchId, orderId, request, http));
        branch.MapGet("/sale-catalog", async (CatalogService catalog, HttpContext http) =>
        {
            var denial = await catalog.AuthorizeAsync(http, "orders.create");
            return denial ?? await catalog.SaleAsync();
        });
        branch.MapGet("/delivery-correction-catalog", async (
            CatalogService catalog,
            Guid organizationId,
            HttpContext http) =>
        {
            var denial = await catalog.AuthorizeAsync(
                http, "orders.correct_delivery_error", organizationId);
            return denial ?? await catalog.SaleAsync();
        });
        branch.MapPost("", (OrderService service, Guid organizationId, Guid restaurantId, Guid branchId,
            CreateOrderRequest request, HttpContext http) =>
            service.CreateAsync(organizationId, restaurantId, branchId, request, http));
        branch.MapPost("/{orderId:guid}/submit", (OrderService service, Guid organizationId, Guid restaurantId,
            Guid branchId, Guid orderId, SubmitOrderRequest request, HttpContext http) =>
            service.SubmitAsync(organizationId, restaurantId, branchId, orderId, request, http));
        branch.MapPost("/{orderId:guid}/lines/{orderLineId:guid}/cancel", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid orderId,
            Guid orderLineId,
            CancelOrderLineRequest request,
            HttpContext http) =>
            service.CancelLineAsync(
                organizationId, restaurantId, branchId, orderId, orderLineId, request, http));
        branch.MapPost("/{orderId:guid}/lines/{orderLineId:guid}/delivery-corrections", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid orderId,
            Guid orderLineId,
            CreateDeliveryCorrectionRequest request,
            HttpContext http) =>
            service.CorrectDeliveryAsync(
                organizationId, restaurantId, branchId, orderId, orderLineId, request, http));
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

        var orderIds = orders.Select(order => order.OrderId).ToArray();
        var tableSessionIds = orderIds.Length == 0
            ? new Dictionary<Guid, Guid>()
            : await db.TableSessionOrders.AsNoTracking()
                .Where(link => link.OrganizationId == organizationId
                    && link.RestaurantId == restaurantId
                    && link.BranchId == branchId
                    && orderIds.Contains(link.OrderId))
                .ToDictionaryAsync(link => link.OrderId, link => link.TableSessionId, Ct);
        var discountPercentages = orderIds.Length == 0
            ? new Dictionary<Guid, decimal>()
            : await db.OrderDiscounts.AsNoTracking()
                .Where(discount => discount.OrganizationId == organizationId
                    && discount.RestaurantId == restaurantId
                    && discount.BranchId == branchId
                    && orderIds.Contains(discount.OrderId)
                    && discount.IsActive
                    && discount.OrderLineId == null)
                .ToDictionaryAsync(discount => discount.OrderId, discount => discount.Percentage, Ct);
        var items = orders.Select(order => Header(
            order,
            canReadCustomers,
            null,
            tableSessionIds.TryGetValue(order.OrderId, out var tableSessionId) ? tableSessionId : null,
            discountPercentages.GetValueOrDefault(order.OrderId)))
            .ToArray();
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

    private static OrderResponse Header(
        Order order,
        bool canReadCustomers,
        IReadOnlyList<OrderLineResponse>? lines,
        Guid? tableSessionId,
        decimal? discountPercentage) =>
        new(
            order.OrderId,
            order.OrderNumber,
            order.Channel.ToString(),
            tableSessionId,
            order.Status.ToString(),
            order.PaymentStatus.ToString(),
            canReadCustomers ? order.CustomerId : null,
            order.CustomerId is not null,
            order.CurrencyCode,
            order.SubtotalAmount,
            order.DiscountAmount,
            order.TotalAmount,
            discountPercentage,
            Convert.ToBase64String(order.Version),
            order.Note,
            DateTime.SpecifyKind(order.CreatedAtUtc, DateTimeKind.Utc),
            lines);

    private async Task<OrderResponse> FullResponseAsync(Order order, bool canReadCustomers)
    {
        var tableSessionId = await db.TableSessionOrders.AsNoTracking()
            .Where(link => link.OrganizationId == order.OrganizationId
                && link.RestaurantId == order.RestaurantId
                && link.BranchId == order.BranchId
                && link.OrderId == order.OrderId)
            .Select(link => (Guid?)link.TableSessionId)
            .SingleOrDefaultAsync(Ct);
        var lines = await db.OrderLines.AsNoTracking()
            .Where(line => line.OrganizationId == order.OrganizationId
                && line.RestaurantId == order.RestaurantId
                && line.OrderId == order.OrderId)
            .OrderBy(line => line.CreatedAtUtc)
            .ThenBy(line => line.OrderLineId)
            .ToListAsync(Ct);
        var discounts = await db.OrderDiscounts.AsNoTracking()
            .Where(discount => discount.OrganizationId == order.OrganizationId
                && discount.RestaurantId == order.RestaurantId
                && discount.BranchId == order.BranchId
                && discount.OrderId == order.OrderId
                && discount.IsActive)
            .ToListAsync(Ct);
        var calculation = OrderDiscountCalculations.Calculate(lines, discounts);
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
        var kitchenTicketIds = await db.KitchenTicketLines.AsNoTracking()
            .Where(ticketLine => ticketLine.OrganizationId == order.OrganizationId
                && ticketLine.RestaurantId == order.RestaurantId
                && ticketLine.OrderId == order.OrderId
                && lineIds.Contains(ticketLine.OrderLineId))
            .ToDictionaryAsync(ticketLine => ticketLine.OrderLineId, ticketLine => ticketLine.KitchenTicketId, Ct);
        var deliveryCorrections = await db.OrderDeliveryCorrections.AsNoTracking()
            .Where(correction => correction.OrganizationId == order.OrganizationId
                && correction.RestaurantId == order.RestaurantId
                && correction.OrderId == order.OrderId)
            .ToListAsync(Ct);
        var correctionsByLine = deliveryCorrections
            .SelectMany(correction => new[]
            {
                (LineId: correction.OriginalOrderLineId, Correction: correction),
                (LineId: correction.ReplacementOrderLineId, Correction: correction)
            })
            .ToLookup(item => item.LineId, item => item.Correction);
        var details = lines.Select(line =>
        {
            var amounts = calculation.Lines[line.OrderLineId];
            return new OrderLineResponse(
                line.OrderLineId,
                line.ProductId,
                line.ProductVariantId,
                line.ProductNameSnapshot,
                line.VariantNameSnapshot,
                line.Quantity,
                line.UnitAmount,
                line.LineTotalAmount,
                amounts.ProductDiscountPercentage,
                amounts.OrderDiscountPercentage,
                amounts.DiscountAmount,
                amounts.NetUnitAmount,
                amounts.NetAmount,
                line.Note,
                line.Status.ToString(),
                kitchenTicketIds.TryGetValue(line.OrderLineId, out var ticketId) ? ticketId : null,
                byLine[line.OrderLineId].Select(modifier => new OrderLineModifierResponse(
                    modifier.ModifierGroupId,
                    modifier.ModifierOptionId,
                    modifier.GroupNameSnapshot,
                    modifier.OptionNameSnapshot,
                    modifier.UnitAmount)).ToArray(),
                correctionsByLine[line.OrderLineId].Select(correction =>
                    new DeliveryCorrectionLinkResponse(
                        correction.OrderDeliveryCorrectionId,
                        correction.OriginalOrderLineId,
                        correction.ReplacementOrderLineId,
                        correction.ActualDeliveredProductId,
                        correction.ActualDeliveredProductVariantId,
                        correction.ActualDeliveredProductNameSnapshot,
                        correction.ActualDeliveredVariantNameSnapshot,
                        correction.ReasonCode,
                        correction.ReasonText)).ToArray());
        }).ToArray();
        return Header(order, canReadCustomers, details, tableSessionId, calculation.OrderDiscountPercentage);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateOrderRequest(
    [property: JsonRequired] string? Channel,
    Guid? CustomerId,
    string? Note,
    [property: JsonRequired] Guid IdempotencyKey,
    [property: JsonRequired] CreateOrderLineRequest[]? Lines,
    Guid? TableSessionId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateOrderLineRequest(
    [property: JsonRequired] Guid ProductId,
    Guid? ProductVariantId,
    [property: JsonRequired] int Quantity,
    string? Note,
    [property: JsonRequired] Guid[]? ModifierOptionIds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ApplyOrderDiscountRequest(
    [property: JsonRequired] decimal Percentage,
    [property: JsonRequired] string? ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RemoveOrderDiscountRequest(
    [property: JsonRequired] string? ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ApplyLineOrderDiscountRequest(
    [property: JsonRequired] decimal Percentage,
    [property: JsonRequired] string? ExpectedOrderVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RemoveLineOrderDiscountRequest(
    [property: JsonRequired] string? ExpectedOrderVersion);

internal sealed record OrderResponse(
    Guid OrderId,
    long OrderNumber,
    string Channel,
    Guid? TableSessionId,
    string Status,
    string PaymentStatus,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? CustomerId,
    bool HasCustomer,
    string CurrencyCode,
    decimal SubtotalAmount,
    decimal DiscountAmount,
    decimal TotalAmount,
    decimal? DiscountPercentage,
    string Version,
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
    decimal? DiscountPercentage,
    decimal? OrderDiscountPercentage,
    decimal DiscountAmount,
    decimal NetUnitAmount,
    decimal NetTotalAmount,
    string? Note,
    string Status,
    Guid? KitchenTicketId,
    IReadOnlyList<OrderLineModifierResponse> Modifiers,
    IReadOnlyList<DeliveryCorrectionLinkResponse> DeliveryCorrections);

internal sealed record DeliveryCorrectionLinkResponse(
    Guid CorrectionId,
    Guid OriginalOrderLineId,
    Guid ReplacementOrderLineId,
    Guid ActualDeliveredProductId,
    Guid? ActualDeliveredProductVariantId,
    string ActualDeliveredProductName,
    string? ActualDeliveredVariantName,
    string ReasonCode,
    string? ReasonText);

internal sealed record OrderLineModifierResponse(
    Guid ModifierGroupId,
    Guid ModifierOptionId,
    string GroupName,
    string OptionName,
    decimal UnitAmount);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SubmitOrderRequest([property: JsonRequired] Guid IdempotencyKey);
