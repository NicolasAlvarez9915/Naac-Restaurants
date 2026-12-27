using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    internal async Task<IResult> ApplyOrderDiscountAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId,
        Guid? orderLineId,
        decimal? percentage,
        string? expectedOrderVersion,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "discounts.apply", http);
        if (denial is not null) return denial;
        var canReadCustomers = await HasPermissionAsync(
            organizationId, branchId, "customers.read", Principal);
        if (!TryParseVersion(expectedOrderVersion, out var expectedVersion))
            return Results.BadRequest(new { error = "expectedOrderVersion debe contener 8 bytes de rowversion en Base64." });
        if (percentage.HasValue
            && (percentage <= 0m || percentage > 100m || decimal.Round(percentage.Value, 4) != percentage.Value))
        {
            return Results.BadRequest(new { error = "percentage debe ser mayor que 0, menor o igual a 100 y tener hasta 4 decimales." });
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var order = await LockOrderAsync(organizationId, restaurantId, branchId, orderId);
            if (order is null) return Results.NotFound();
            if (order.Status is not (OrderStatus.Open or OrderStatus.Submitted))
                return Results.Conflict(new { error = "No se pueden cambiar descuentos de un pedido terminal." });

            var lines = await LockOrderLinesAsync(
                organizationId, restaurantId, branchId, orderId);
            if (orderLineId.HasValue)
            {
                var targetLine = lines.SingleOrDefault(line => line.OrderLineId == orderLineId.Value);
                if (targetLine is null) return Results.NotFound();
                if (targetLine.Status == OrderLineStatus.Cancelled)
                    return Results.Conflict(new { error = "No se puede descontar una línea cancelada." });
            }

            var discounts = await db.OrderDiscounts.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderDiscount WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                        AND OrderId = {orderId}
                    """)
                .ToListAsync(Ct);
            if (await HasAnyPaymentsForOrderAsync(
                organizationId, restaurantId, branchId, orderId))
            {
                return Results.Conflict(new { error = "Los descuentos quedan bloqueados después del primer pago del pedido." });
            }

            var current = discounts.SingleOrDefault(discount =>
                discount.IsActive && discount.OrderLineId == orderLineId);
            if (percentage == current?.Percentage || !percentage.HasValue && current is null)
            {
                await transaction.CommitAsync(Ct);
                return Results.Ok(await FullResponseAsync(order, canReadCustomers));
            }
            if (!CryptographicOperations.FixedTimeEquals(order.Version, expectedVersion))
                return Results.Conflict(new { error = "El pedido cambió. Actualiza y vuelve a intentarlo." });

            var previousCalculation = OrderDiscountCalculations.Calculate(lines, discounts);
            var actorId = tenant.UserId!.Value;
            var now = UtcNow();
            OrderDiscountHistoryEventType eventType;
            decimal? previousPercentage;
            OrderDiscount? changedDiscount = current;
            if (percentage.HasValue)
            {
                if (changedDiscount is null)
                {
                    changedDiscount = new OrderDiscount
                    {
                        OrderDiscountId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        RestaurantId = restaurantId,
                        BranchId = branchId,
                        OrderId = orderId,
                        OrderLineId = orderLineId,
                        Percentage = percentage.Value,
                        IsActive = true,
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now,
                        CreatedByUserId = actorId,
                        UpdatedByUserId = actorId
                    };
                    db.OrderDiscounts.Add(changedDiscount);
                    discounts.Add(changedDiscount);
                    eventType = OrderDiscountHistoryEventType.Applied;
                    previousPercentage = null;
                }
                else
                {
                    eventType = OrderDiscountHistoryEventType.Changed;
                    previousPercentage = changedDiscount.Percentage;
                    changedDiscount.Percentage = percentage.Value;
                    changedDiscount.UpdatedAtUtc = now;
                    changedDiscount.UpdatedByUserId = actorId;
                }
            }
            else
            {
                eventType = OrderDiscountHistoryEventType.Removed;
                previousPercentage = current!.Percentage;
                current.IsActive = false;
                current.UpdatedAtUtc = now;
                current.UpdatedByUserId = actorId;
            }

            var nextCalculation = OrderDiscountCalculations.Calculate(lines, discounts);
            order.SubtotalAmount = nextCalculation.SubtotalAmount;
            order.DiscountAmount = nextCalculation.DiscountAmount;
            order.TotalAmount = nextCalculation.TotalAmount;
            order.PaymentStatus = order.TotalAmount == 0m
                ? OrderPaymentStatus.Paid
                : OrderPaymentStatus.Unpaid;
            order.UpdatedAtUtc = now;
            db.OrderDiscountHistory.Add(new OrderDiscountHistory
            {
                OrderDiscountHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                OrderId = orderId,
                OrderDiscountId = changedDiscount!.OrderDiscountId,
                OrderLineId = orderLineId,
                EventType = eventType,
                PreviousPercentage = previousPercentage,
                NewPercentage = percentage,
                DiscountAmountDelta = checked(nextCalculation.DiscountAmount
                    - previousCalculation.DiscountAmount),
                OccurredAtUtc = now,
                ActorUserId = actorId
            });

            await db.SaveChangesAsync(Ct);
            var response = await FullResponseAsync(order, canReadCustomers);
            await transaction.CommitAsync(Ct);
            return Results.Ok(response);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "El pedido cambió. Actualiza y vuelve a intentarlo." });
        }
        catch (SqlException exception) when (exception.Number is 1205 or 2601 or 2627)
        {
            return Results.Conflict(new { error = "El descuento coincidió con otra escritura. Actualiza y vuelve a intentarlo." });
        }
    }

    private async Task<bool> HasAnyPaymentsForOrderAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId)
    {
        var hasPayment = await db.Payments.AsNoTracking().AnyAsync(payment =>
            payment.OrganizationId == organizationId
            && payment.RestaurantId == restaurantId
            && payment.BranchId == branchId
            && payment.OrderId == orderId, Ct);
        if (hasPayment)
            return true;

        return await db.PaymentAllocations.AsNoTracking().AnyAsync(allocation =>
            allocation.OrganizationId == organizationId
            && allocation.RestaurantId == restaurantId
            && allocation.BranchId == branchId
            && allocation.OrderId == orderId, Ct);
    }

    private async Task<Dictionary<Guid, OrderDiscountCalculation>> CalculateOrdersAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        IReadOnlyCollection<Guid> orderIds,
        IReadOnlyCollection<OrderLine> lines)
    {
        var discounts = orderIds.Count == 0
            ? []
            : await db.OrderDiscounts.AsNoTracking()
                .Where(discount => discount.OrganizationId == organizationId
                    && discount.RestaurantId == restaurantId
                    && discount.BranchId == branchId
                    && orderIds.Contains(discount.OrderId)
                    && discount.IsActive)
                .ToListAsync(Ct);
        return orderIds.ToDictionary(
            orderId => orderId,
            orderId => OrderDiscountCalculations.Calculate(
                lines.Where(line => line.OrderId == orderId),
                discounts.Where(discount => discount.OrderId == orderId)));
    }

    private static bool TryParseVersion(string? value, out byte[] version)
    {
        version = [];
        if (string.IsNullOrWhiteSpace(value))
            return false;
        try
        {
            version = Convert.FromBase64String(value);
            return version.Length == 8;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
