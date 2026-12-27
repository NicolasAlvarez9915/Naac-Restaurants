using System.Data;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Organizations;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    private static readonly HashSet<string> LineCancellationReasonCodes =
    [
        "CUSTOMER_REQUEST",
        "DUPLICATE_ORDER",
        "ITEM_UNAVAILABLE",
        "ORDER_ENTRY_ERROR",
        "PAYMENT_ISSUE",
        "OPERATIONAL_ISSUE",
        "RESTAURANT_DELIVERY_ERROR",
        "SAFETY_OR_FRAUD",
        "OTHER"
    ];

    internal async Task<IResult> CancelLineAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId,
        Guid orderLineId,
        CancelOrderLineRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "orders.cancel_unserved_lines", http);
        if (denial is not null) return denial;

        var reasonCode = request.ReasonCode;
        var reasonText = CleanCancellationText(request.ReasonText);
        if (reasonCode is null || !LineCancellationReasonCodes.Contains(reasonCode)
            || reasonText is { Length: > 500 }
            || reasonCode == "OTHER" && reasonText is null)
        {
            return Results.BadRequest(new
            {
                error = "Indica una categoría válida y un texto de hasta 500 caracteres; OTHER requiere descripción."
            });
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);

            var activeScope = await (
                from branch in db.Branches.AsNoTracking()
                join restaurant in db.Restaurants.AsNoTracking()
                    on new { branch.OrganizationId, branch.RestaurantId }
                    equals new { restaurant.OrganizationId, restaurant.RestaurantId }
                where branch.OrganizationId == organizationId
                    && branch.RestaurantId == restaurantId
                    && branch.BranchId == branchId
                    && branch.Status == BranchStatus.Active
                    && restaurant.Status == RestaurantStatus.Active
                select branch.BranchId).AnyAsync(Ct);
            if (!activeScope)
                return Results.Conflict(new { error = "La sucursal y su restaurante deben estar activos." });

            var tableSessionId = await db.TableSessionOrders.AsNoTracking()
                .Where(link => link.OrganizationId == organizationId
                    && link.RestaurantId == restaurantId
                    && link.BranchId == branchId
                    && link.OrderId == orderId)
                .Select(link => (Guid?)link.TableSessionId)
                .SingleOrDefaultAsync(Ct);
            if (tableSessionId.HasValue
                && await LockTableSessionAsync(
                    organizationId, restaurantId, branchId, tableSessionId.Value) is null)
            {
                return Results.Conflict(new { error = "No se encontró la sesión asociada al pedido DineIn." });
            }

            var order = await db.Orders.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.[Order] WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                        AND OrderId = {orderId}
                    """)
                .SingleOrDefaultAsync(Ct);
            if (order is null) return Results.NotFound();
            if ((order.Channel == OrderChannel.DineIn) != tableSessionId.HasValue)
                return Results.Conflict(new { error = "La asociación de mesa del pedido es inconsistente." });
            if (order.Status is not (OrderStatus.Open or OrderStatus.Submitted))
                return Results.Conflict(new { error = "El pedido ya alcanzó un estado terminal." });
            var lines = await LockOrderLinesAsync(
                organizationId, restaurantId, branchId, orderId);
            var line = lines.SingleOrDefault(candidate => candidate.OrderLineId == orderLineId);
            if (line is null) return Results.NotFound();
            if (line.Status is not (OrderLineStatus.Open or OrderLineStatus.Queued
                or OrderLineStatus.Preparing or OrderLineStatus.Ready))
            {
                return Results.Conflict(new { error = "La línea ya fue entregada, cancelada o no admite cancelación." });
            }
            var previousLineStatus = line.Status;
            var linePaymentMethods = await (
                from allocation in db.PaymentAllocations.AsNoTracking()
                join payment in db.Payments.AsNoTracking()
                    on new
                    {
                        allocation.OrganizationId,
                        allocation.RestaurantId,
                        allocation.BranchId,
                        allocation.PaymentId
                    }
                    equals new
                    {
                        payment.OrganizationId,
                        payment.RestaurantId,
                        payment.BranchId,
                        payment.PaymentId
                    }
                where allocation.OrganizationId == organizationId
                    && allocation.RestaurantId == restaurantId
                    && allocation.BranchId == branchId
                    && allocation.OrderId == orderId
                    && allocation.OrderLineId == orderLineId
                select payment.Method)
                .Distinct()
                .ToArrayAsync(Ct);
            if (linePaymentMethods.Any(method => method != PaymentMethod.Cash)
                && !await HasPermissionAsync(
                    organizationId, branchId, "orders.correct_paid_non_cash", Principal))
            {
                return Results.Forbid();
            }

            if (tableSessionId.HasValue)
            {
                var assignments = await db.TableBillLines.FromSqlInterpolated($"""
                        SELECT *
                        FROM dbo.TableBillLine WITH (UPDLOCK, HOLDLOCK)
                        WHERE OrganizationId = {organizationId}
                            AND RestaurantId = {restaurantId}
                            AND BranchId = {branchId}
                            AND TableSessionId = {tableSessionId.Value}
                            AND OrderId = {orderId}
                            AND OrderLineId = {orderLineId}
                        ORDER BY TableBillId, TableBillLineId
                        """)
                    .ToListAsync(Ct);
                if (assignments.Sum(assignment => assignment.Quantity) != line.Quantity)
                    return Results.Conflict(new
                    {
                        error = "La cantidad asignada de la línea DineIn es inconsistente; no se canceló."
                    });

                var assignmentTime = UtcNow();
                foreach (var assignment in assignments)
                {
                    db.TableBillLineHistory.Add(new TableBillLineHistory
                    {
                        TableBillLineHistoryId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        RestaurantId = restaurantId,
                        BranchId = branchId,
                        TableSessionId = tableSessionId.Value,
                        OrderId = orderId,
                        OrderLineId = orderLineId,
                        EventType = TableBillLineHistoryEventType.QuantityReduced,
                        FromTableBillId = assignment.TableBillId,
                        Quantity = assignment.Quantity,
                        OccurredAtUtc = assignmentTime,
                        ActorUserId = tenant.UserId!.Value
                    });
                }
                db.TableBillLines.RemoveRange(assignments);
            }

            var reservations = await db.OrderLineInventoryReservations.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderLineInventoryReservation WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND OrderId = {orderId}
                        AND OrderLineId = {orderLineId}
                    ORDER BY InventoryItemId, OrderLineInventoryReservationId
                    """)
                .ToListAsync(Ct);
            if (line.Status == OrderLineStatus.Open && reservations.Count > 0)
                return Results.Conflict(new { error = "La línea abierta contiene reservas de inventario inesperadas." });
            if (reservations.Any(reservation =>
                reservation.Status != OrderLineInventoryReservationStatus.Reserved
                || reservation.ResolvedAtUtc is not null
                || reservation.BaseQuantity <= 0))
            {
                return Results.Conflict(new { error = "La línea contiene reservas de inventario inconsistentes." });
            }

            var items = reservations.Count == 0
                ? new Dictionary<Guid, InventoryItem>()
                : await LoadReservedItemsAsync(organizationId, reservations);
            if (items.Count != reservations.Select(reservation => reservation.InventoryItemId).Distinct().Count())
                return Results.Conflict(new { error = "No se encontró un artículo de inventario reservado." });

            var discounts = await db.OrderDiscounts.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderDiscount WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                        AND OrderId = {orderId}
                    """)
                .ToListAsync(Ct);
            var previousCalculation = OrderDiscountCalculations.Calculate(lines, discounts);
            var lineDiscount = discounts.SingleOrDefault(discount =>
                discount.IsActive && discount.OrderLineId == orderLineId);
            foreach (var reservation in reservations)
            {
                var existingMovement = await db.InventoryMovements.FromSqlInterpolated($"""
                        SELECT *
                        FROM dbo.InventoryMovement WITH (UPDLOCK, HOLDLOCK)
                        WHERE OrganizationId = {organizationId}
                            AND IdempotencyKey = {reservation.OrderLineInventoryReservationId}
                        """)
                    .AsNoTracking()
                    .SingleOrDefaultAsync(Ct);
                if (existingMovement is not null)
                {
                    return Results.Conflict(new
                    {
                        error = "La clave de idempotencia de una reserva ya fue utilizada por un movimiento."
                    });
                }
            }

            var isWaste = line.Status is OrderLineStatus.Preparing or OrderLineStatus.Ready;
            var demandByItem = reservations
                .GroupBy(reservation => reservation.InventoryItemId)
                .OrderBy(group => group.Key)
                .ToDictionary(group => group.Key, group => group.Sum(reservation => reservation.BaseQuantity));
            var lockedBalances = new Dictionary<Guid, InventoryBalance>();
            foreach (var demand in demandByItem)
            {
                var balance = await db.InventoryBalances.FromSqlInterpolated($"""
                        SELECT *
                        FROM dbo.InventoryBalance WITH (UPDLOCK, HOLDLOCK)
                        WHERE OrganizationId = {organizationId}
                            AND BranchId = {branchId}
                            AND InventoryItemId = {demand.Key}
                        """)
                    .SingleOrDefaultAsync(Ct);
                if (balance is null
                    || balance.OnHandBaseQuantity < 0
                    || balance.ReservedBaseQuantity < 0
                    || balance.ReservedBaseQuantity > balance.OnHandBaseQuantity
                    || balance.ReservedBaseQuantity < demand.Value
                    || isWaste && balance.OnHandBaseQuantity < demand.Value)
                {
                    return Results.Conflict(new
                    {
                        error = "El saldo disponible no cubre todas las reservas de la línea."
                    });
                }
                lockedBalances.Add(demand.Key, balance);
            }

            var now = UtcNow();
            var actorId = tenant.UserId!.Value;
            var movementIds = new List<Guid>();
            foreach (var demand in demandByItem)
            {
                var balance = lockedBalances[demand.Key];
                if (isWaste) balance.OnHandBaseQuantity -= demand.Value;
                balance.ReservedBaseQuantity -= demand.Value;
                balance.UpdatedAtUtc = now;
            }

            foreach (var reservation in reservations)
            {
                var targetStatus = isWaste
                    ? OrderLineInventoryReservationStatus.Consumed
                    : OrderLineInventoryReservationStatus.Released;
                reservation.Status = targetStatus;
                reservation.ResolvedAtUtc = now;
                db.OrderLineInventoryReservationHistory.Add(new OrderLineInventoryReservationHistory
                {
                    OrderLineInventoryReservationHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    OrderLineInventoryReservationId = reservation.OrderLineInventoryReservationId,
                    FromStatus = OrderLineInventoryReservationStatus.Reserved,
                    ToStatus = targetStatus,
                    ChangedAtUtc = now,
                    ChangedByUserId = actorId,
                    ReasonCode = reasonCode,
                    ReasonText = reasonText
                });

                if (isWaste)
                {
                    var movementId = Guid.NewGuid();
                    movementIds.Add(movementId);
                    var reasonDetails = reasonText ?? $"Cancelación de línea por motivo {reasonCode}.";
                    db.InventoryMovements.Add(new InventoryMovement
                    {
                        OrganizationId = organizationId,
                        InventoryMovementId = movementId,
                        BranchId = branchId,
                        InventoryItemId = reservation.InventoryItemId,
                        MovementType = InventoryMovementType.WasteSpoilage,
                        EnteredQuantity = reservation.BaseQuantity,
                        EnteredUnitOfMeasureId = items[reservation.InventoryItemId].BaseUnitOfMeasureId,
                        BaseQuantity = reservation.BaseQuantity,
                        Direction = InventoryDirection.Outbound,
                        ReasonCode = "WASTE_SPOILAGE",
                        ReasonText = reasonDetails,
                        OccurredAtUtc = now,
                        ActorUserId = actorId,
                        IdempotencyKey = reservation.OrderLineInventoryReservationId
                    });
                    OrganizationManagementEndpoints.Audit(
                        db, tenant, "inventory.movement.recorded", nameof(InventoryMovement), movementId,
                        new
                        {
                            restaurantId,
                            branchId,
                            reservation.InventoryItemId,
                            reasonCode = "WASTE_SPOILAGE",
                            reservation.OrderLineInventoryReservationId,
                            before = lockedBalances[reservation.InventoryItemId].OnHandBaseQuantity
                                + demandByItem[reservation.InventoryItemId],
                            after = lockedBalances[reservation.InventoryItemId].OnHandBaseQuantity
                        });
                }
            }

            line.Status = OrderLineStatus.Cancelled;
            if (lineDiscount is not null)
            {
                lineDiscount.IsActive = false;
                lineDiscount.UpdatedAtUtc = now;
                lineDiscount.UpdatedByUserId = actorId;
            }
            var nextCalculation = OrderDiscountCalculations.Calculate(lines, discounts);
            order.SubtotalAmount = nextCalculation.SubtotalAmount;
            order.DiscountAmount = nextCalculation.DiscountAmount;
            order.TotalAmount = nextCalculation.TotalAmount;
            var paymentStatusError = await UpdatePaymentStatusesAsync(
                organizationId,
                [orderId],
                [order],
                lines,
                new Dictionary<Guid, OrderDiscountCalculation> { [orderId] = nextCalculation },
                [],
                now);
            if (paymentStatusError is not null)
                return Results.Conflict(new { error = paymentStatusError });
            order.UpdatedAtUtc = now;
            if (lineDiscount is not null)
            {
                db.OrderDiscountHistory.Add(new OrderDiscountHistory
                {
                    OrderDiscountHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    OrderId = orderId,
                    OrderDiscountId = lineDiscount.OrderDiscountId,
                    OrderLineId = orderLineId,
                    EventType = OrderDiscountHistoryEventType.Removed,
                    PreviousPercentage = lineDiscount.Percentage,
                    DiscountAmountDelta = checked(nextCalculation.DiscountAmount
                        - previousCalculation.DiscountAmount),
                    OccurredAtUtc = now,
                    ActorUserId = actorId
                });
            }
            db.OrderLineStatusHistory.Add(new OrderLineStatusHistory
            {
                OrderLineStatusHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                OrderId = orderId,
                OrderLineId = orderLineId,
                FromStatus = previousLineStatus,
                ToStatus = OrderLineStatus.Cancelled,
                ChangedByUserId = actorId,
                ChangedAtUtc = now,
                ReasonCode = reasonCode,
                ReasonText = reasonText
            });

            var otherLines = lines
                .Where(candidate => candidate.OrderLineId != orderLineId)
                .Select(candidate => candidate.Status)
                .ToArray();
            var hasUndeliveredLines = otherLines.Any(status =>
                status is not (OrderLineStatus.Delivered or OrderLineStatus.Cancelled));
            var hasDeliveredLines = otherLines.Contains(OrderLineStatus.Delivered);
            if (hasDeliveredLines && order.Status != OrderStatus.Submitted)
            {
                return Results.Conflict(new
                {
                    error = "El estado del pedido no es compatible con sus líneas ya entregadas."
                });
            }
            if (!hasUndeliveredLines)
            {
                var targetOrderStatus = hasDeliveredLines
                    ? OrderStatus.Fulfilled
                    : OrderStatus.Cancelled;
                if (targetOrderStatus == OrderStatus.Cancelled
                    || order.Status == OrderStatus.Submitted && targetOrderStatus == OrderStatus.Fulfilled)
                {
                    var previousOrderStatus = order.Status;
                    order.Status = targetOrderStatus;
                    order.UpdatedAtUtc = now;
                    db.OrderStatusHistory.Add(new OrderStatusHistory
                    {
                        OrderStatusHistoryId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        OrderId = orderId,
                        FromStatus = previousOrderStatus,
                        ToStatus = targetOrderStatus,
                        ChangedByUserId = actorId,
                        ChangedAtUtc = now,
                        ReasonCode = targetOrderStatus == OrderStatus.Cancelled ? reasonCode : null,
                        ReasonText = targetOrderStatus == OrderStatus.Cancelled ? reasonText : null
                    });
                    OrganizationManagementEndpoints.Audit(
                        db, tenant, targetOrderStatus == OrderStatus.Cancelled
                            ? "orders.cancelled"
                            : "orders.fulfilled",
                        nameof(Order), orderId,
                        new { restaurantId, branchId, reasonCode, reasonText });
                }
            }

            OrganizationManagementEndpoints.Audit(
                db, tenant, "orders.line.cancelled", nameof(OrderLine), orderLineId,
                new
                {
                    restaurantId,
                    branchId,
                    orderId,
                    fromStatus = previousLineStatus,
                    toStatus = OrderLineStatus.Cancelled,
                    reasonCode,
                    reasonText,
                    movementIds
                });

            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(new
            {
                orderId,
                orderStatus = order.Status.ToString(),
                orderLineId,
                lineStatus = line.Status.ToString(),
                movementIds
            });
        }
        catch (Exception exception) when (IsCancellationRace(exception))
        {
            return Results.Conflict(new
            {
                error = "La línea, sus reservas o el inventario cambiaron durante la cancelación. Actualiza y reintenta."
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new
            {
                error = "El pedido o el inventario cambió durante la cancelación. Actualiza y reintenta."
            });
        }
    }

    private async Task<Dictionary<Guid, InventoryItem>> LoadReservedItemsAsync(
        Guid organizationId,
        IReadOnlyCollection<OrderLineInventoryReservation> reservations)
    {
        var itemIds = reservations.Select(reservation => reservation.InventoryItemId).Distinct().ToArray();
        return await db.InventoryItems.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && itemIds.Contains(item.InventoryItemId))
            .ToDictionaryAsync(item => item.InventoryItemId, Ct);
    }

    private static string? CleanCancellationText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsCancellationRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CancelOrderLineRequest(
    [property: JsonRequired] string? ReasonCode,
    string? ReasonText);
