using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Api.Organizations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Kitchen;

internal sealed class KitchenWorkflowService(
    NaacDbContext db,
    TenantContext tenant,
    PermissionResolver resolver)
{
    private CancellationToken _ct;

    internal async Task<IResult> TicketsContextAsync(Guid organizationId, HttpContext http)
    {
        _ct = http.RequestAborted;
        if (tenant.UserId is null || tenant.OrganizationId != organizationId)
            return Results.Forbid();

        var effective = await resolver.GetEffectivePermissionsAsync(http.User, organizationId, _ct);
        if (effective is null) return Results.Forbid();

        var readGrants = effective.Where(grant =>
            grant.PermissionKey == "kitchen.tickets.read").ToArray();
        if (readGrants.Length == 0) return Results.Forbid();

        var organizationRead = readGrants.Any(grant =>
            grant.ScopeType == nameof(MembershipRoleScopeType.Organization));
        var restaurantReadIds = readGrants
            .Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
            .Select(grant => grant.ResourceId)
            .Distinct()
            .ToArray();
        var branchReadIds = readGrants
            .Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
            .Select(grant => grant.ResourceId)
            .Distinct()
            .ToArray();
        var branches = await (
            from branch in db.Branches.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on new { branch.OrganizationId, branch.RestaurantId }
                equals new { restaurant.OrganizationId, restaurant.RestaurantId }
            where branch.OrganizationId == organizationId
                && branch.Status == BranchStatus.Active
                && restaurant.Status == RestaurantStatus.Active
                && (organizationRead
                    || restaurantReadIds.Contains(restaurant.RestaurantId)
                    || branchReadIds.Contains(branch.BranchId))
            orderby restaurant.Name, branch.Name
            select new
            {
                restaurant.RestaurantId,
                RestaurantName = restaurant.Name,
                branch.BranchId,
                BranchName = branch.Name
            }).ToListAsync(_ct);

        var actionGrants = effective
            .Where(grant => grant.PermissionKey is "kitchen.start" or "kitchen.mark_ready")
            .ToArray();
        bool Can(string permission, Guid restaurantId, Guid branchId) =>
            actionGrants.Any(grant => grant.PermissionKey == permission
                && (grant.ScopeType == nameof(MembershipRoleScopeType.Organization)
                    || grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant)
                        && grant.ResourceId == restaurantId
                    || grant.ScopeType == nameof(MembershipRoleScopeType.Branch)
                        && grant.ResourceId == branchId));

        var restaurants = branches
            .GroupBy(branch => new { branch.RestaurantId, branch.RestaurantName })
            .Select(group => new
            {
                restaurantId = group.Key.RestaurantId,
                name = group.Key.RestaurantName,
                branches = group.Select(branch => new
                {
                    branch.BranchId,
                    name = branch.BranchName,
                    canStart = Can("kitchen.start", branch.RestaurantId, branch.BranchId),
                    canMarkReady = Can("kitchen.mark_ready", branch.RestaurantId, branch.BranchId)
                }).ToArray()
            })
            .ToArray();

        return Results.Ok(restaurants);
    }

    internal async Task<IResult> TicketsAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        HttpContext http)
    {
        var denied = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "kitchen.tickets.read", http);
        if (denied is not null) return denied;

        var rows = await (
            from ticket in db.KitchenTickets.AsNoTracking()
            join round in db.KitchenRounds.AsNoTracking()
                on new
                {
                    ticket.OrganizationId,
                    ticket.RestaurantId,
                    ticket.BranchId,
                    ticket.OrderId,
                    ticket.KitchenRoundId
                }
                equals new
                {
                    round.OrganizationId,
                    round.RestaurantId,
                    round.BranchId,
                    round.OrderId,
                    round.KitchenRoundId
                }
            join order in db.Orders.AsNoTracking()
                on new { ticket.OrganizationId, ticket.RestaurantId, ticket.BranchId, ticket.OrderId }
                equals new { order.OrganizationId, order.RestaurantId, order.BranchId, order.OrderId }
            join station in db.KitchenStations.AsNoTracking()
                on new
                {
                    ticket.OrganizationId,
                    ticket.RestaurantId,
                    ticket.BranchId,
                    ticket.KitchenStationId
                }
                equals new
                {
                    station.OrganizationId,
                    station.RestaurantId,
                    station.BranchId,
                    station.KitchenStationId
                }
            join ticketLine in db.KitchenTicketLines.AsNoTracking()
                on new
                {
                    ticket.OrganizationId,
                    ticket.RestaurantId,
                    ticket.BranchId,
                    ticket.OrderId,
                    ticket.KitchenTicketId
                }
                equals new
                {
                    ticketLine.OrganizationId,
                    ticketLine.RestaurantId,
                    ticketLine.BranchId,
                    ticketLine.OrderId,
                    ticketLine.KitchenTicketId
                }
            join line in db.OrderLines.AsNoTracking()
                on new { ticketLine.OrganizationId, ticketLine.RestaurantId, ticketLine.OrderId, ticketLine.OrderLineId }
                equals new { line.OrganizationId, line.RestaurantId, line.OrderId, line.OrderLineId }
            where ticket.OrganizationId == organizationId
                && ticket.RestaurantId == restaurantId
                && ticket.BranchId == branchId
            select new KitchenTicketRow(
                ticket.KitchenTicketId,
                ticket.KitchenRoundId,
                round.RoundNumber,
                ticket.OrderId,
                order.OrderNumber,
                station.KitchenStationId,
                station.Code,
                station.Name,
                station.DisplayOrder,
                line.OrderLineId,
                line.ProductNameSnapshot,
                line.VariantNameSnapshot,
                line.Quantity,
                line.Status))
            .ToListAsync(_ct);

        var tickets = rows.GroupBy(row => new
            {
                row.KitchenTicketId,
                row.KitchenRoundId,
                row.RoundNumber,
                row.OrderId,
                row.OrderNumber,
                row.KitchenStationId,
                row.StationCode,
                row.StationName,
                row.StationDisplayOrder
            })
            .Select(group =>
            {
                var allLines = group.ToArray();
                var activeLines = allLines
                    .Where(line => line.Status is not (OrderLineStatus.Delivered or OrderLineStatus.Cancelled))
                    .OrderBy(line => line.OrderLineId)
                    .ToArray();
                if (activeLines.Length == 0) return null;

                return new KitchenTicketView(
                    group.Key.KitchenTicketId,
                    group.Key.KitchenRoundId,
                    group.Key.RoundNumber,
                    group.Key.OrderId,
                    group.Key.OrderNumber,
                    group.Key.KitchenStationId,
                    group.Key.StationCode,
                    group.Key.StationName,
                    group.Key.StationDisplayOrder,
                    AggregateTicketStatus(allLines.Select(line => line.Status)),
                    activeLines.Select(line => new KitchenTicketLineView(
                        line.OrderLineId,
                        line.ProductName,
                        line.VariantName,
                        line.Quantity,
                        line.Status.ToString()))
                        .ToArray());
            })
            .Where(ticket => ticket is not null)
            .Select(ticket => ticket!)
            .ToArray();

        var stations = tickets
            .GroupBy(ticket => new
            {
                ticket.KitchenStationId,
                ticket.StationCode,
                ticket.StationName,
                ticket.StationDisplayOrder
            })
            .OrderBy(group => group.Key.StationDisplayOrder)
            .ThenBy(group => group.Key.StationCode)
            .Select(group => new
            {
                stationId = group.Key.KitchenStationId,
                code = group.Key.StationCode,
                name = group.Key.StationName,
                tickets = group.OrderBy(ticket => ticket.RoundNumber)
                    .ThenBy(ticket => ticket.OrderNumber)
                    .ThenBy(ticket => ticket.KitchenTicketId)
                    .Select(ticket => new
                    {
                        ticket.KitchenTicketId,
                        ticket.KitchenRoundId,
                        ticket.RoundNumber,
                        ticket.OrderId,
                        ticket.OrderNumber,
                        status = ticket.Status,
                        lines = ticket.Lines
                    })
                    .ToArray()
            })
            .ToArray();

        return Results.Ok(new { stations });
    }

    internal Task<IResult> StartAsync(
        Guid organizationId, Guid restaurantId, Guid branchId, Guid orderId, Guid ticketId, Guid orderLineId,
        HttpContext http) =>
        TransitionAsync(
            organizationId, restaurantId, branchId, orderId, ticketId, orderLineId,
            "kitchen.start", OrderLineStatus.Queued, OrderLineStatus.Preparing, http);

    internal Task<IResult> MarkReadyAsync(
        Guid organizationId, Guid restaurantId, Guid branchId, Guid orderId, Guid ticketId, Guid orderLineId,
        HttpContext http) =>
        TransitionAsync(
            organizationId, restaurantId, branchId, orderId, ticketId, orderLineId,
            "kitchen.mark_ready", OrderLineStatus.Preparing, OrderLineStatus.Ready, http);

    internal Task<IResult> DeliverAsync(
        Guid organizationId, Guid restaurantId, Guid branchId, Guid orderId, Guid ticketId, Guid orderLineId,
        HttpContext http) =>
        TransitionAsync(
            organizationId, restaurantId, branchId, orderId, ticketId, orderLineId,
            "kitchen.mark_delivered", OrderLineStatus.Ready, OrderLineStatus.Delivered, http);

    private async Task<IResult> TransitionAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId,
        Guid ticketId,
        Guid orderLineId,
        string permission,
        OrderLineStatus fromStatus,
        OrderLineStatus toStatus,
        HttpContext http)
    {
        var denied = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, permission, http);
        if (denied is not null) return denied;

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, _ct);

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
                select branch.BranchId).AnyAsync(_ct);
            if (!activeScope)
                return Results.Conflict(new { error = "La sucursal y su restaurante deben estar activos." });

            var order = await db.Orders.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.[Order] WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                        AND OrderId = {orderId}
                    """)
                .SingleOrDefaultAsync(_ct);
            if (order is null) return Results.NotFound();
            if (order.Status != OrderStatus.Submitted)
                return Results.Conflict(new { error = "El pedido no está en preparación." });

            var line = await db.OrderLines.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderLine WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND OrderId = {orderId}
                        AND OrderLineId = {orderLineId}
                    """)
                .SingleOrDefaultAsync(_ct);
            if (line is null) return Results.NotFound();

            var belongsToTicket = await (
                from ticketLine in db.KitchenTicketLines.AsNoTracking()
                join ticket in db.KitchenTickets.AsNoTracking()
                    on new
                    {
                        ticketLine.OrganizationId,
                        ticketLine.RestaurantId,
                        ticketLine.BranchId,
                        ticketLine.OrderId,
                        ticketLine.KitchenTicketId
                    }
                    equals new
                    {
                        ticket.OrganizationId,
                        ticket.RestaurantId,
                        ticket.BranchId,
                        ticket.OrderId,
                        ticket.KitchenTicketId
                    }
                join round in db.KitchenRounds.AsNoTracking()
                    on new
                    {
                        ticket.OrganizationId,
                        ticket.RestaurantId,
                        ticket.BranchId,
                        ticket.OrderId,
                        ticket.KitchenRoundId
                    }
                    equals new
                    {
                        round.OrganizationId,
                        round.RestaurantId,
                        round.BranchId,
                        round.OrderId,
                        round.KitchenRoundId
                    }
                where ticketLine.OrganizationId == organizationId
                    && ticketLine.RestaurantId == restaurantId
                    && ticketLine.BranchId == branchId
                    && ticketLine.OrderId == orderId
                    && ticketLine.KitchenTicketId == ticketId
                    && ticketLine.OrderLineId == orderLineId
                select ticketLine.OrderLineId).AnyAsync(_ct);
            if (!belongsToTicket) return Results.NotFound();

            if (line.Status != fromStatus)
                return Results.Conflict(new { error = $"La línea debe estar en estado {fromStatus} para avanzar." });

            var now = UtcNow();
            var actorId = tenant.UserId!.Value;
            var consumedMovementIds = new List<Guid>();
            if (toStatus == OrderLineStatus.Delivered)
            {
                var consumeError = await ConsumeReservationsAsync(
                    organizationId, branchId, orderId, line, now, actorId, consumedMovementIds);
                if (consumeError is not null)
                    return Results.Conflict(new { error = consumeError });
            }

            line.Status = toStatus;
            db.OrderLineStatusHistory.Add(new OrderLineStatusHistory
            {
                OrderLineStatusHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                OrderId = orderId,
                OrderLineId = orderLineId,
                FromStatus = fromStatus,
                ToStatus = toStatus,
                ChangedByUserId = actorId,
                ChangedAtUtc = now
            });
            OrganizationManagementEndpoints.Audit(
                db, tenant, $"kitchen.line.{toStatus.ToString().ToLowerInvariant()}",
                nameof(OrderLine), orderLineId,
                new { restaurantId, branchId, orderId, ticketId, fromStatus, toStatus, consumedMovementIds });

            if (toStatus == OrderLineStatus.Delivered)
            {
                var remainingActiveLines = await db.OrderLines.AsNoTracking().AnyAsync(candidate =>
                    candidate.OrganizationId == organizationId
                    && candidate.RestaurantId == restaurantId
                    && candidate.OrderId == orderId
                    && candidate.OrderLineId != orderLineId
                    && candidate.Status != OrderLineStatus.Delivered
                    && candidate.Status != OrderLineStatus.Cancelled, _ct);
                if (!remainingActiveLines)
                {
                    order.Status = OrderStatus.Fulfilled;
                    order.UpdatedAtUtc = now;
                    db.OrderStatusHistory.Add(new OrderStatusHistory
                    {
                        OrderStatusHistoryId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        OrderId = orderId,
                        FromStatus = OrderStatus.Submitted,
                        ToStatus = OrderStatus.Fulfilled,
                        ChangedByUserId = actorId,
                        ChangedAtUtc = now
                    });
                    OrganizationManagementEndpoints.Audit(
                        db, tenant, "orders.fulfilled", nameof(Order), orderId,
                        new { restaurantId, branchId });
                }
            }

            await db.SaveChangesAsync(_ct);
            await transaction.CommitAsync(_ct);
            return Results.Ok(new
            {
                orderId,
                ticketId,
                orderLineId,
                lineStatus = line.Status.ToString(),
                orderStatus = order.Status.ToString(),
                consumedMovementIds
            });
        }
        catch (Exception exception) when (IsTransitionRace(exception))
        {
            return Results.Conflict(new { error = "La línea o el inventario cambió durante la operación. Actualiza y reintenta." });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "El pedido o el inventario cambió durante la operación. Actualiza y reintenta." });
        }
    }

    private async Task<string?> ConsumeReservationsAsync(
        Guid organizationId,
        Guid branchId,
        Guid orderId,
        OrderLine line,
        DateTime now,
        Guid actorId,
        List<Guid> movementIds)
    {
        var reservations = await db.OrderLineInventoryReservations.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.OrderLineInventoryReservation WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND OrderId = {orderId}
                    AND OrderLineId = {line.OrderLineId}
                ORDER BY InventoryItemId, OrderLineInventoryReservationId
                """)
            .ToListAsync(_ct);
        if (reservations.Any(reservation =>
            reservation.Status != OrderLineInventoryReservationStatus.Reserved
            || reservation.ResolvedAtUtc is not null
            || reservation.BaseQuantity <= 0))
        {
            return "La línea contiene una reserva que no está pendiente de consumo.";
        }

        if (reservations.Count == 0) return null;

        var itemIds = reservations.Select(reservation => reservation.InventoryItemId).Distinct().ToArray();
        var items = await db.InventoryItems.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && itemIds.Contains(item.InventoryItemId))
            .ToDictionaryAsync(item => item.InventoryItemId, _ct);
        if (items.Count != itemIds.Length)
            return "No se encontró un artículo de inventario requerido por la reserva.";

        foreach (var reservation in reservations)
        {
            var existing = await db.InventoryMovements.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.InventoryMovement WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND IdempotencyKey = {reservation.OrderLineInventoryReservationId}
                    """)
                .AsNoTracking()
                .SingleOrDefaultAsync(_ct);
            if (existing is null) continue;

            var item = items[reservation.InventoryItemId];
            var matches = existing.BranchId == branchId
                && existing.InventoryItemId == reservation.InventoryItemId
                && existing.MovementType == InventoryMovementType.SaleConsumption
                && existing.Direction == InventoryDirection.Outbound
                && existing.EnteredQuantity == reservation.BaseQuantity
                && existing.EnteredUnitOfMeasureId == item.BaseUnitOfMeasureId
                && existing.BaseQuantity == reservation.BaseQuantity
                && existing.ReasonCode == "SALE_CONSUMPTION"
                && existing.InventoryTransferLineId is null;
            return matches
                ? "Ya existe un movimiento de consumo para una reserva aún pendiente; no se repetirá el descuento."
                : "La clave de idempotencia de la reserva ya se utilizó para otro movimiento.";
        }

        var demandByItem = reservations
            .GroupBy(reservation => reservation.InventoryItemId)
            .ToDictionary(group => group.Key, group => group.Sum(reservation => reservation.BaseQuantity));
        var lockedBalances = new Dictionary<Guid, InventoryBalance>();
        foreach (var demand in demandByItem.OrderBy(pair => pair.Key))
        {
            var balance = await db.InventoryBalances.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.InventoryBalance WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND BranchId = {branchId}
                        AND InventoryItemId = {demand.Key}
                    """)
                .SingleOrDefaultAsync(_ct);
            if (balance is null
                || balance.OnHandBaseQuantity < demand.Value
                || balance.ReservedBaseQuantity < demand.Value)
            {
                return "El saldo disponible no cubre todas las reservas de la línea.";
            }
            lockedBalances.Add(demand.Key, balance);
        }

        foreach (var demand in demandByItem)
        {
            var balance = lockedBalances[demand.Key];
            balance.OnHandBaseQuantity -= demand.Value;
            balance.ReservedBaseQuantity -= demand.Value;
            balance.UpdatedAtUtc = now;
        }

        foreach (var reservation in reservations)
        {
            var item = items[reservation.InventoryItemId];
            var balance = lockedBalances[reservation.InventoryItemId];
            var movement = new InventoryMovement
            {
                OrganizationId = organizationId,
                InventoryMovementId = Guid.NewGuid(),
                BranchId = branchId,
                InventoryItemId = reservation.InventoryItemId,
                MovementType = InventoryMovementType.SaleConsumption,
                EnteredQuantity = reservation.BaseQuantity,
                EnteredUnitOfMeasureId = item.BaseUnitOfMeasureId,
                BaseQuantity = reservation.BaseQuantity,
                Direction = InventoryDirection.Outbound,
                ReasonCode = "SALE_CONSUMPTION",
                OccurredAtUtc = now,
                ActorUserId = actorId,
                IdempotencyKey = reservation.OrderLineInventoryReservationId
            };
            db.InventoryMovements.Add(movement);
            movementIds.Add(movement.InventoryMovementId);
            OrganizationManagementEndpoints.Audit(
                db, tenant, "inventory.movement.recorded", nameof(InventoryMovement),
                movement.InventoryMovementId,
                new
                {
                    restaurantId = line.RestaurantId,
                    branchId,
                    orderId,
                    orderLineId = line.OrderLineId,
                    reservationId = reservation.OrderLineInventoryReservationId,
                    reservation.InventoryItemId,
                    reservation.BaseQuantity,
                    balance.OnHandBaseQuantity,
                    balance.ReservedBaseQuantity
                });

            reservation.Status = OrderLineInventoryReservationStatus.Consumed;
            reservation.ResolvedAtUtc = now;
            db.OrderLineInventoryReservationHistory.Add(new OrderLineInventoryReservationHistory
            {
                OrderLineInventoryReservationHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                OrderLineInventoryReservationId = reservation.OrderLineInventoryReservationId,
                FromStatus = OrderLineInventoryReservationStatus.Reserved,
                ToStatus = OrderLineInventoryReservationStatus.Consumed,
                ChangedAtUtc = now,
                ChangedByUserId = actorId,
                ReasonCode = "SALE_CONSUMPTION"
            });
            OrganizationManagementEndpoints.Audit(
                db, tenant, "inventory.reservation.consumed", nameof(OrderLineInventoryReservation),
                reservation.OrderLineInventoryReservationId,
                new { orderId, orderLineId = line.OrderLineId, reservation.InventoryItemId, reservation.BaseQuantity });
        }

        return null;
    }

    private async Task<IResult?> AuthorizeBranchAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        string permission,
        HttpContext http)
    {
        _ct = http.RequestAborted;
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
            .SingleOrDefaultAsync(_ct);
        if (scope is null) return Results.NotFound();

        if (!await resolver.HasOrganizationPermissionAsync(
            http.User,
            permission,
            new(organizationId, new BranchAuthorizationResource(branchId)),
            _ct))
        {
            return Results.Forbid();
        }
        if (scope.BranchStatus != BranchStatus.Active
            || scope.RestaurantStatus != RestaurantStatus.Active)
        {
            return Results.Conflict(new { error = "La sucursal y su restaurante deben estar activos." });
        }

        return null;
    }

    private static string AggregateTicketStatus(IEnumerable<OrderLineStatus> statuses)
    {
        var nonCancelled = statuses.Where(status => status != OrderLineStatus.Cancelled).ToArray();
        if (nonCancelled.All(status => status == OrderLineStatus.Delivered))
            return "Delivered";
        if (nonCancelled.Any(status => status == OrderLineStatus.Delivered))
            return "PartiallyDelivered";
        if (nonCancelled.All(status => status == OrderLineStatus.Ready))
            return "Ready";
        if (nonCancelled.Any(status => status == OrderLineStatus.Ready))
            return "PartiallyReady";
        if (nonCancelled.Any(status => status == OrderLineStatus.Preparing))
            return "Preparing";
        return "Queued";
    }

    private static bool IsTransitionRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 };

    private static DateTime UtcNow()
    {
        var now = DateTime.UtcNow;
        return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    private sealed record KitchenTicketRow(
        Guid KitchenTicketId,
        Guid KitchenRoundId,
        int RoundNumber,
        Guid OrderId,
        long OrderNumber,
        Guid KitchenStationId,
        string StationCode,
        string StationName,
        int StationDisplayOrder,
        Guid OrderLineId,
        string ProductName,
        string? VariantName,
        int Quantity,
        OrderLineStatus Status);

    private sealed record KitchenTicketView(
        Guid KitchenTicketId,
        Guid KitchenRoundId,
        int RoundNumber,
        Guid OrderId,
        long OrderNumber,
        Guid KitchenStationId,
        string StationCode,
        string StationName,
        int StationDisplayOrder,
        string Status,
        IReadOnlyList<KitchenTicketLineView> Lines);

    private sealed record KitchenTicketLineView(
        Guid OrderLineId,
        string ProductName,
        string? VariantName,
        int Quantity,
        string Status);
}
