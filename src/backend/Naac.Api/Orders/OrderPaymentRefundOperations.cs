using System.Data;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Organizations;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    private static readonly HashSet<string> PaymentRefundReasonCodes = new(StringComparer.Ordinal)
    {
        "CUSTOMER_REQUEST",
        "DUPLICATE_ORDER",
        "ITEM_UNAVAILABLE",
        "ORDER_ENTRY_ERROR",
        "PAYMENT_ISSUE",
        "OPERATIONAL_ISSUE",
        "RESTAURANT_DELIVERY_ERROR",
        "SAFETY_OR_FRAUD",
        "OTHER"
    };

    internal async Task<IResult> PaymentRefundContextAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid paymentId,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "payments.refund_cash", http);
        if (denial is not null) return denial;

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, Ct);
        var payment = await db.Payments.AsNoTracking().SingleOrDefaultAsync(payment =>
            payment.OrganizationId == organizationId
            && payment.RestaurantId == restaurantId
            && payment.BranchId == branchId
            && payment.PaymentId == paymentId, Ct);
        if (payment is null) return Results.NotFound();

        var allocations = await (
            from allocation in db.PaymentAllocations.AsNoTracking()
            join line in db.OrderLines.AsNoTracking()
                on new
                {
                    allocation.OrganizationId,
                    allocation.RestaurantId,
                    allocation.BranchId,
                    allocation.OrderId,
                    allocation.OrderLineId
                }
                equals new
                {
                    line.OrganizationId,
                    line.RestaurantId,
                    line.BranchId,
                    line.OrderId,
                    line.OrderLineId
                }
            where allocation.OrganizationId == organizationId
                && allocation.RestaurantId == restaurantId
                && allocation.BranchId == branchId
                && allocation.PaymentId == paymentId
            orderby allocation.OrderId, allocation.OrderLineId
            select new PaymentRefundContextSource(
                allocation.OrderId,
                allocation.OrderLineId,
                line.ProductNameSnapshot,
                line.VariantNameSnapshot,
                line.Status,
                allocation.Amount))
            .ToListAsync(Ct);

        var refundRows = await db.PaymentRefunds.AsNoTracking()
            .Where(refund => refund.OrganizationId == organizationId
                && refund.RestaurantId == restaurantId
                && refund.BranchId == branchId
                && refund.PaymentId == paymentId)
            .ToListAsync(Ct);
        var refundAllocations = await db.PaymentRefundAllocations.AsNoTracking()
            .Where(allocation => allocation.OrganizationId == organizationId
                && allocation.RestaurantId == restaurantId
                && allocation.BranchId == branchId
                && allocation.PaymentId == paymentId)
            .ToListAsync(Ct);

        var refundedByAllocation = refundAllocations
            .GroupBy(allocation => (allocation.OrderId, allocation.OrderLineId))
            .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Amount));
        var refundedAmount = refundRows.Sum(refund => refund.Amount);
        if (refundedAmount > payment.Amount
            || allocations.Any(allocation =>
                refundedByAllocation.GetValueOrDefault((allocation.OrderId, allocation.OrderLineId))
                    > allocation.PaidAmount))
        {
            return Results.Conflict(new { error = "Los reembolsos existentes superan el importe pagado." });
        }

        var allocationResponses = allocations.Select(allocation =>
        {
            var refunded = refundedByAllocation.GetValueOrDefault(
                (allocation.OrderId, allocation.OrderLineId));
            var eligible = payment.Method == PaymentMethod.Cash
                && allocation.LineStatus == OrderLineStatus.Cancelled
                    ? allocation.PaidAmount - refunded
                    : 0m;
            return new PaymentRefundContextAllocationResponse(
                allocation.OrderId,
                allocation.OrderLineId,
                allocation.ProductNameSnapshot,
                allocation.VariantNameSnapshot,
                allocation.LineStatus.ToString(),
                allocation.PaidAmount,
                refunded,
                eligible);
        }).ToArray();

        await transaction.CommitAsync(Ct);
        return Results.Ok(new PaymentRefundContextResponse(
            payment.PaymentId,
            payment.Method.ToString(),
            payment.Amount,
            refundedAmount,
            allocationResponses.Sum(allocation => allocation.EligibleAmount),
            allocationResponses));
    }

    internal async Task<IResult> RecordPaymentRefundAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid paymentId,
        RecordPaymentRefundRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "payments.refund_cash", http);
        if (denial is not null) return denial;

        var normalized = NormalizePaymentRefund(request);
        if (normalized.Error is not null)
            return Results.BadRequest(new { error = normalized.Error });
        var refundRequest = normalized.Value!;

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
            var existing = await LockIdempotentPaymentRefundAsync(
                organizationId, branchId, actorId, refundRequest.IdempotencyKey);
            if (existing is not null)
            {
                if (!await PaymentRefundMatchesRequestAsync(existing, paymentId, refundRequest))
                    return IdempotencyConflict();

                var existingResponse = await PaymentRefundReceiptAsync(existing);
                await transaction.CommitAsync(Ct);
                return Results.Ok(existingResponse);
            }

            var payment = await db.Payments.AsNoTracking().SingleOrDefaultAsync(payment =>
                payment.OrganizationId == organizationId
                && payment.RestaurantId == restaurantId
                && payment.BranchId == branchId
                && payment.PaymentId == paymentId, Ct);
            if (payment is null) return Results.NotFound();
            if (payment.Method != PaymentMethod.Cash)
                return Results.Conflict(new { error = "Solo se pueden reembolsar pagos en efectivo." });

            var requestedPairs = refundRequest.Allocations
                .Select(allocation => (allocation.OrderId, allocation.OrderLineId))
                .ToHashSet();
            var initialPaymentAllocations = await db.PaymentAllocations.AsNoTracking()
                .Where(allocation => allocation.OrganizationId == organizationId
                    && allocation.RestaurantId == restaurantId
                    && allocation.BranchId == branchId
                    && allocation.PaymentId == paymentId)
                .OrderBy(allocation => allocation.OrderId)
                .ThenBy(allocation => allocation.OrderLineId)
                .ToListAsync(Ct);
            var initialAllocationPairs = initialPaymentAllocations
                .Select(allocation => (allocation.OrderId, allocation.OrderLineId))
                .ToHashSet();
            if (requestedPairs.Any(pair => !initialAllocationPairs.Contains(pair)))
                return Results.Conflict(new { error = "La asignación no pertenece al pago indicado." });

            var affectedOrderIds = refundRequest.Allocations
                .Select(allocation => allocation.OrderId)
                .Distinct()
                .Order()
                .ToArray();
            var linesByPair = new Dictionary<(Guid OrderId, Guid OrderLineId), OrderLine>();
            foreach (var affectedOrderId in affectedOrderIds)
            {
                var order = await LockOrderAsync(
                    organizationId, restaurantId, branchId, affectedOrderId);
                if (order is null) return Results.NotFound();

                var lines = await LockOrderLinesAsync(
                    organizationId, restaurantId, branchId, affectedOrderId);
                foreach (var line in lines)
                {
                    if (requestedPairs.Contains((line.OrderId, line.OrderLineId)))
                        linesByPair.Add((line.OrderId, line.OrderLineId), line);
                }
            }

            foreach (var pair in requestedPairs)
            {
                if (!linesByPair.TryGetValue(pair, out var line))
                    return Results.Conflict(new { error = "La línea no pertenece al pago indicado." });
                if (line.Status != OrderLineStatus.Cancelled)
                    return Results.Conflict(new { error = "Solo se pueden reembolsar líneas canceladas." });
            }

            var lockedPayment = await LockPaymentForRefundAsync(
                organizationId, restaurantId, branchId, paymentId);
            if (lockedPayment is null) return Results.NotFound();
            if (lockedPayment.Method != PaymentMethod.Cash)
                return Results.Conflict(new { error = "Solo se pueden reembolsar pagos en efectivo." });

            var paymentAllocations = await LockPaymentAllocationsForRefundAsync(
                organizationId, restaurantId, branchId, paymentId);
            var allocationsByPair = paymentAllocations.ToDictionary(
                allocation => (allocation.OrderId, allocation.OrderLineId));
            if (requestedPairs.Any(pair => !allocationsByPair.ContainsKey(pair)))
                return Results.Conflict(new { error = "La asignación no pertenece al pago indicado." });

            var previousRefundAllocations = await LockPaymentRefundAllocationsAsync(
                organizationId, restaurantId, branchId, paymentId);
            if (previousRefundAllocations.Sum(allocation => allocation.Amount)
                + refundRequest.Amount > lockedPayment.Amount)
            {
                return Results.Conflict(new
                {
                    error = "El importe solicitado supera el saldo total disponible para reembolso."
                });
            }
            var refundedByPair = previousRefundAllocations
                .GroupBy(allocation => (allocation.OrderId, allocation.OrderLineId))
                .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Amount));
            foreach (var allocation in refundRequest.Allocations)
            {
                var pair = (allocation.OrderId, allocation.OrderLineId);
                var paidAmount = allocationsByPair[pair].Amount;
                var refundedAmount = refundedByPair.GetValueOrDefault(pair);
                if (refundedAmount > paidAmount
                    || allocation.Amount > paidAmount - refundedAmount)
                {
                    return Results.Conflict(new
                    {
                        error = "El importe solicitado supera el saldo disponible para reembolso."
                    });
                }
            }

            var cashSession = await LockOpenMainCashSessionAsync(
                organizationId, restaurantId, branchId);
            if (cashSession is null)
                return Results.Conflict(new
                {
                    error = "No existe una única sesión abierta de la caja MAIN en esta sucursal."
                });

            if (await LockCashMovementByIdempotencyAsync(
                organizationId, branchId, actorId, refundRequest.IdempotencyKey) is not null)
            {
                return Results.Conflict(new
                {
                    error = "La clave de idempotencia ya se utilizó en otro movimiento de caja."
                });
            }

            var now = UtcNow();
            var refund = new PaymentRefund
            {
                PaymentRefundId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                PaymentId = paymentId,
                CashSessionId = cashSession.CashSessionId,
                Amount = refundRequest.Amount,
                ReasonCode = refundRequest.ReasonCode,
                ReasonText = refundRequest.ReasonText,
                IdempotencyKey = refundRequest.IdempotencyKey,
                RefundedAtUtc = now,
                RefundedByUserId = actorId
            };
            db.PaymentRefunds.Add(refund);
            var refundAllocations = refundRequest.Allocations.Select(allocation =>
                new PaymentRefundAllocation
                {
                    PaymentRefundAllocationId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    PaymentRefundId = refund.PaymentRefundId,
                    PaymentId = paymentId,
                    OrderId = allocation.OrderId,
                    OrderLineId = allocation.OrderLineId,
                    Amount = allocation.Amount,
                    CreatedAtUtc = now,
                    CreatedByUserId = actorId
                }).ToArray();
            db.PaymentRefundAllocations.AddRange(refundAllocations);
            var movement = new CashMovement
            {
                CashMovementId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                CashSessionId = cashSession.CashSessionId,
                RefundId = refund.PaymentRefundId,
                Direction = CashMovementDirection.Out,
                ReasonCode = "CASH_REFUND",
                Amount = refund.Amount,
                ReasonText = refund.ReasonText,
                IdempotencyKey = refundRequest.IdempotencyKey,
                OccurredAtUtc = now,
                ActorUserId = actorId
            };
            db.CashMovements.Add(movement);
            InvalidateCashSessionVersion(cashSession);
            OrganizationManagementEndpoints.Audit(
                db, tenant, "payments.cash_refunded", nameof(PaymentRefund), refund.PaymentRefundId,
                new
                {
                    restaurantId,
                    branchId,
                    paymentId,
                    cashSessionId = cashSession.CashSessionId,
                    refund.Amount,
                    refund.ReasonCode,
                    refund.ReasonText,
                    allocations = refundAllocations.Select(allocation => new
                    {
                        allocation.OrderId,
                        allocation.OrderLineId,
                        allocation.Amount
                    })
                });

            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(PaymentRefundResponse(
                refund, refundAllocations, movement.CashMovementId));
        }
        catch (Exception exception) when (IsPaymentRefundWriteRace(exception))
        {
            return await ResolvePaymentRefundRaceAsync(
                organizationId, branchId, tenant.UserId!.Value, paymentId, refundRequest);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new
            {
                error = "La caja cambió durante el reembolso. Actualiza y reintenta."
            });
        }
    }

    private async Task<IResult> ResolvePaymentRefundRaceAsync(
        Guid organizationId,
        Guid branchId,
        Guid actorId,
        Guid paymentId,
        NormalizedPaymentRefund request)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, Ct);
        var existing = await db.PaymentRefunds.AsNoTracking().SingleOrDefaultAsync(refund =>
            refund.OrganizationId == organizationId
            && refund.BranchId == branchId
            && refund.RefundedByUserId == actorId
            && refund.IdempotencyKey == request.IdempotencyKey, Ct);
        if (existing is null || !await PaymentRefundMatchesRequestAsync(existing, paymentId, request))
            return Results.Conflict(new
            {
                error = "El reembolso o el saldo cambió durante la operación. Actualiza y reintenta."
            });

        var response = await PaymentRefundReceiptAsync(existing);
        await transaction.CommitAsync(Ct);
        return Results.Ok(response);
    }

    private async Task<bool> PaymentRefundMatchesRequestAsync(
        PaymentRefund existing,
        Guid paymentId,
        NormalizedPaymentRefund request)
    {
        if (existing.PaymentId != paymentId
            || existing.ReasonCode != request.ReasonCode
            || existing.ReasonText != request.ReasonText)
        {
            return false;
        }

        var allocations = await db.PaymentRefundAllocations.AsNoTracking()
            .Where(allocation => allocation.OrganizationId == existing.OrganizationId
                && allocation.RestaurantId == existing.RestaurantId
                && allocation.BranchId == existing.BranchId
                && allocation.PaymentRefundId == existing.PaymentRefundId)
            .OrderBy(allocation => allocation.OrderId)
            .ThenBy(allocation => allocation.OrderLineId)
            .ToListAsync(Ct);
        return allocations.Count == request.Allocations.Count
            && allocations.Zip(request.Allocations).All(pair =>
                pair.First.OrderId == pair.Second.OrderId
                && pair.First.OrderLineId == pair.Second.OrderLineId
                && pair.First.Amount == pair.Second.Amount);
    }

    private async Task<PaymentRefundResponse> PaymentRefundReceiptAsync(PaymentRefund refund)
    {
        var allocations = await db.PaymentRefundAllocations.AsNoTracking()
            .Where(allocation => allocation.OrganizationId == refund.OrganizationId
                && allocation.RestaurantId == refund.RestaurantId
                && allocation.BranchId == refund.BranchId
                && allocation.PaymentRefundId == refund.PaymentRefundId)
            .OrderBy(allocation => allocation.OrderId)
            .ThenBy(allocation => allocation.OrderLineId)
            .ToArrayAsync(Ct);
        var movementId = await db.CashMovements.AsNoTracking()
            .Where(movement => movement.OrganizationId == refund.OrganizationId
                && movement.RestaurantId == refund.RestaurantId
                && movement.BranchId == refund.BranchId
                && movement.RefundId == refund.PaymentRefundId)
            .Select(movement => movement.CashMovementId)
            .SingleAsync(Ct);
        return PaymentRefundResponse(refund, allocations, movementId);
    }

    private async Task<PaymentRefund?> LockIdempotentPaymentRefundAsync(
        Guid organizationId,
        Guid branchId,
        Guid actorId,
        Guid idempotencyKey) =>
        await db.PaymentRefunds.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.PaymentRefund WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND BranchId = {branchId}
                    AND RefundedByUserId = {actorId}
                    AND IdempotencyKey = {idempotencyKey}
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<Payment?> LockPaymentForRefundAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid paymentId) =>
        db.Payments.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.Payment WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND PaymentId = {paymentId}
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<List<PaymentAllocation>> LockPaymentAllocationsForRefundAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid paymentId) =>
        db.PaymentAllocations.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.PaymentAllocation WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND PaymentId = {paymentId}
                ORDER BY OrderId, OrderLineId
                """)
            .ToListAsync(Ct);

    private Task<List<PaymentRefundAllocation>> LockPaymentRefundAllocationsAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid paymentId) =>
        db.PaymentRefundAllocations.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.PaymentRefundAllocation WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND PaymentId = {paymentId}
                ORDER BY OrderId, OrderLineId, PaymentRefundAllocationId
                """)
            .ToListAsync(Ct);

    private static NormalizedPaymentRefundResult NormalizePaymentRefund(
        RecordPaymentRefundRequest request)
    {
        var reasonText = CleanCancellationText(request.ReasonText);
        if (request.ReasonCode is null
            || !PaymentRefundReasonCodes.Contains(request.ReasonCode)
            || reasonText is { Length: > 500 }
            || request.ReasonCode == "OTHER" && reasonText is null)
        {
            return NormalizedPaymentRefundResult.Invalid(
                "Indica una categoría válida y un texto de hasta 500 caracteres; OTHER requiere descripción.");
        }
        if (request.IdempotencyKey == Guid.Empty)
            return NormalizedPaymentRefundResult.Invalid("IdempotencyKey es obligatoria.");
        if (request.Allocations is null || request.Allocations.Count == 0
            || request.Allocations.Any(allocation => allocation is null))
        {
            return NormalizedPaymentRefundResult.Invalid("Incluye al menos una asignación de reembolso válida.");
        }

        var allocations = new List<NormalizedPaymentRefundAllocation>(request.Allocations.Count);
        var pairs = new HashSet<(Guid OrderId, Guid OrderLineId)>();
        decimal amount = 0m;
        try
        {
            foreach (var allocation in request.Allocations)
            {
                if (allocation!.OrderId == Guid.Empty || allocation.OrderLineId == Guid.Empty)
                    return NormalizedPaymentRefundResult.Invalid("OrderId y OrderLineId son obligatorios.");
                if (allocation.Amount <= 0m
                    || allocation.Amount > MaximumCashAmount
                    || decimal.Round(allocation.Amount, 2) != allocation.Amount)
                {
                    return NormalizedPaymentRefundResult.Invalid(
                        "Cada importe debe ser positivo, COP y tener máximo dos decimales.");
                }
                if (!pairs.Add((allocation.OrderId, allocation.OrderLineId)))
                    return NormalizedPaymentRefundResult.Invalid(
                        "No se puede repetir un pedido y línea en las asignaciones.");
                amount = checked(amount + allocation.Amount);
                if (amount > MaximumCashAmount)
                    return NormalizedPaymentRefundResult.Invalid(
                        "La suma de los reembolsos excede el máximo permitido.");
                allocations.Add(new NormalizedPaymentRefundAllocation(
                    allocation.OrderId, allocation.OrderLineId, allocation.Amount));
            }
        }
        catch (OverflowException)
        {
            return NormalizedPaymentRefundResult.Invalid("La suma de las asignaciones excede el máximo permitido.");
        }

        return new NormalizedPaymentRefundResult(
            new NormalizedPaymentRefund(
                request.ReasonCode,
                reasonText,
                request.IdempotencyKey,
                amount,
                allocations.OrderBy(allocation => allocation.OrderId)
                    .ThenBy(allocation => allocation.OrderLineId)
                    .ToArray()),
            null);
    }

    private static PaymentRefundResponse PaymentRefundResponse(
        PaymentRefund refund,
        IReadOnlyList<PaymentRefundAllocation> allocations,
        Guid cashMovementId) =>
        new(
            refund.PaymentRefundId,
            refund.PaymentId,
            refund.CashSessionId,
            refund.Amount,
            refund.ReasonCode,
            refund.ReasonText,
            DateTime.SpecifyKind(refund.RefundedAtUtc, DateTimeKind.Utc),
            cashMovementId,
            allocations.Select(allocation => new PaymentRefundAllocationResponse(
                allocation.OrderId, allocation.OrderLineId, allocation.Amount)).ToArray());

    private static bool IsPaymentRefundWriteRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 or 547 };

    private sealed record PaymentRefundContextSource(
        Guid OrderId,
        Guid OrderLineId,
        string ProductNameSnapshot,
        string? VariantNameSnapshot,
        OrderLineStatus LineStatus,
        decimal PaidAmount);

    private sealed record NormalizedPaymentRefund(
        string ReasonCode,
        string? ReasonText,
        Guid IdempotencyKey,
        decimal Amount,
        IReadOnlyList<NormalizedPaymentRefundAllocation> Allocations);

    private sealed record NormalizedPaymentRefundAllocation(
        Guid OrderId,
        Guid OrderLineId,
        decimal Amount);

    private sealed record NormalizedPaymentRefundResult(
        NormalizedPaymentRefund? Value,
        string? Error)
    {
        public static NormalizedPaymentRefundResult Invalid(string error) => new(null, error);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RecordPaymentRefundRequest(
    [property: JsonRequired] string? ReasonCode,
    string? ReasonText,
    [property: JsonRequired] Guid IdempotencyKey,
    [property: JsonRequired] IReadOnlyList<RecordPaymentRefundAllocationRequest?>? Allocations);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RecordPaymentRefundAllocationRequest(
    [property: JsonRequired] Guid OrderId,
    [property: JsonRequired] Guid OrderLineId,
    [property: JsonRequired] decimal Amount);

internal sealed record PaymentRefundContextResponse(
    Guid PaymentId,
    string Method,
    decimal Amount,
    decimal RefundedAmount,
    decimal EligibleAmount,
    IReadOnlyList<PaymentRefundContextAllocationResponse> Allocations);

internal sealed record PaymentRefundContextAllocationResponse(
    Guid OrderId,
    Guid OrderLineId,
    string ProductNameSnapshot,
    string? VariantNameSnapshot,
    string LineStatus,
    decimal PaidAmount,
    decimal RefundedAmount,
    decimal EligibleAmount);

internal sealed record PaymentRefundResponse(
    Guid PaymentRefundId,
    Guid PaymentId,
    Guid CashSessionId,
    decimal Amount,
    string ReasonCode,
    string? ReasonText,
    DateTime RefundedAtUtc,
    Guid CashMovementId,
    IReadOnlyList<PaymentRefundAllocationResponse> Allocations);

internal sealed record PaymentRefundAllocationResponse(
    Guid OrderId,
    Guid OrderLineId,
    decimal Amount);
