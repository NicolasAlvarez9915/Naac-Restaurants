using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    internal async Task<IResult> SubmitAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId,
        SubmitOrderRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "orders.submit", http);
        if (denial is not null) return denial;
        if (request.IdempotencyKey == Guid.Empty)
            return Results.BadRequest(new { error = "Indica una clave de idempotencia no vacía." });

        byte[]? requestHash = null;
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

            var previousRound = await db.KitchenRounds.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.KitchenRound WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND OrderId = {orderId}
                        AND IdempotencyKey = {request.IdempotencyKey}
                    """)
                .SingleOrDefaultAsync(Ct);
            if (previousRound is not null)
            {
                var openLineIds = await db.OrderLines.AsNoTracking()
                    .Where(line => line.OrganizationId == organizationId
                        && line.RestaurantId == restaurantId
                        && line.OrderId == orderId
                        && line.Status == OrderLineStatus.Open)
                    .Select(line => line.OrderLineId)
                    .OrderBy(id => id)
                    .ToArrayAsync(Ct);
                if (openLineIds.Length == 0
                    || CryptographicOperations.FixedTimeEquals(previousRound.RequestHash, HashLineSet(openLineIds)))
                {
                    var replay = await RoundResponseAsync(previousRound);
                    await transaction.CommitAsync(Ct);
                    return Results.Ok(replay);
                }

                return IdempotencyConflict();
            }

            if (order.Status is not (OrderStatus.Open or OrderStatus.Submitted))
                return Results.Conflict(new { error = "Solo se pueden enviar pedidos abiertos o con nuevas líneas abiertas." });

            var lines = await db.OrderLines
                .Where(line => line.OrganizationId == organizationId
                    && line.RestaurantId == restaurantId
                    && line.OrderId == orderId
                    && line.Status == OrderLineStatus.Open)
                .OrderBy(line => line.OrderLineId)
                .ToListAsync(Ct);
            if (lines.Count == 0)
                return Results.Conflict(new { error = "El pedido no tiene líneas abiertas para enviar." });

            requestHash = HashLineSet(lines.Select(line => line.OrderLineId).ToArray());
            var routeResult = await ResolveStationsAsync(
                organizationId, restaurantId, branchId, lines);
            if (routeResult.Error is not null)
                return Results.Conflict(new { error = routeResult.Error });

            var inventoryResult = await PrepareReservationsAsync(
                organizationId, restaurantId, lines);
            if (inventoryResult.Error is not null)
                return Results.Conflict(new { error = inventoryResult.Error });

            var demandByItem = inventoryResult.Demands
                .GroupBy(demand => demand.InventoryItemId)
                .ToDictionary(group => group.Key, group => group.Sum(demand => demand.BaseQuantity));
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
                    .SingleOrDefaultAsync(Ct);
                if (balance is null)
                    return Results.Conflict(new { error = "No existe saldo de inventario para un artículo requerido." });
                if (balance.OnHandBaseQuantity - balance.ReservedBaseQuantity < demand.Value)
                    return Results.Conflict(new { error = "Existencia disponible insuficiente para reservar el pedido." });
                lockedBalances.Add(demand.Key, balance);
            }

            var sentAtUtc = UtcNow();
            var actorId = tenant.UserId!.Value;
            var lastRoundNumber = await db.KitchenRounds
                .Where(round => round.OrganizationId == organizationId && round.OrderId == orderId)
                .Select(round => (int?)round.RoundNumber)
                .MaxAsync(Ct) ?? 0;
            if (lastRoundNumber == int.MaxValue)
                return Results.Conflict(new { error = "El pedido alcanzó el máximo de rondas de cocina." });
            var nextRoundNumber = lastRoundNumber + 1;
            var round = new KitchenRound
            {
                KitchenRoundId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                OrderId = orderId,
                RoundNumber = nextRoundNumber,
                IdempotencyKey = request.IdempotencyKey,
                RequestHash = requestHash,
                SentAtUtc = sentAtUtc,
                SentByUserId = actorId
            };
            db.KitchenRounds.Add(round);

            foreach (var stationGroup in routeResult.StationByLine
                .GroupBy(pair => pair.Value)
                .OrderBy(group => group.Key))
            {
                var ticket = new KitchenTicket
                {
                    KitchenTicketId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    OrderId = orderId,
                    KitchenRoundId = round.KitchenRoundId,
                    KitchenStationId = stationGroup.Key,
                    CreatedAtUtc = sentAtUtc,
                    CreatedByUserId = actorId
                };
                db.KitchenTickets.Add(ticket);
                foreach (var lineId in stationGroup.Select(pair => pair.Key).OrderBy(id => id))
                {
                    db.KitchenTicketLines.Add(new KitchenTicketLine
                    {
                        KitchenTicketLineId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        RestaurantId = restaurantId,
                        BranchId = branchId,
                        KitchenTicketId = ticket.KitchenTicketId,
                        OrderId = orderId,
                        OrderLineId = lineId
                    });
                }
            }

            foreach (var demand in inventoryResult.Demands)
            {
                var reservation = new OrderLineInventoryReservation
                {
                    OrderLineInventoryReservationId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    OrderId = orderId,
                    OrderLineId = demand.OrderLineId,
                    InventoryItemId = demand.InventoryItemId,
                    BaseQuantity = demand.BaseQuantity,
                    InventoryRecipeId = demand.InventoryRecipeId,
                    RecipeVersionNumber = demand.RecipeVersionNumber,
                    Status = OrderLineInventoryReservationStatus.Reserved,
                    CreatedAtUtc = sentAtUtc,
                    CreatedByUserId = actorId
                };
                db.OrderLineInventoryReservations.Add(reservation);
                db.OrderLineInventoryReservationHistory.Add(new OrderLineInventoryReservationHistory
                {
                    OrderLineInventoryReservationHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    OrderLineInventoryReservationId = reservation.OrderLineInventoryReservationId,
                    FromStatus = null,
                    ToStatus = OrderLineInventoryReservationStatus.Reserved,
                    ChangedAtUtc = sentAtUtc,
                    ChangedByUserId = actorId,
                    ReasonCode = "KITCHEN_SUBMISSION"
                });
            }

            foreach (var demand in demandByItem)
            {
                var balance = lockedBalances[demand.Key];
                balance.ReservedBaseQuantity += demand.Value;
                balance.UpdatedAtUtc = sentAtUtc;
            }

            foreach (var line in lines)
            {
                line.Status = OrderLineStatus.Queued;
                db.OrderLineStatusHistory.Add(new OrderLineStatusHistory
                {
                    OrderLineStatusHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    OrderId = orderId,
                    OrderLineId = line.OrderLineId,
                    FromStatus = OrderLineStatus.Open,
                    ToStatus = OrderLineStatus.Queued,
                    ChangedByUserId = actorId,
                    ChangedAtUtc = sentAtUtc
                });
            }

            if (order.Status == OrderStatus.Open)
            {
                order.Status = OrderStatus.Submitted;
                db.OrderStatusHistory.Add(new OrderStatusHistory
                {
                    OrderStatusHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    OrderId = orderId,
                    FromStatus = OrderStatus.Open,
                    ToStatus = OrderStatus.Submitted,
                    ChangedByUserId = actorId,
                    ChangedAtUtc = sentAtUtc
                });
            }
            order.UpdatedAtUtc = sentAtUtc;

            await db.SaveChangesAsync(Ct);
            var response = await RoundResponseAsync(round);
            await transaction.CommitAsync(Ct);
            return Results.Ok(response);
        }
        catch (Exception exception) when (IsSubmissionRace(exception))
        {
            if (requestHash is null)
                return Results.Conflict(new { error = "El envío coincidió con otra escritura. Reintenta la solicitud." });
            return await ResolveSubmissionRaceAsync(
                organizationId, orderId, request.IdempotencyKey, requestHash);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "El pedido o el inventario cambió durante el envío. Reintenta la solicitud." });
        }
    }

    private async Task<(Dictionary<Guid, Guid> StationByLine, string? Error)> ResolveStationsAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        IReadOnlyList<OrderLine> lines)
    {
        var productIds = lines.Select(line => line.ProductId).Distinct().ToArray();
        var products = await db.Products.AsNoTracking()
            .Where(product => product.OrganizationId == organizationId
                && product.RestaurantId == restaurantId
                && productIds.Contains(product.ProductId))
            .Select(product => new { product.ProductId, product.CategoryId })
            .ToDictionaryAsync(product => product.ProductId, Ct);
        if (products.Count != productIds.Length)
            return ([], "No se pudo resolver el producto o su categoría para una línea abierta.");

        var routes = await db.KitchenRoutes.AsNoTracking()
            .Where(route => route.OrganizationId == organizationId
                && route.RestaurantId == restaurantId
                && route.BranchId == branchId)
            .ToListAsync(Ct);
        var stations = await db.KitchenStations.AsNoTracking()
            .Where(station => station.OrganizationId == organizationId
                && station.RestaurantId == restaurantId
                && station.BranchId == branchId)
            .ToListAsync(Ct);
        var activeStations = stations.Where(station => station.IsActive)
            .ToDictionary(station => station.KitchenStationId);
        var defaults = stations.Where(station => station.IsActive && station.IsDefault).ToArray();
        if (defaults.Length > 1)
            return ([], "La sucursal tiene más de una estación predeterminada activa.");

        var stationByLine = new Dictionary<Guid, Guid>(lines.Count);
        foreach (var line in lines)
        {
            var product = products[line.ProductId];
            var route = routes.SingleOrDefault(candidate => candidate.ProductId == line.ProductId)
                ?? routes.SingleOrDefault(candidate => candidate.CategoryId == product.CategoryId);
            var stationId = route?.KitchenStationId
                ?? (defaults.Length == 1 ? defaults[0].KitchenStationId : Guid.Empty);
            if (stationId == Guid.Empty || !activeStations.ContainsKey(stationId))
                return ([], "Una línea no tiene ruta a una estación activa de esta sucursal.");
            stationByLine.Add(line.OrderLineId, stationId);
        }

        return (stationByLine, null);
    }

    private async Task<(List<ReservationDemand> Demands, string? Error)> PrepareReservationsAsync(
        Guid organizationId,
        Guid restaurantId,
        IReadOnlyList<OrderLine> lines)
    {
        var productIds = lines.Select(line => line.ProductId).Distinct().ToArray();
        var trackingRows = await db.ProductInventoryTrackings.AsNoTracking()
            .Where(tracking => tracking.OrganizationId == organizationId
                && tracking.RestaurantId == restaurantId
                && productIds.Contains(tracking.ProductId))
            .ToDictionaryAsync(tracking => tracking.ProductId, Ct);
        var demands = new List<ReservationDemand>();

        foreach (var line in lines)
        {
            if (!trackingRows.TryGetValue(line.ProductId, out var tracking)
                || tracking.TrackingMode == InventoryTrackingMode.NotTracked)
                continue;

            if (tracking.TrackingMode == InventoryTrackingMode.DirectStock)
            {
                if (!tracking.DirectInventoryItemId.HasValue)
                    return ([], "El seguimiento directo no tiene un artículo de inventario configurado.");
                var item = await (
                    from inventoryItem in db.InventoryItems.AsNoTracking()
                    join unit in db.UnitsOfMeasure.AsNoTracking()
                        on inventoryItem.BaseUnitOfMeasureId equals unit.UnitOfMeasureId
                    where inventoryItem.OrganizationId == organizationId
                        && inventoryItem.InventoryItemId == tracking.DirectInventoryItemId.Value
                    select new
                    {
                        inventoryItem.Status,
                        inventoryItem.ItemKind,
                        unit.Dimension,
                        UnitStatus = unit.Status
                    }).SingleOrDefaultAsync(Ct);
                if (item is null || item.Status != InventoryStatus.Active
                    || item.ItemKind != InventoryItemKind.FinishedGood
                    || item.Dimension != UnitDimension.Count
                    || item.UnitStatus != InventoryStatus.Active)
                    return ([], "El artículo de seguimiento directo o su unidad base no están activos y configurados para conteo.");

                demands.Add(new ReservationDemand(
                    line.OrderLineId, tracking.DirectInventoryItemId.Value, line.Quantity, null, null));
                continue;
            }

            if (tracking.TrackingMode != InventoryTrackingMode.RecipeTracked)
                return ([], "El modo de seguimiento de inventario del producto no es válido.");

            var recipes = await db.InventoryRecipes.AsNoTracking()
                .Where(recipe => recipe.OrganizationId == organizationId
                    && recipe.RestaurantId == restaurantId
                    && recipe.ProductId == line.ProductId
                    && recipe.Status == InventoryRecipeStatus.Active)
                .ToListAsync(Ct);
            if (recipes.Count != 1 || recipes[0].VersionNumber <= 0)
                return ([], "El producto no tiene exactamente una receta activa válida.");
            var recipe = recipes[0];
            var recipeLines = await db.InventoryRecipeLines.AsNoTracking()
                .Where(recipeLine => recipeLine.OrganizationId == organizationId
                    && recipeLine.InventoryRecipeId == recipe.InventoryRecipeId)
                .ToListAsync(Ct);
            if (recipeLines.Count == 0)
                return ([], "La receta activa no contiene líneas.");

            foreach (var recipeLine in recipeLines)
            {
                var item = await db.InventoryItems.AsNoTracking()
                    .SingleOrDefaultAsync(inventoryItem => inventoryItem.OrganizationId == organizationId
                        && inventoryItem.InventoryItemId == recipeLine.InventoryItemId, Ct);
                if (item is null || item.Status != InventoryStatus.Active || recipeLine.Quantity <= 0)
                    return ([], "La receta referencia un artículo inactivo o una cantidad inválida.");

                var basis = await db.UnitsOfMeasure.AsNoTracking()
                    .SingleOrDefaultAsync(unit => unit.UnitOfMeasureId == item.BaseUnitOfMeasureId, Ct);
                var recipeUnit = await db.UnitsOfMeasure.AsNoTracking()
                    .SingleOrDefaultAsync(unit => unit.UnitOfMeasureId == recipeLine.UnitOfMeasureId, Ct);
                if (basis is null || recipeUnit is null || basis.Status != InventoryStatus.Active
                    || recipeUnit.Status != InventoryStatus.Active || basis.Dimension != recipeUnit.Dimension)
                    return ([], "La receta referencia una unidad inactiva o incompatible con la unidad base.");

                var factor = 1m;
                if (recipeUnit.UnitOfMeasureId != basis.UnitOfMeasureId)
                {
                    var conversion = await db.InventoryItemUnits.AsNoTracking()
                        .SingleOrDefaultAsync(unit => unit.OrganizationId == organizationId
                            && unit.InventoryItemId == item.InventoryItemId
                            && unit.UnitOfMeasureId == recipeUnit.UnitOfMeasureId
                            && unit.IsActive, Ct);
                    if (conversion is null || conversion.BaseQuantityPerUnit <= 0)
                        return ([], "La receta no tiene una conversión activa válida a la unidad base.");
                    factor = conversion.BaseQuantityPerUnit;
                }

                decimal baseQuantity;
                try
                {
                    baseQuantity = decimal.Round(
                        checked(recipeLine.Quantity * line.Quantity * factor),
                        6,
                        MidpointRounding.AwayFromZero);
                }
                catch (OverflowException)
                {
                    return ([], "La cantidad convertida de receta excede el límite de almacenamiento.");
                }
                if (baseQuantity <= 0 || baseQuantity >= 10000000000000m)
                    return ([], "La cantidad convertida de receta excede el límite de almacenamiento.");

                demands.Add(new ReservationDemand(
                    line.OrderLineId,
                    recipeLine.InventoryItemId,
                    baseQuantity,
                    recipe.InventoryRecipeId,
                    recipe.VersionNumber));
            }
        }

        var aggregatedDemands = new List<ReservationDemand>();
        foreach (var group in demands.GroupBy(demand => (
            demand.OrderLineId, demand.InventoryItemId, demand.InventoryRecipeId, demand.RecipeVersionNumber)))
        {
            decimal quantity;
            try
            {
                quantity = decimal.Round(group.Sum(demand => demand.BaseQuantity), 6, MidpointRounding.AwayFromZero);
            }
            catch (OverflowException)
            {
                return ([], "La demanda agregada excede el límite de almacenamiento.");
            }
            if (quantity <= 0 || quantity >= 10000000000000m)
                return ([], "La demanda agregada excede el límite de almacenamiento.");
            aggregatedDemands.Add(new ReservationDemand(
                group.Key.OrderLineId,
                group.Key.InventoryItemId,
                quantity,
                group.Key.InventoryRecipeId,
                group.Key.RecipeVersionNumber));
        }

        return (aggregatedDemands, null);
    }

    private async Task<object> RoundResponseAsync(KitchenRound round)
    {
        var tickets = await db.KitchenTickets.AsNoTracking()
            .Where(ticket => ticket.OrganizationId == round.OrganizationId
                && ticket.OrderId == round.OrderId
                && ticket.KitchenRoundId == round.KitchenRoundId)
            .OrderBy(ticket => ticket.KitchenStationId)
            .ToListAsync(Ct);
        var ticketIds = tickets.Select(ticket => ticket.KitchenTicketId).ToArray();
        var ticketLines = await db.KitchenTicketLines.AsNoTracking()
            .Where(line => line.OrganizationId == round.OrganizationId
                && line.OrderId == round.OrderId
                && ticketIds.Contains(line.KitchenTicketId))
            .OrderBy(line => line.OrderLineId)
            .ToListAsync(Ct);
        var orderLineIds = ticketLines.Select(line => line.OrderLineId).Distinct().ToArray();
        var orderLines = await db.OrderLines.AsNoTracking()
            .Where(line => line.OrganizationId == round.OrganizationId
                && line.RestaurantId == round.RestaurantId
                && line.OrderId == round.OrderId
                && orderLineIds.Contains(line.OrderLineId))
            .ToDictionaryAsync(line => line.OrderLineId, Ct);
        var stationIds = tickets.Select(ticket => ticket.KitchenStationId).Distinct().ToArray();
        var stations = await db.KitchenStations.AsNoTracking()
            .Where(station => station.OrganizationId == round.OrganizationId
                && station.RestaurantId == round.RestaurantId
                && station.BranchId == round.BranchId
                && stationIds.Contains(station.KitchenStationId))
            .ToDictionaryAsync(station => station.KitchenStationId, Ct);

        var ticketResponses = tickets.Select(ticket => new SubmittedKitchenTicketResponse(
            ticket.KitchenTicketId,
            ticket.KitchenStationId,
            stations[ticket.KitchenStationId].Code,
            stations[ticket.KitchenStationId].Name,
            ticketLines.Where(line => line.KitchenTicketId == ticket.KitchenTicketId)
                .Select(line =>
                {
                    var orderLine = orderLines[line.OrderLineId];
                    return new SubmittedKitchenTicketLineResponse(
                        line.OrderLineId,
                        orderLine.ProductNameSnapshot,
                        orderLine.VariantNameSnapshot,
                        orderLine.Quantity);
                })
                .ToArray()))
            .ToArray();

        return new SubmittedKitchenRoundResponse(
            round.KitchenRoundId,
            round.OrderId,
            round.RoundNumber,
            DateTime.SpecifyKind(round.SentAtUtc, DateTimeKind.Utc),
            ticketResponses);
    }

    private async Task<IResult> ResolveSubmissionRaceAsync(
        Guid organizationId,
        Guid orderId,
        Guid idempotencyKey,
        byte[] requestHash)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, Ct);
        var existing = await db.KitchenRounds.AsNoTracking().SingleOrDefaultAsync(round =>
            round.OrganizationId == organizationId
            && round.OrderId == orderId
            && round.IdempotencyKey == idempotencyKey, Ct);
        if (existing is null)
            return Results.Conflict(new { error = "El envío coincidió con otra escritura. Reintenta la solicitud." });
        if (!CryptographicOperations.FixedTimeEquals(existing.RequestHash, requestHash))
            return IdempotencyConflict();

        var response = await RoundResponseAsync(existing);
        await transaction.CommitAsync(Ct);
        return Results.Ok(response);
    }

    private static byte[] HashLineSet(IEnumerable<Guid> lineIds)
    {
        var normalized = lineIds.OrderBy(id => id).Select(id => id.ToString("N"));
        return SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized)));
    }

    private static bool IsSubmissionRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 };

    private sealed record ReservationDemand(
        Guid OrderLineId,
        Guid InventoryItemId,
        decimal BaseQuantity,
        Guid? InventoryRecipeId,
        int? RecipeVersionNumber);

    private sealed record SubmittedKitchenRoundResponse(
        Guid KitchenRoundId,
        Guid OrderId,
        int RoundNumber,
        DateTime SentAtUtc,
        IReadOnlyList<SubmittedKitchenTicketResponse> Tickets);

    private sealed record SubmittedKitchenTicketResponse(
        Guid KitchenTicketId,
        Guid KitchenStationId,
        string StationCode,
        string StationName,
        IReadOnlyList<SubmittedKitchenTicketLineResponse> Lines);

    private sealed record SubmittedKitchenTicketLineResponse(
        Guid OrderLineId,
        string ProductName,
        string? VariantName,
        int Quantity);
}
