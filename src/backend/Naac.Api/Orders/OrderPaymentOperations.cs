using System.Data;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    internal async Task<IResult> OrderPaymentSummaryAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "orders.read", http);
        if (denial is not null) return denial;

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, Ct);
        var order = await LockOrderAsync(organizationId, restaurantId, branchId, orderId);
        if (order is null) return Results.NotFound();

        var lines = await LockOrderLinesAsync(organizationId, restaurantId, branchId, orderId);
        var activeLines = lines.Where(line => line.Status != OrderLineStatus.Cancelled).ToArray();
        var calculations = await CalculateOrdersAsync(
            organizationId, restaurantId, branchId, [orderId], lines);
        var amountsByLine = calculations[orderId].Lines;
        var lineIds = lines.Select(line => line.OrderLineId).ToArray();
        var allocations = lineIds.Length == 0
            ? []
            : await db.PaymentAllocations.AsNoTracking()
                .Where(allocation => allocation.OrganizationId == organizationId
                    && allocation.RestaurantId == restaurantId
                    && allocation.BranchId == branchId
                    && allocation.OrderId == orderId
                    && lineIds.Contains(allocation.OrderLineId))
                .OrderBy(allocation => allocation.OrderLineId)
                .ThenBy(allocation => allocation.PaymentId)
                .ToListAsync(Ct);
        var paymentIds = allocations.Select(allocation => allocation.PaymentId).Distinct().ToArray();
        var payments = paymentIds.Length == 0
            ? []
            : await db.Payments.AsNoTracking()
                .Where(payment => payment.OrganizationId == organizationId
                    && payment.RestaurantId == restaurantId
                    && payment.BranchId == branchId
                    && paymentIds.Contains(payment.PaymentId))
                .OrderBy(payment => payment.RecordedAtUtc)
                .ThenBy(payment => payment.PaymentId)
                .ToListAsync(Ct);
        var cashMovementIds = await LoadCashMovementIdsAsync(
            organizationId, restaurantId, branchId, paymentIds);

        var activeLineIds = activeLines.Select(line => line.OrderLineId).ToHashSet();
        var paidByLine = allocations.Where(allocation => activeLineIds.Contains(allocation.OrderLineId))
            .GroupBy(allocation => allocation.OrderLineId)
            .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Amount));
        var lineResponses = activeLines.Select(line =>
        {
            var amounts = amountsByLine[line.OrderLineId];
            var payable = amounts.NetAmount;
            var paid = paidByLine.GetValueOrDefault(line.OrderLineId);
            return new PaymentLineBalanceResponse(
                order.OrderId,
                line.OrderLineId,
                line.Status.ToString(),
                line.Quantity,
                line.Quantity,
                amounts.NetUnitAmount,
                amounts.GrossUnitAmount,
                amounts.GrossAmount,
                amounts.DiscountAmount,
                amounts.ProductDiscountPercentage,
                amounts.OrderDiscountPercentage,
                payable,
                paid,
                payable - paid);
        }).ToArray();
        var total = lineResponses.Sum(line => line.Amount);
        var totalPaid = lineResponses.Sum(line => line.PaidAmount);
        if (totalPaid > total)
            return Results.Conflict(new { error = "Las asignaciones pagadas superan el importe cobrable del pedido." });

        var paymentAllocations = paymentIds.Length == 0
            ? []
            : await db.PaymentAllocations.AsNoTracking()
                .Where(allocation => allocation.OrganizationId == organizationId
                    && allocation.RestaurantId == restaurantId
                    && allocation.BranchId == branchId
                    && paymentIds.Contains(allocation.PaymentId))
                .OrderBy(allocation => allocation.OrderId)
                .ThenBy(allocation => allocation.OrderLineId)
                .ToListAsync(Ct);
        var allocationsByPayment = paymentAllocations.ToLookup(allocation => allocation.PaymentId);
        var paymentResponses = payments.Select(payment => PaymentResponse(
            payment,
            allocationsByPayment[payment.PaymentId].Select(ToAllocationResponse).ToArray(),
            cashMovementIds.TryGetValue(payment.PaymentId, out var movementId)
                ? movementId
                : null)).ToArray();
        await transaction.CommitAsync(Ct);
        return Results.Ok(new OrderPaymentSummaryResponse(
            order.OrderId,
            order.Channel.ToString(),
            order.Status.ToString(),
            order.PaymentStatus.ToString(),
            total,
            totalPaid,
            total - totalPaid,
            lineResponses,
            paymentResponses));
    }

    internal Task<IResult> RecordCounterPaymentAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId,
        RecordPaymentRequest request,
        HttpContext http) =>
        RecordPaymentAsync(
            organizationId, restaurantId, branchId,
            PaymentTarget.Counter, orderId, null, null, request, http);

    internal Task<IResult> RecordTableBillPaymentAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId,
        Guid tableBillId,
        RecordPaymentRequest request,
        HttpContext http) =>
        RecordPaymentAsync(
            organizationId, restaurantId, branchId,
            PaymentTarget.DineIn, null, tableSessionId, tableBillId, request, http);

    internal async Task<IResult> TableBillPaymentSummaryAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId,
        Guid tableBillId,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.read", http);
        if (denial is not null) return denial;

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, Ct);
        var session = await LockTableSessionAsync(
            organizationId, restaurantId, branchId, tableSessionId);
        if (session is null) return Results.NotFound();
        var bill = await LockTableBillAsync(
            organizationId, restaurantId, branchId, tableSessionId, tableBillId);
        if (bill is null) return Results.NotFound();

        var assignments = await LockTableBillLinesAsync(
            organizationId, restaurantId, branchId, tableSessionId, tableBillId);
        var orderIds = assignments.Select(assignment => assignment.OrderId).Distinct().Order().ToArray();
        var orders = new List<Order>(orderIds.Length);
        var lines = new List<OrderLine>();
        foreach (var orderId in orderIds)
        {
            var order = await LockOrderAsync(organizationId, restaurantId, branchId, orderId);
            if (order is null)
                return Results.Conflict(new { error = "La cuenta contiene un pedido que ya no está disponible." });
            orders.Add(order);
            lines.AddRange(await LockOrderLinesAsync(
                organizationId, restaurantId, branchId, orderId));
        }
        var calculations = await CalculateOrdersAsync(
            organizationId, restaurantId, branchId, orderIds, lines);

        var linesById = lines.ToDictionary(line => line.OrderLineId);
        var activeAssignments = assignments
            .Where(assignment => linesById.TryGetValue(assignment.OrderLineId, out var line)
                && line.Status != OrderLineStatus.Cancelled)
            .ToArray();
        var assignedLineIds = activeAssignments.Select(assignment => assignment.OrderLineId).ToArray();
        var payments = await db.Payments.AsNoTracking()
            .Where(payment => payment.OrganizationId == organizationId
                && payment.RestaurantId == restaurantId
                && payment.BranchId == branchId
                && payment.TableSessionId == tableSessionId
                && payment.TableBillId == tableBillId)
            .OrderBy(payment => payment.RecordedAtUtc)
            .ThenBy(payment => payment.PaymentId)
            .ToListAsync(Ct);
        var paymentIds = payments.Select(payment => payment.PaymentId).ToArray();
        var allocations = paymentIds.Length == 0
            ? []
            : await db.PaymentAllocations.AsNoTracking()
                .Where(allocation => allocation.OrganizationId == organizationId
                    && allocation.RestaurantId == restaurantId
                    && allocation.BranchId == branchId
                    && paymentIds.Contains(allocation.PaymentId))
                .OrderBy(allocation => allocation.OrderId)
                .ThenBy(allocation => allocation.OrderLineId)
                .ThenBy(allocation => allocation.PaymentId)
                .ToListAsync(Ct);
        var cashMovementIds = await LoadCashMovementIdsAsync(
            organizationId, restaurantId, branchId, paymentIds);
        var paidByLine = allocations
            .Where(allocation => assignedLineIds.Contains(allocation.OrderLineId))
            .GroupBy(allocation => (allocation.OrderId, allocation.OrderLineId))
            .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Amount));
        var ordersById = orders.ToDictionary(order => order.OrderId);
        var assignmentResponses = activeAssignments.Select(assignment =>
        {
            var line = linesById[assignment.OrderLineId];
            var amounts = calculations[assignment.OrderId].Lines[line.OrderLineId];
            var payableUnitAmount = amounts.NetUnitAmount;
            var payable = checked(payableUnitAmount * assignment.Quantity);
            var grossAmount = checked(amounts.GrossUnitAmount * assignment.Quantity);
            var paid = paidByLine.GetValueOrDefault((assignment.OrderId, assignment.OrderLineId));
            return new TableBillPaymentLineResponse(
                assignment.OrderId,
                ordersById[assignment.OrderId].OrderNumber,
                assignment.OrderLineId,
                line.Status.ToString(),
                assignment.Quantity,
                payableUnitAmount,
                amounts.GrossUnitAmount,
                grossAmount,
                checked(grossAmount - payable),
                amounts.ProductDiscountPercentage,
                amounts.OrderDiscountPercentage,
                payable,
                paid,
                payable - paid);
        }).ToArray();
        var total = assignmentResponses.Sum(line => line.Amount);
        var totalPaid = assignmentResponses.Sum(line => line.PaidAmount);
        if (totalPaid > total)
            return Results.Conflict(new { error = "Las asignaciones pagadas superan el importe cobrable de la cuenta." });

        var allocationLookup = allocations.ToLookup(allocation => allocation.PaymentId);
        var paymentResponses = payments.Select(payment => PaymentResponse(
            payment,
            allocationLookup[payment.PaymentId].Select(ToAllocationResponse).ToArray(),
            cashMovementIds.TryGetValue(payment.PaymentId, out var movementId)
                ? movementId
                : null)).ToArray();
        await transaction.CommitAsync(Ct);
        return Results.Ok(new TableBillPaymentSummaryResponse(
            tableSessionId,
            session.Status.ToString(),
            tableBillId,
            bill.Number,
            bill.Status.ToString(),
            total,
            totalPaid,
            total - totalPaid,
            assignmentResponses,
            paymentResponses));
    }

    private async Task<IResult> RecordPaymentAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        PaymentTarget target,
        Guid? orderId,
        Guid? tableSessionId,
        Guid? tableBillId,
        RecordPaymentRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "payments.record", http);
        if (denial is not null) return denial;

        var normalized = NormalizePayment(
            request, target, orderId, tableSessionId, tableBillId);
        if (normalized.Error is not null)
            return Results.BadRequest(new { error = normalized.Error });
        var paymentRequest = normalized.Value!;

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

            var actorId = tenant.UserId!.Value;
            var existing = await LockIdempotentPaymentAsync(
                organizationId, branchId, actorId, paymentRequest.IdempotencyKey);
            if (existing is not null)
            {
                if (!await PaymentMatchesRequestAsync(existing, paymentRequest))
                    return IdempotencyConflict();

                var existingResponse = await PaymentReceiptAsync(existing);
                await transaction.CommitAsync(Ct);
                return Results.Ok(existingResponse);
            }

            TableSession? session = null;
            TableBill? bill = null;
            if (target == PaymentTarget.DineIn)
            {
                session = await LockTableSessionAsync(
                    organizationId, restaurantId, branchId, tableSessionId!.Value);
                if (session is null) return Results.NotFound();
                if (session.Status == TableSessionStatus.Closed)
                    return Results.Conflict(new { error = "No se puede cobrar una sesión cerrada." });

                bill = await LockTableBillAsync(
                    organizationId, restaurantId, branchId, tableSessionId.Value, tableBillId!.Value);
                if (bill is null) return Results.NotFound();
                if (bill.Status != TableBillStatus.Open)
                    return Results.Conflict(new { error = "No se puede cobrar una cuenta cerrada." });
            }

            if (target == PaymentTarget.Counter)
            {
                var mismatchedOrderIds = paymentRequest.Allocations
                    .Select(allocation => allocation.OrderId)
                    .Where(requestedOrderId => requestedOrderId != orderId)
                    .Distinct()
                    .ToArray();
                if (mismatchedOrderIds.Length > 0)
                {
                    var inScopeOrderIds = await db.Orders.AsNoTracking()
                        .Where(order => order.OrganizationId == organizationId
                            && order.RestaurantId == restaurantId
                            && order.BranchId == branchId
                            && mismatchedOrderIds.Contains(order.OrderId))
                        .Select(order => order.OrderId)
                        .ToArrayAsync(Ct);
                    if (inScopeOrderIds.Length != mismatchedOrderIds.Length)
                        return Results.NotFound();
                    return Results.BadRequest(new
                    {
                        error = "Cada asignación Counter debe usar el pedido de la ruta."
                    });
                }
            }

            var affectedOrderIds = paymentRequest.Allocations
                .Select(allocation => allocation.OrderId)
                .Distinct()
                .Order()
                .ToArray();
            var orders = new List<Order>(affectedOrderIds.Length);
            foreach (var affectedOrderId in affectedOrderIds)
            {
                var order = await LockOrderAsync(
                    organizationId, restaurantId, branchId, affectedOrderId);
                if (order is null) return Results.NotFound();
                if (target == PaymentTarget.Counter && order.OrderId != orderId)
                    return Results.BadRequest(new { error = "Cada asignación Counter debe usar el pedido de la ruta." });
                if (order.Channel != (target == PaymentTarget.Counter ? OrderChannel.Counter : OrderChannel.DineIn))
                    return Results.Conflict(new { error = "El canal del pedido no coincide con el destino del pago." });
                if (order.Status == OrderStatus.Cancelled)
                    return Results.Conflict(new { error = "No se puede cobrar un pedido cancelado." });
                orders.Add(order);
            }
            if (target == PaymentTarget.DineIn)
            {
                var associatedOrderIds = await db.TableSessionOrders.AsNoTracking()
                    .Where(link => link.OrganizationId == organizationId
                        && link.RestaurantId == restaurantId
                        && link.BranchId == branchId
                        && link.TableSessionId == tableSessionId
                        && affectedOrderIds.Contains(link.OrderId))
                    .Select(link => link.OrderId)
                    .ToArrayAsync(Ct);
                if (associatedOrderIds.Length != affectedOrderIds.Length)
                    return Results.Conflict(new { error = "Una o más órdenes no pertenecen a la sesión indicada." });
            }

            var lines = new List<OrderLine>();
            foreach (var affectedOrderId in affectedOrderIds)
            {
                lines.AddRange(await LockOrderLinesAsync(
                    organizationId, restaurantId, branchId, affectedOrderId));
            }
            var calculations = await CalculateOrdersAsync(
                organizationId, restaurantId, branchId, affectedOrderIds, lines);
            var linesByPair = lines.ToDictionary(line => (line.OrderId, line.OrderLineId));
            var requestedPairs = paymentRequest.Allocations
                .Select(allocation => (allocation.OrderId, allocation.OrderLineId))
                .ToHashSet();
            var assignmentsByPair = new Dictionary<(Guid OrderId, Guid OrderLineId), TableBillLine>();
            if (target == PaymentTarget.DineIn)
            {
                var assignments = await LockTableBillLinesAsync(
                    organizationId, restaurantId, branchId, tableSessionId!.Value, tableBillId!.Value);
                assignmentsByPair = assignments.ToDictionary(
                    assignment => (assignment.OrderId, assignment.OrderLineId));
            }

            foreach (var allocation in paymentRequest.Allocations)
            {
                if (!linesByPair.TryGetValue((allocation.OrderId, allocation.OrderLineId), out var line))
                    return Results.Conflict(new { error = "La línea no pertenece al pedido indicado." });
                if (line.Status == OrderLineStatus.Cancelled)
                    return Results.Conflict(new { error = "No se puede cobrar una línea cancelada." });
                if (target == PaymentTarget.DineIn
                    && (!assignmentsByPair.TryGetValue((allocation.OrderId, allocation.OrderLineId), out var assignment)
                        || assignment.Quantity < 1))
                {
                    return Results.Conflict(new
                    {
                        error = "La línea no tiene una asignación cobrable en la cuenta indicada."
                    });
                }
            }

            var previousAllocations = await LoadPreviousAllocationsAsync(
                organizationId, restaurantId, branchId, target, orderId,
                tableSessionId, tableBillId, requestedPairs);
            var paidByPair = previousAllocations
                .GroupBy(allocation => (allocation.OrderId, allocation.OrderLineId))
                .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Amount));
            var cashSession = paymentRequest.Method == PaymentMethod.Cash
                ? await LockOpenMainCashSessionAsync(organizationId, restaurantId, branchId)
                : null;
            if (paymentRequest.Method == PaymentMethod.Cash && cashSession is null)
                return Results.Conflict(new
                {
                    error = "No existe una única sesión abierta de la caja MAIN en esta sucursal."
                });

            foreach (var allocation in paymentRequest.Allocations)
            {
                var line = linesByPair[(allocation.OrderId, allocation.OrderLineId)];
                var amounts = calculations[allocation.OrderId].Lines[line.OrderLineId];
                var payableAmount = target == PaymentTarget.Counter
                    ? amounts.NetAmount
                    : checked(amounts.NetUnitAmount
                        * assignmentsByPair[(allocation.OrderId, allocation.OrderLineId)].Quantity);
                var paidAmount = paidByPair.GetValueOrDefault((allocation.OrderId, allocation.OrderLineId));
                if (paidAmount > payableAmount
                    || allocation.Amount > payableAmount - paidAmount)
                {
                    return Results.Conflict(new
                    {
                        error = "El importe solicitado supera el saldo pendiente de una o más líneas."
                    });
                }
            }

            var now = UtcNow();
            var payment = new Payment
            {
                PaymentId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                OrderId = target == PaymentTarget.Counter ? orderId : null,
                TableSessionId = target == PaymentTarget.DineIn ? tableSessionId : null,
                TableBillId = target == PaymentTarget.DineIn ? tableBillId : null,
                Method = paymentRequest.Method,
                Amount = paymentRequest.Amount,
                ExternalReference = paymentRequest.ExternalReference,
                CashSessionId = cashSession?.CashSessionId,
                IdempotencyKey = paymentRequest.IdempotencyKey,
                RecordedAtUtc = now,
                RecordedByUserId = actorId
            };
            db.Payments.Add(payment);

            var newAllocations = paymentRequest.Allocations.Select(allocation => new PaymentAllocation
            {
                PaymentAllocationId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                PaymentId = payment.PaymentId,
                OrderId = allocation.OrderId,
                OrderLineId = allocation.OrderLineId,
                Amount = allocation.Amount,
                CreatedAtUtc = now,
                CreatedByUserId = actorId
            }).ToArray();
            db.PaymentAllocations.AddRange(newAllocations);

            CashMovement? movement = null;
            if (cashSession is not null)
            {
                movement = new CashMovement
                {
                    CashMovementId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    CashSessionId = cashSession.CashSessionId,
                    PaymentId = payment.PaymentId,
                    Direction = CashMovementDirection.In,
                    ReasonCode = "SALE_PAYMENT",
                    Amount = payment.Amount,
                    IdempotencyKey = paymentRequest.IdempotencyKey,
                    OccurredAtUtc = now,
                    ActorUserId = actorId
                };
                db.CashMovements.Add(movement);
            }

            var statusError = await UpdatePaymentStatusesAsync(
                organizationId, affectedOrderIds, orders, lines, calculations, newAllocations, now);
            if (statusError is not null)
                return Results.Conflict(new { error = statusError });

            if (cashSession is not null)
                InvalidateCashSessionVersion(cashSession);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(PaymentResponse(
                payment,
                newAllocations.Select(ToAllocationResponse).ToArray(),
                movement?.CashMovementId));
        }
        catch (Exception exception) when (IsPaymentWriteRace(exception))
        {
            db.ChangeTracker.Clear();
            return await ResolvePaymentRaceAsync(
                organizationId, branchId, tenant.UserId!.Value, paymentRequest);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "El pedido o la cuenta cambió durante el cobro." });
        }
    }

    private async Task<List<PaymentAllocation>> LoadPreviousAllocationsAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        PaymentTarget target,
        Guid? orderId,
        Guid? tableSessionId,
        Guid? tableBillId,
        HashSet<(Guid OrderId, Guid OrderLineId)> pairs)
    {
        if (target == PaymentTarget.Counter)
        {
            var ids = pairs.Select(pair => pair.OrderLineId).ToArray();
            return await db.PaymentAllocations.AsNoTracking()
                .Where(allocation => allocation.OrganizationId == organizationId
                    && allocation.RestaurantId == restaurantId
                    && allocation.BranchId == branchId
                    && allocation.OrderId == orderId
                    && ids.Contains(allocation.OrderLineId))
                .ToListAsync(Ct);
        }

        var billPayments = await db.Payments.AsNoTracking()
            .Where(payment => payment.OrganizationId == organizationId
                && payment.RestaurantId == restaurantId
                && payment.BranchId == branchId
                && payment.TableSessionId == tableSessionId
                && payment.TableBillId == tableBillId)
            .Select(payment => payment.PaymentId)
            .ToArrayAsync(Ct);
        return billPayments.Length == 0
            ? []
            : await db.PaymentAllocations.AsNoTracking()
                .Where(allocation => allocation.OrganizationId == organizationId
                    && allocation.RestaurantId == restaurantId
                    && allocation.BranchId == branchId
                    && billPayments.Contains(allocation.PaymentId)
                    && pairs.Select(pair => pair.OrderId).Contains(allocation.OrderId)
                    && pairs.Select(pair => pair.OrderLineId).Contains(allocation.OrderLineId))
                .ToListAsync(Ct);
    }

    private async Task<string?> UpdatePaymentStatusesAsync(
        Guid organizationId,
        Guid[] orderIds,
        IReadOnlyList<Order> orders,
        IReadOnlyList<OrderLine> lines,
        IReadOnlyDictionary<Guid, OrderDiscountCalculation> calculations,
        IReadOnlyList<PaymentAllocation> newAllocations,
        DateTime now)
    {
        var activeLines = lines.Where(line => line.Status != OrderLineStatus.Cancelled).ToArray();
        var lineIds = activeLines.Select(line => line.OrderLineId).ToArray();
        var existingAllocations = lineIds.Length == 0
            ? []
            : await db.PaymentAllocations.AsNoTracking()
                .Where(allocation => allocation.OrganizationId == organizationId
                    && orderIds.Contains(allocation.OrderId)
                    && lineIds.Contains(allocation.OrderLineId))
                .ToListAsync(Ct);
        var paidByLine = existingAllocations
            .Concat(newAllocations)
            .GroupBy(allocation => (allocation.OrderId, allocation.OrderLineId))
            .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Amount));

        foreach (var order in orders)
        {
            var orderLines = activeLines.Where(line => line.OrderId == order.OrderId).ToArray();
            var payable = orderLines.Sum(line => calculations[order.OrderId].Lines[line.OrderLineId].NetAmount);
            var paid = orderLines.Sum(line => paidByLine.GetValueOrDefault((line.OrderId, line.OrderLineId)));
            if (paid > payable)
                return "Las asignaciones pagadas superan el importe cobrable de un pedido.";

            var status = payable == 0m
                ? OrderPaymentStatus.Paid
                : paid == 0m
                    ? OrderPaymentStatus.Unpaid
                    : paid == payable
                    ? OrderPaymentStatus.Paid
                    : OrderPaymentStatus.PartiallyPaid;
            if (order.PaymentStatus != status)
            {
                order.PaymentStatus = status;
                order.UpdatedAtUtc = now;
            }
        }
        return null;
    }

    private async Task<IResult> ResolvePaymentRaceAsync(
        Guid organizationId,
        Guid branchId,
        Guid actorId,
        NormalizedPayment request)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, Ct);
        var existing = await db.Payments.AsNoTracking().SingleOrDefaultAsync(payment =>
            payment.OrganizationId == organizationId
            && payment.BranchId == branchId
            && payment.RecordedByUserId == actorId
            && payment.IdempotencyKey == request.IdempotencyKey, Ct);
        if (existing is null)
            return Results.Conflict(new { error = "El cobro coincidió con otra escritura; vuelve a consultar el saldo." });
        if (!await PaymentMatchesRequestAsync(existing, request))
            return IdempotencyConflict();

        var response = await PaymentReceiptAsync(existing);
        await transaction.CommitAsync(Ct);
        return Results.Ok(response);
    }

    private async Task<bool> PaymentMatchesRequestAsync(Payment payment, NormalizedPayment request)
    {
        if (payment.Method != request.Method
            || payment.Amount != request.Amount
            || payment.ExternalReference != request.ExternalReference
            || payment.OrderId != request.OrderId
            || payment.TableSessionId != request.TableSessionId
            || payment.TableBillId != request.TableBillId)
        {
            return false;
        }

        var allocations = await db.PaymentAllocations.AsNoTracking()
            .Where(allocation => allocation.OrganizationId == payment.OrganizationId
                && allocation.RestaurantId == payment.RestaurantId
                && allocation.BranchId == payment.BranchId
                && allocation.PaymentId == payment.PaymentId)
            .OrderBy(allocation => allocation.OrderId)
            .ThenBy(allocation => allocation.OrderLineId)
            .ToListAsync(Ct);
        return allocations.Count == request.Allocations.Count
            && allocations.Zip(request.Allocations).All(pair =>
                pair.First.OrderId == pair.Second.OrderId
                && pair.First.OrderLineId == pair.Second.OrderLineId
                && pair.First.Amount == pair.Second.Amount);
    }

    private async Task<Payment?> LockIdempotentPaymentAsync(
        Guid organizationId, Guid branchId, Guid actorId, Guid idempotencyKey) =>
        await db.Payments.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.Payment WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND BranchId = {branchId}
                    AND RecordedByUserId = {actorId}
                    AND IdempotencyKey = {idempotencyKey}
                """)
            .SingleOrDefaultAsync(Ct);

    private async Task<CashSession?> LockOpenMainCashSessionAsync(
        Guid organizationId, Guid restaurantId, Guid branchId)
    {
        var register = await LockMainCashRegisterAsync(organizationId, restaurantId, branchId);
        if (register is null || register.Status != CashRegisterStatus.Active)
            return null;
        return await LockOpenCashSessionAsync(
            organizationId, restaurantId, branchId, register.CashRegisterId);
    }

    private Task<TableBill?> LockTableBillAsync(
        Guid organizationId, Guid restaurantId, Guid branchId,
        Guid tableSessionId, Guid tableBillId) =>
        db.TableBills.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.TableBill WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND TableSessionId = {tableSessionId}
                    AND TableBillId = {tableBillId}
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<List<TableBillLine>> LockTableBillLinesAsync(
        Guid organizationId, Guid restaurantId, Guid branchId,
        Guid tableSessionId, Guid tableBillId) =>
        db.TableBillLines.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.TableBillLine WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND TableSessionId = {tableSessionId}
                    AND TableBillId = {tableBillId}
                ORDER BY OrderId, OrderLineId
                """)
            .ToListAsync(Ct);

    private async Task<PaymentResponse> PaymentReceiptAsync(Payment payment)
    {
        var allocations = await db.PaymentAllocations.AsNoTracking()
            .Where(allocation => allocation.OrganizationId == payment.OrganizationId
                && allocation.RestaurantId == payment.RestaurantId
                && allocation.BranchId == payment.BranchId
                && allocation.PaymentId == payment.PaymentId)
            .OrderBy(allocation => allocation.OrderId)
            .ThenBy(allocation => allocation.OrderLineId)
            .ToListAsync(Ct);
        var movementId = await db.CashMovements.AsNoTracking()
            .Where(movement => movement.OrganizationId == payment.OrganizationId
                && movement.RestaurantId == payment.RestaurantId
                && movement.BranchId == payment.BranchId
                && movement.PaymentId == payment.PaymentId)
            .Select(movement => (Guid?)movement.CashMovementId)
            .SingleOrDefaultAsync(Ct);
        return PaymentResponse(payment, allocations.Select(ToAllocationResponse).ToArray(), movementId);
    }

    private Task<Dictionary<Guid, Guid>> LoadCashMovementIdsAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid[] paymentIds) =>
        paymentIds.Length == 0
            ? Task.FromResult(new Dictionary<Guid, Guid>())
            : db.CashMovements.AsNoTracking()
                .Where(movement => movement.OrganizationId == organizationId
                    && movement.RestaurantId == restaurantId
                    && movement.BranchId == branchId
                    && movement.PaymentId.HasValue
                    && paymentIds.Contains(movement.PaymentId.Value))
                .ToDictionaryAsync(movement => movement.PaymentId!.Value, movement => movement.CashMovementId, Ct);

    private static NormalizedPaymentResult NormalizePayment(
        RecordPaymentRequest request,
        PaymentTarget target,
        Guid? orderId,
        Guid? tableSessionId,
        Guid? tableBillId)
    {
        var method = request.Method switch
        {
            "Cash" => PaymentMethod.Cash,
            "Card" => PaymentMethod.Card,
            "BankTransfer" => PaymentMethod.BankTransfer,
            _ => (PaymentMethod?)null
        };
        if (method is null)
            return NormalizedPaymentResult.Invalid("Method debe ser Cash, Card o BankTransfer.");
        if (request.IdempotencyKey == Guid.Empty)
            return NormalizedPaymentResult.Invalid("IdempotencyKey debe ser un GUID no vacío.");
        if (request.Amount <= 0m || request.Amount > MaximumAmount
            || decimal.Round(request.Amount, 2) != request.Amount)
        {
            return NormalizedPaymentResult.Invalid(
                "Amount debe ser positivo, tener máximo dos decimales y estar dentro del máximo permitido.");
        }
        var externalReference = string.IsNullOrWhiteSpace(request.ExternalReference)
            ? null
            : request.ExternalReference.Trim();
        if (externalReference?.Length > 100)
            return NormalizedPaymentResult.Invalid("ExternalReference admite hasta 100 caracteres.");
        if (request.Allocations is null || request.Allocations.Count == 0)
            return NormalizedPaymentResult.Invalid("Debe incluirse al menos una asignación.");
        if (request.Allocations.Any(allocation => allocation is null
            || allocation.OrderId == Guid.Empty
            || allocation.OrderLineId == Guid.Empty
            || allocation.Amount <= 0m
            || allocation.Amount > MaximumAmount
            || decimal.Round(allocation.Amount, 2) != allocation.Amount))
        {
            return NormalizedPaymentResult.Invalid(
                "Cada asignación requiere IDs válidos e importe positivo con máximo dos decimales.");
        }

        var allocations = request.Allocations
            .Select(allocation => new NormalizedPaymentAllocation(
                allocation!.OrderId, allocation.OrderLineId, allocation.Amount))
            .OrderBy(allocation => allocation.OrderId)
            .ThenBy(allocation => allocation.OrderLineId)
            .ToArray();
        if (allocations.Select(allocation => (allocation.OrderId, allocation.OrderLineId))
            .Distinct().Count() != allocations.Length)
        {
            return NormalizedPaymentResult.Invalid("No se puede repetir un pedido y línea en las asignaciones.");
        }

        decimal allocationTotal;
        try
        {
            allocationTotal = allocations.Aggregate(0m, (total, allocation) =>
                checked(total + allocation.Amount));
        }
        catch (OverflowException)
        {
            return NormalizedPaymentResult.Invalid("La suma de las asignaciones excede el máximo permitido.");
        }
        if (allocationTotal != request.Amount)
            return NormalizedPaymentResult.Invalid("Amount debe ser igual a la suma de las asignaciones.");

        return new NormalizedPaymentResult(new NormalizedPayment(
            target, orderId, tableSessionId, tableBillId, method.Value, request.Amount,
            externalReference, request.IdempotencyKey, allocations), null);
    }

    private static PaymentResponse PaymentResponse(
        Payment payment,
        IReadOnlyList<PaymentAllocationResponse> allocations,
        Guid? cashMovementId) =>
        new(
            payment.PaymentId,
            payment.Method.ToString(),
            payment.Amount,
            payment.ExternalReference,
            payment.OrderId,
            payment.TableSessionId,
            payment.TableBillId,
            payment.CashSessionId,
            cashMovementId,
            DateTime.SpecifyKind(payment.RecordedAtUtc, DateTimeKind.Utc),
            allocations);

    private static PaymentAllocationResponse ToAllocationResponse(PaymentAllocation allocation) =>
        new(allocation.OrderId, allocation.OrderLineId, allocation.Amount);

    private static bool IsPaymentWriteRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 or 547 };

    private enum PaymentTarget : byte { Counter = 1, DineIn = 2 }

    private sealed record NormalizedPayment(
        PaymentTarget Target,
        Guid? OrderId,
        Guid? TableSessionId,
        Guid? TableBillId,
        PaymentMethod Method,
        decimal Amount,
        string? ExternalReference,
        Guid IdempotencyKey,
        IReadOnlyList<NormalizedPaymentAllocation> Allocations);

    private sealed record NormalizedPaymentAllocation(Guid OrderId, Guid OrderLineId, decimal Amount);

    private sealed record NormalizedPaymentResult(NormalizedPayment? Value, string? Error)
    {
        public static NormalizedPaymentResult Invalid(string error) => new(null, error);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RecordPaymentRequest(
    [property: JsonRequired] string? Method,
    [property: JsonRequired] decimal Amount,
    string? ExternalReference,
    [property: JsonRequired] Guid IdempotencyKey,
    [property: JsonRequired] IReadOnlyList<RecordPaymentAllocationRequest?>? Allocations);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RecordPaymentAllocationRequest(
    [property: JsonRequired] Guid OrderId,
    [property: JsonRequired] Guid OrderLineId,
    [property: JsonRequired] decimal Amount);

internal sealed record OrderPaymentSummaryResponse(
    Guid OrderId,
    string Channel,
    string Status,
    string PaymentStatus,
    decimal Amount,
    decimal PaidAmount,
    decimal BalanceAmount,
    IReadOnlyList<PaymentLineBalanceResponse> Lines,
    IReadOnlyList<PaymentResponse> Payments);

internal sealed record TableBillPaymentSummaryResponse(
    Guid TableSessionId,
    string SessionStatus,
    Guid TableBillId,
    short BillNumber,
    string BillStatus,
    decimal Amount,
    decimal PaidAmount,
    decimal BalanceAmount,
    IReadOnlyList<TableBillPaymentLineResponse> Lines,
    IReadOnlyList<PaymentResponse> Payments);

internal sealed record PaymentLineBalanceResponse(
    Guid OrderId,
    Guid OrderLineId,
    string Status,
    int Quantity,
    int AssignedQuantity,
    decimal UnitAmount,
    decimal GrossUnitAmount,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal? DiscountPercentage,
    decimal? OrderDiscountPercentage,
    decimal Amount,
    decimal PaidAmount,
    decimal BalanceAmount);

internal sealed record TableBillPaymentLineResponse(
    Guid OrderId,
    long OrderNumber,
    Guid OrderLineId,
    string Status,
    int AssignedQuantity,
    decimal UnitAmount,
    decimal GrossUnitAmount,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal? DiscountPercentage,
    decimal? OrderDiscountPercentage,
    decimal Amount,
    decimal PaidAmount,
    decimal BalanceAmount);

internal sealed record PaymentResponse(
    Guid PaymentId,
    string Method,
    decimal Amount,
    string? ExternalReference,
    Guid? OrderId,
    Guid? TableSessionId,
    Guid? TableBillId,
    Guid? CashSessionId,
    Guid? CashMovementId,
    DateTime RecordedAtUtc,
    IReadOnlyList<PaymentAllocationResponse> Allocations);

internal sealed record PaymentAllocationResponse(Guid OrderId, Guid OrderLineId, decimal Amount);
