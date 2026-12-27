using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Organizations;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    internal async Task<IResult> CorrectDeliveryAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId,
        Guid orderLineId,
        CreateDeliveryCorrectionRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "orders.correct_delivery_error", http);
        if (denial is not null) return denial;
        if (!await HasPermissionAsync(organizationId, branchId, "orders.read", Principal))
            return Results.Forbid();

        var normalized = NormalizeDeliveryCorrection(request, orderId, orderLineId);
        if (normalized.Error is not null)
            return Results.BadRequest(new { error = normalized.Error });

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

            var existing = await db.OrderDeliveryCorrections.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderDeliveryCorrection WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND IdempotencyKey = {normalized.IdempotencyKey}
                    """)
                .SingleOrDefaultAsync(Ct);
            if (existing is not null)
            {
                if (!CryptographicOperations.FixedTimeEquals(existing.RequestHash, normalized.RequestHash))
                    return IdempotencyConflict();

                var replay = await DeliveryCorrectionResponseAsync(existing);
                await transaction.CommitAsync(Ct);
                return Results.Ok(replay);
            }

            var tableSessionId = await db.TableSessionOrders.AsNoTracking()
                .Where(link => link.OrganizationId == organizationId
                    && link.RestaurantId == restaurantId
                    && link.BranchId == branchId
                    && link.OrderId == orderId)
                .Select(link => (Guid?)link.TableSessionId)
                .SingleOrDefaultAsync(Ct);
            TableSession? tableSession = null;
            if (tableSessionId.HasValue)
            {
                tableSession = await LockTableSessionAsync(
                    organizationId, restaurantId, branchId, tableSessionId.Value);
                if (tableSession is null)
                {
                    return Results.Conflict(new
                    {
                        error = "No se encontró la sesión asociada al pedido DineIn."
                    });
                }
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
            if (tableSession?.Status == TableSessionStatus.Closed)
            {
                return Results.Conflict(new
                {
                    error = "No se pueden corregir entregas de pedidos en una sesión cerrada."
                });
            }
            if (order.Status is not (OrderStatus.Submitted or OrderStatus.Fulfilled))
                return Results.Conflict(new { error = "Solo se puede corregir una línea de un pedido enviado o cumplido." });

            var originalLine = await db.OrderLines.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderLine WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND OrderId = {orderId}
                        AND OrderLineId = {orderLineId}
                    """)
                .SingleOrDefaultAsync(Ct);
            if (originalLine is null) return Results.NotFound();
            if (originalLine.Status != OrderLineStatus.Delivered)
                return Results.Conflict(new { error = "Solo se puede corregir una línea ya entregada." });

            var originalAssignments = tableSessionId.HasValue
                ? await db.TableBillLines.FromSqlInterpolated($"""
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
                    .ToListAsync(Ct)
                : [];
            if (tableSessionId.HasValue
                && originalAssignments.Sum(assignment => assignment.Quantity) != originalLine.Quantity)
            {
                return Results.Conflict(new
                {
                    error = "La distribución de cuenta de la línea DineIn es inconsistente; no se corrigió."
                });
            }

            var previousCorrection = await db.OrderDeliveryCorrections.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderDeliveryCorrection WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND OrderId = {orderId}
                        AND OriginalOrderLineId = {orderLineId}
                    """)
                .AnyAsync(Ct);
            if (previousCorrection)
                return Results.Conflict(new { error = "La línea original ya tiene una corrección registrada." });

            var actualProduct = await db.Products.AsNoTracking()
                .Where(product => product.OrganizationId == organizationId
                    && product.RestaurantId == restaurantId
                    && product.ProductId == normalized.ActualDeliveredProductId)
                .Select(product => new { product.ProductId, product.Name })
                .SingleOrDefaultAsync(Ct);
            if (actualProduct is null) return Results.NotFound();

            string? actualVariantName = null;
            if (normalized.ActualDeliveredProductVariantId.HasValue)
            {
                var actualVariant = await db.ProductVariants.AsNoTracking()
                    .Where(variant => variant.OrganizationId == organizationId
                        && variant.RestaurantId == restaurantId
                        && variant.ProductVariantId == normalized.ActualDeliveredProductVariantId.Value)
                    .Select(variant => new { variant.ProductId, variant.Name })
                    .SingleOrDefaultAsync(Ct);
                if (actualVariant is null) return Results.NotFound();
                if (actualVariant.ProductId != actualProduct.ProductId)
                    return Results.BadRequest(new { error = "La variante entregada no pertenece al producto indicado." });
                actualVariantName = actualVariant.Name;
            }

            if (!await db.Products.AsNoTracking().AnyAsync(product =>
                product.OrganizationId == organizationId
                && product.RestaurantId == restaurantId
                && product.ProductId == normalized.ReplacementProductId, Ct))
            {
                return Results.NotFound();
            }
            if (normalized.ReplacementProductVariantId.HasValue)
            {
                var replacementVariantProductId = await db.ProductVariants.AsNoTracking()
                    .Where(variant => variant.OrganizationId == organizationId
                        && variant.RestaurantId == restaurantId
                        && variant.ProductVariantId == normalized.ReplacementProductVariantId.Value)
                    .Select(variant => (Guid?)variant.ProductId)
                    .SingleOrDefaultAsync(Ct);
                if (replacementVariantProductId is null) return Results.NotFound();
                if (replacementVariantProductId.Value != normalized.ReplacementProductId)
                {
                    return Results.BadRequest(new
                    {
                        error = "La variante de reposición no pertenece al producto indicado."
                    });
                }
            }

            var replacement = await PrepareLineAsync(
                organizationId,
                restaurantId,
                branchId,
                new NormalizedLine(
                    normalized.ReplacementProductId,
                    normalized.ReplacementProductVariantId,
                    originalLine.Quantity,
                    normalized.ReplacementNote,
                    normalized.ReplacementModifierOptionIds),
                UtcNow());
            if (replacement.Error is not null)
                return Results.BadRequest(new { error = replacement.Error });

            var now = UtcNow();
            var actorId = tenant.UserId!.Value;
            var correctionId = Guid.NewGuid();
            var correction = new OrderDeliveryCorrection
            {
                OrderDeliveryCorrectionId = correctionId,
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                OrderId = orderId,
                OriginalOrderLineId = originalLine.OrderLineId,
                ReplacementOrderLineId = Guid.NewGuid(),
                ActualDeliveredProductId = actualProduct.ProductId,
                ActualDeliveredProductVariantId = normalized.ActualDeliveredProductVariantId,
                ActualDeliveredProductNameSnapshot = actualProduct.Name,
                ActualDeliveredVariantNameSnapshot = actualVariantName,
                Quantity = originalLine.Quantity,
                ReasonCode = "RESTAURANT_DELIVERY_ERROR",
                ReasonText = normalized.ReasonText,
                IdempotencyKey = normalized.IdempotencyKey,
                RequestHash = normalized.RequestHash,
                CreatedAtUtc = now,
                CreatedByUserId = actorId
            };

            var replacementLine = new OrderLine
            {
                OrderLineId = correction.ReplacementOrderLineId,
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                OrderId = orderId,
                ProductId = replacement.Line!.ProductId,
                ProductVariantId = replacement.Line.ProductVariantId,
                ProductNameSnapshot = replacement.Line.ProductName,
                VariantNameSnapshot = replacement.Line.VariantName,
                Quantity = originalLine.Quantity,
                UnitAmount = 0,
                LineTotalAmount = 0,
                Note = replacement.Line.Note,
                Status = OrderLineStatus.Open,
                CreatedAtUtc = now
            };

            var reservations = await db.OrderLineInventoryReservations.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderLineInventoryReservation WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND OrderId = {orderId}
                        AND OrderLineId = {originalLine.OrderLineId}
                    ORDER BY InventoryItemId, OrderLineInventoryReservationId
                    """)
                .ToListAsync(Ct);
            if (reservations.Any(reservation =>
                reservation.Status != OrderLineInventoryReservationStatus.Consumed
                || reservation.ResolvedAtUtc is null
                || reservation.BaseQuantity <= 0))
            {
                return Results.Conflict(new
                {
                    error = "La línea entregada contiene reservas que no tienen un consumo histórico consistente."
                });
            }

            var itemIds = reservations.Select(reservation => reservation.InventoryItemId)
                .Distinct().ToArray();
            var expectedItems = itemIds.Length == 0
                ? new Dictionary<Guid, InventoryItem>()
                : await db.InventoryItems.AsNoTracking()
                    .Where(item => item.OrganizationId == organizationId && itemIds.Contains(item.InventoryItemId))
                    .ToDictionaryAsync(item => item.InventoryItemId, Ct);
            if (expectedItems.Count != itemIds.Length)
                return Results.Conflict(new { error = "No se encontró un artículo de inventario consumido por la línea." });

            var expectedMovements = new List<(OrderLineInventoryReservation Reservation, InventoryItem Item)>();
            foreach (var reservation in reservations)
            {
                var movement = await db.InventoryMovements.FromSqlInterpolated($"""
                        SELECT *
                        FROM dbo.InventoryMovement WITH (UPDLOCK, HOLDLOCK)
                        WHERE OrganizationId = {organizationId}
                            AND IdempotencyKey = {reservation.OrderLineInventoryReservationId}
                        """)
                    .AsNoTracking()
                    .SingleOrDefaultAsync(Ct);
                var item = expectedItems[reservation.InventoryItemId];
                if (movement is null
                    || movement.BranchId != branchId
                    || movement.InventoryItemId != reservation.InventoryItemId
                    || movement.MovementType != InventoryMovementType.SaleConsumption
                    || movement.Direction != InventoryDirection.Outbound
                    || movement.EnteredQuantity != reservation.BaseQuantity
                    || movement.EnteredUnitOfMeasureId != item.BaseUnitOfMeasureId
                    || movement.BaseQuantity != reservation.BaseQuantity
                    || movement.ReasonCode != "SALE_CONSUMPTION"
                    || movement.InventoryTransferLineId is not null
                    || movement.OrderDeliveryCorrectionId is not null
                    || movement.CorrectionMovementPurpose is not null)
                {
                    return Results.Conflict(new
                    {
                        error = "No se encontró el movimiento de consumo esperado para una reserva entregada."
                    });
                }
                expectedMovements.Add((reservation, item));
            }

            var actualDeliveredDemand = await PrepareReservationsAsync(
                organizationId,
                restaurantId,
                [new OrderLine
                {
                    OrderLineId = Guid.NewGuid(),
                    ProductId = actualProduct.ProductId,
                    Quantity = originalLine.Quantity
                }]);
            if (actualDeliveredDemand.Error is not null)
                return Results.Conflict(new { error = actualDeliveredDemand.Error });

            Dictionary<Guid, decimal> actualDemandByItem;
            Dictionary<Guid, decimal> expectedInboundByItem;
            try
            {
                actualDemandByItem = actualDeliveredDemand.Demands
                    .GroupBy(demand => demand.InventoryItemId)
                    .ToDictionary(group => group.Key, group => checked(group.Sum(item => item.BaseQuantity)));
                expectedInboundByItem = reservations
                    .GroupBy(reservation => reservation.InventoryItemId)
                    .ToDictionary(group => group.Key, group => checked(group.Sum(item => item.BaseQuantity)));
            }
            catch (OverflowException)
            {
                return Results.Conflict(new { error = "La conciliación de inventario excede los límites admitidos." });
            }

            var inventoryIds = expectedInboundByItem.Keys
                .Concat(actualDemandByItem.Keys)
                .Distinct()
                .OrderBy(id => id)
                .ToArray();
            var lockedBalances = new Dictionary<Guid, InventoryBalance>();
            foreach (var inventoryItemId in inventoryIds)
            {
                var balance = await db.InventoryBalances.FromSqlInterpolated($"""
                        SELECT *
                        FROM dbo.InventoryBalance WITH (UPDLOCK, HOLDLOCK)
                        WHERE OrganizationId = {organizationId}
                            AND BranchId = {branchId}
                            AND InventoryItemId = {inventoryItemId}
                        """)
                    .SingleOrDefaultAsync(Ct);
                if (balance is null
                    || balance.OnHandBaseQuantity < 0
                    || balance.ReservedBaseQuantity < 0
                    || balance.ReservedBaseQuantity > balance.OnHandBaseQuantity)
                {
                    return Results.Conflict(new { error = "No existe un saldo de inventario consistente para conciliar." });
                }

                var inbound = expectedInboundByItem.TryGetValue(inventoryItemId, out var inboundQuantity)
                    ? inboundQuantity
                    : 0;
                var outbound = actualDemandByItem.TryGetValue(inventoryItemId, out var outboundQuantity)
                    ? outboundQuantity
                    : 0;
                decimal resultingOnHand;
                try
                {
                    resultingOnHand = checked(balance.OnHandBaseQuantity + inbound - outbound);
                }
                catch (OverflowException)
                {
                    return Results.Conflict(new { error = "La conciliación de inventario excede los límites admitidos." });
                }
                if (resultingOnHand >= 10000000000000m)
                {
                    return Results.Conflict(new { error = "La conciliación de inventario excede los límites admitidos." });
                }
                if (resultingOnHand < 0 || resultingOnHand < balance.ReservedBaseQuantity)
                {
                    return Results.Conflict(new
                    {
                        error = "El saldo físico no cubre el producto realmente entregado; ajusta inventario y reintenta."
                    });
                }
                lockedBalances.Add(inventoryItemId, balance);
            }

            foreach (var inventoryItemId in inventoryIds)
            {
                var balance = lockedBalances[inventoryItemId];
                var inbound = expectedInboundByItem.TryGetValue(inventoryItemId, out var inboundQuantity)
                    ? inboundQuantity
                    : 0;
                var outbound = actualDemandByItem.TryGetValue(inventoryItemId, out var outboundQuantity)
                    ? outboundQuantity
                    : 0;
                balance.OnHandBaseQuantity += inbound - outbound;
                balance.UpdatedAtUtc = now;
            }

            var movementIds = new List<Guid>(expectedMovements.Count + actualDemandByItem.Count);
            var correctionReasonText = $"Corrección de entrega equivocada {correctionId:N}.";
            foreach (var (reservation, item) in expectedMovements)
            {
                AddCorrectionMovement(
                    organizationId,
                    correction,
                    reservation.InventoryItemId,
                    reservation.BaseQuantity,
                    item.BaseUnitOfMeasureId,
                    InventoryMovementType.CountCorrection,
                    InventoryDirection.Inbound,
                    "COUNT_CORRECTION",
                    CorrectionMovementPurpose.ReverseExpectedConsumption,
                    correctionReasonText,
                    now,
                    actorId,
                    movementIds);
            }

            var actualItems = actualDemandByItem.Count == 0
                ? new Dictionary<Guid, InventoryItem>()
                : await db.InventoryItems.AsNoTracking()
                    .Where(item => item.OrganizationId == organizationId
                        && actualDemandByItem.Keys.Contains(item.InventoryItemId))
                    .ToDictionaryAsync(item => item.InventoryItemId, Ct);
            if (actualItems.Count != actualDemandByItem.Count)
                return Results.Conflict(new { error = "No se encontró un artículo para registrar el producto entregado." });

            foreach (var demand in actualDemandByItem.OrderBy(pair => pair.Key))
            {
                AddCorrectionMovement(
                    organizationId,
                    correction,
                    demand.Key,
                    demand.Value,
                    actualItems[demand.Key].BaseUnitOfMeasureId,
                    InventoryMovementType.SaleConsumption,
                    InventoryDirection.Outbound,
                    "SALE_CONSUMPTION",
                    CorrectionMovementPurpose.RecordActuallyDeliveredProduct,
                    correctionReasonText,
                    now,
                    actorId,
                    movementIds);
            }

            db.OrderDeliveryCorrections.Add(correction);
            db.OrderLines.Add(replacementLine);
            foreach (var originalAssignment in originalAssignments)
            {
                var replacementAssignment = new TableBillLine
                {
                    TableBillLineId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    TableSessionId = tableSessionId!.Value,
                    TableBillId = originalAssignment.TableBillId,
                    OrderId = orderId,
                    OrderLineId = replacementLine.OrderLineId,
                    Quantity = originalAssignment.Quantity,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                db.TableBillLines.Add(replacementAssignment);
                db.TableBillLineHistory.Add(new TableBillLineHistory
                {
                    TableBillLineHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    TableSessionId = tableSessionId.Value,
                    OrderId = orderId,
                    OrderLineId = replacementLine.OrderLineId,
                    EventType = TableBillLineHistoryEventType.Assigned,
                    ToTableBillId = originalAssignment.TableBillId,
                    Quantity = originalAssignment.Quantity,
                    OccurredAtUtc = now,
                    ActorUserId = actorId
                });
            }
            foreach (var modifier in replacement.Line.Modifiers)
            {
                db.OrderLineModifiers.Add(new OrderLineModifier
                {
                    OrderLineModifierId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    OrderId = orderId,
                    OrderLineId = replacementLine.OrderLineId,
                    ProductId = replacement.Line.ProductId,
                    ModifierGroupId = modifier.ModifierGroupId,
                    ModifierOptionId = modifier.ModifierOptionId,
                    GroupNameSnapshot = modifier.GroupName,
                    OptionNameSnapshot = modifier.OptionName,
                    UnitAmount = 0
                });
            }
            db.OrderLineStatusHistory.Add(new OrderLineStatusHistory
            {
                OrderLineStatusHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                OrderId = orderId,
                OrderLineId = replacementLine.OrderLineId,
                FromStatus = null,
                ToStatus = OrderLineStatus.Open,
                ChangedByUserId = actorId,
                ChangedAtUtc = now
            });

            var orderWasFulfilled = order.Status == OrderStatus.Fulfilled;
            order.UpdatedAtUtc = now;
            if (orderWasFulfilled)
            {
                order.Status = OrderStatus.Submitted;
                db.OrderStatusHistory.Add(new OrderStatusHistory
                {
                    OrderStatusHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    OrderId = orderId,
                    FromStatus = OrderStatus.Fulfilled,
                    ToStatus = OrderStatus.Submitted,
                    ChangedByUserId = actorId,
                    ChangedAtUtc = now,
                    ReasonCode = "RESTAURANT_DELIVERY_ERROR",
                    ReasonText = normalized.ReasonText
                });
            }

            OrganizationManagementEndpoints.Audit(
                db, tenant, "orders.delivery_correction.created",
                nameof(OrderDeliveryCorrection), correctionId,
                new
                {
                    restaurantId,
                    branchId,
                    orderId,
                    originalOrderLineId = originalLine.OrderLineId,
                    replacementOrderLineId = replacementLine.OrderLineId,
                    actualProductId = correction.ActualDeliveredProductId,
                    correction.ReasonCode,
                    correction.ReasonText,
                    correction.Quantity,
                    movementIds,
                    orderWasFulfilled
                });
            OrganizationManagementEndpoints.Audit(
                db, tenant, "orders.delivery_correction.replacement_line_created",
                nameof(OrderLine), replacementLine.OrderLineId,
                new { restaurantId, branchId, orderId, correctionId, originalOrderLineId = originalLine.OrderLineId });
            if (orderWasFulfilled)
            {
                OrganizationManagementEndpoints.Audit(
                    db, tenant, "orders.delivery_correction.order_reopened",
                    nameof(Order), orderId,
                    new
                    {
                        restaurantId,
                        branchId,
                        fromStatus = OrderStatus.Fulfilled,
                        toStatus = OrderStatus.Submitted,
                        reasonCode = "RESTAURANT_DELIVERY_ERROR",
                        correctionId
                    });
            }

            await db.SaveChangesAsync(Ct);
            var response = await DeliveryCorrectionResponseAsync(correction);
            await transaction.CommitAsync(Ct);
            return Results.Ok(response);
        }
        catch (Exception exception) when (IsDeliveryCorrectionRace(exception))
        {
            return await ResolveDeliveryCorrectionRaceAsync(
                organizationId, normalized.IdempotencyKey, normalized.RequestHash);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new
            {
                error = "El pedido o el inventario cambió durante la corrección. Actualiza y vuelve a intentarlo."
            });
        }
    }

    private void AddCorrectionMovement(
        Guid organizationId,
        OrderDeliveryCorrection correction,
        Guid inventoryItemId,
        decimal quantity,
        Guid unitOfMeasureId,
        InventoryMovementType movementType,
        InventoryDirection direction,
        string reasonCode,
        CorrectionMovementPurpose purpose,
        string reasonText,
        DateTime now,
        Guid actorId,
        List<Guid> movementIds)
    {
        var movementId = Guid.NewGuid();
        movementIds.Add(movementId);
        db.InventoryMovements.Add(new InventoryMovement
        {
            OrganizationId = organizationId,
            InventoryMovementId = movementId,
            BranchId = correction.BranchId,
            InventoryItemId = inventoryItemId,
            MovementType = movementType,
            EnteredQuantity = quantity,
            EnteredUnitOfMeasureId = unitOfMeasureId,
            BaseQuantity = quantity,
            Direction = direction,
            ReasonCode = reasonCode,
            ReasonText = reasonText,
            OrderDeliveryCorrectionId = correction.OrderDeliveryCorrectionId,
            CorrectionMovementPurpose = purpose,
            OccurredAtUtc = now,
            ActorUserId = actorId,
            IdempotencyKey = Guid.NewGuid()
        });
        OrganizationManagementEndpoints.Audit(
            db, tenant, "inventory.movement.recorded", nameof(InventoryMovement), movementId,
            new
            {
                correction.OrderDeliveryCorrectionId,
                correction.OrderId,
                correction.OriginalOrderLineId,
                correction.ReplacementOrderLineId,
                inventoryItemId,
                quantity,
                movementType,
                direction,
                reasonCode,
                purpose
            });
    }

    private async Task<object> DeliveryCorrectionResponseAsync(OrderDeliveryCorrection correction)
    {
        var order = await db.Orders.AsNoTracking().SingleAsync(item =>
            item.OrganizationId == correction.OrganizationId
            && item.RestaurantId == correction.RestaurantId
            && item.BranchId == correction.BranchId
            && item.OrderId == correction.OrderId, Ct);
        var replacement = await db.OrderLines.AsNoTracking().SingleAsync(item =>
            item.OrganizationId == correction.OrganizationId
            && item.RestaurantId == correction.RestaurantId
            && item.OrderId == correction.OrderId
            && item.OrderLineId == correction.ReplacementOrderLineId, Ct);
        var movementIds = await db.InventoryMovements.AsNoTracking()
            .Where(movement => movement.OrganizationId == correction.OrganizationId
                && movement.OrderDeliveryCorrectionId == correction.OrderDeliveryCorrectionId)
            .OrderBy(movement => movement.InventoryMovementId)
            .Select(movement => movement.InventoryMovementId)
            .ToArrayAsync(Ct);
        return new DeliveryCorrectionResponse(
            correction.OrderDeliveryCorrectionId,
            correction.OrderId,
            correction.OriginalOrderLineId,
            correction.ReplacementOrderLineId,
            correction.ActualDeliveredProductId,
            correction.ActualDeliveredProductVariantId,
            correction.Quantity,
            correction.ReasonCode,
            correction.ReasonText,
            order.Status.ToString(),
            replacement.Status.ToString(),
            order.PaymentStatus.ToString(),
            order.SubtotalAmount,
            order.TotalAmount,
            movementIds);
    }

    private async Task<IResult> ResolveDeliveryCorrectionRaceAsync(
        Guid organizationId,
        Guid idempotencyKey,
        byte[] requestHash)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, Ct);
        var existing = await db.OrderDeliveryCorrections.AsNoTracking().SingleOrDefaultAsync(correction =>
            correction.OrganizationId == organizationId
            && correction.IdempotencyKey == idempotencyKey, Ct);
        if (existing is null)
            return Results.Conflict(new
            {
                error = "La corrección coincidió con otra escritura. Actualiza y vuelve a intentarlo."
            });
        if (!CryptographicOperations.FixedTimeEquals(existing.RequestHash, requestHash))
            return IdempotencyConflict();

        var response = await DeliveryCorrectionResponseAsync(existing);
        await transaction.CommitAsync(Ct);
        return Results.Ok(response);
    }

    private static NormalizedDeliveryCorrection NormalizeDeliveryCorrection(
        CreateDeliveryCorrectionRequest request,
        Guid orderId,
        Guid orderLineId)
    {
        if (request.ActualDeliveredProductId == Guid.Empty
            || request.ActualDeliveredProductVariantId == Guid.Empty
            || request.ReplacementProductId == Guid.Empty
            || request.ReplacementProductVariantId == Guid.Empty
            || request.IdempotencyKey == Guid.Empty)
        {
            return NormalizedDeliveryCorrection.Invalid(
                "Los identificadores de producto, variante e idempotencia deben ser GUID no vacíos.");
        }
        if (request.ReplacementModifierOptionIds is null
            || request.ReplacementModifierOptionIds.Any(id => id == Guid.Empty)
            || request.ReplacementModifierOptionIds.Distinct().Count()
                != request.ReplacementModifierOptionIds.Length)
        {
            return NormalizedDeliveryCorrection.Invalid(
                "Las opciones de reposición deben ser una colección sin GUID vacíos ni duplicados.");
        }

        var replacementNote = CleanCorrectionText(request.ReplacementNote);
        var reasonText = CleanCorrectionText(request.ReasonText);
        if (replacementNote is { Length: > 500 } || reasonText is { Length: > 500 })
            return NormalizedDeliveryCorrection.Invalid("Las notas admiten hasta 500 caracteres.");

        var modifierOptionIds = request.ReplacementModifierOptionIds.OrderBy(id => id).ToArray();
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            orderId,
            orderLineId,
            actualDeliveredProductId = request.ActualDeliveredProductId,
            actualDeliveredProductVariantId = request.ActualDeliveredProductVariantId,
            replacementProductId = request.ReplacementProductId,
            replacementProductVariantId = request.ReplacementProductVariantId,
            replacementModifierOptionIds = modifierOptionIds,
            replacementNote,
            reasonText
        }));
        return new NormalizedDeliveryCorrection(
            request.ActualDeliveredProductId,
            request.ActualDeliveredProductVariantId,
            request.ReplacementProductId,
            request.ReplacementProductVariantId,
            modifierOptionIds,
            replacementNote,
            reasonText,
            request.IdempotencyKey,
            hash,
            null);
    }

    private static string? CleanCorrectionText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsDeliveryCorrectionRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 };

    private sealed record NormalizedDeliveryCorrection(
        Guid ActualDeliveredProductId,
        Guid? ActualDeliveredProductVariantId,
        Guid ReplacementProductId,
        Guid? ReplacementProductVariantId,
        Guid[] ReplacementModifierOptionIds,
        string? ReplacementNote,
        string? ReasonText,
        Guid IdempotencyKey,
        byte[] RequestHash,
        string? Error)
    {
        public static NormalizedDeliveryCorrection Invalid(string error) =>
            new(Guid.Empty, null, Guid.Empty, null, [], null, null, Guid.Empty, [], error);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateDeliveryCorrectionRequest(
    [property: JsonRequired] Guid ActualDeliveredProductId,
    [property: JsonRequired] Guid? ActualDeliveredProductVariantId,
    [property: JsonRequired] Guid ReplacementProductId,
    [property: JsonRequired] Guid? ReplacementProductVariantId,
    [property: JsonRequired] Guid[]? ReplacementModifierOptionIds,
    [property: JsonRequired] string? ReplacementNote,
    [property: JsonRequired] string? ReasonText,
    [property: JsonRequired] Guid IdempotencyKey);

internal sealed record DeliveryCorrectionResponse(
    Guid CorrectionId,
    Guid OrderId,
    Guid OriginalOrderLineId,
    Guid ReplacementOrderLineId,
    Guid ActualDeliveredProductId,
    Guid? ActualDeliveredProductVariantId,
    int Quantity,
    string ReasonCode,
    string? ReasonText,
    string OrderStatus,
    string ReplacementLineStatus,
    string PaymentStatus,
    decimal SubtotalAmount,
    decimal TotalAmount,
    IReadOnlyList<Guid> InventoryMovementIds);
