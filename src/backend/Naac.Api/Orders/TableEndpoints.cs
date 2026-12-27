using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Api.Authorization;
using Naac.Api.Organizations;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal static class TableEndpoints
{
    internal static void MapTableEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/api/organizations/{organizationId:guid}")
            .RequireAuthorization()
            .MapGet("/tables/context", (
                OrderService service,
                Guid organizationId,
                HttpContext http) => service.OrganizationTablesContextAsync(organizationId, http));

        var branch = endpoints.MapGroup(
                "/api/organizations/{organizationId:guid}/restaurants/{restaurantId:guid}/branches/{branchId:guid}")
            .RequireAuthorization();

        branch.MapGet("/tables/sessions/{tableSessionId:guid}/bills/{tableBillId:guid}/payment-summary", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableSessionId,
            Guid tableBillId,
            HttpContext http) => service.TableBillPaymentSummaryAsync(
                organizationId, restaurantId, branchId, tableSessionId, tableBillId, http));
        branch.MapPost("/tables/sessions/{tableSessionId:guid}/bills/{tableBillId:guid}/payments", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableSessionId,
            Guid tableBillId,
            RecordPaymentRequest request,
            HttpContext http) => service.RecordTableBillPaymentAsync(
                organizationId, restaurantId, branchId, tableSessionId, tableBillId, request, http));
        branch.MapGet("/tables/context", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            HttpContext http) => service.TablesContextAsync(
                organizationId, restaurantId, branchId, http));
        branch.MapPost("/tables", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            CreateDiningTableRequest request,
            HttpContext http) => service.CreateTableAsync(
                organizationId, restaurantId, branchId, request, http));
        branch.MapPut("/tables/{tableId:guid}", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableId,
            UpdateDiningTableRequest request,
            HttpContext http) => service.UpdateTableAsync(
                organizationId, restaurantId, branchId, tableId, request, http));
        branch.MapPost("/tables/{tableId:guid}/out-of-service", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableId,
            TableVersionRequest request,
            HttpContext http) => service.ChangeTableAvailabilityAsync(
                organizationId, restaurantId, branchId, tableId, request, outOfService: true, http));
        branch.MapPost("/tables/{tableId:guid}/restore-service", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableId,
            TableVersionRequest request,
            HttpContext http) => service.ChangeTableAvailabilityAsync(
                organizationId, restaurantId, branchId, tableId, request, outOfService: false, http));
        branch.MapPost("/tables/{tableId:guid}/mark-clean", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableId,
            TableVersionRequest request,
            HttpContext http) => service.MarkTableCleanAsync(
                organizationId, restaurantId, branchId, tableId, request, http));
        branch.MapPost("/tables/{tableId:guid}/sessions", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableId,
            TableVersionRequest request,
            HttpContext http) => service.OpenTableSessionAsync(
                organizationId, restaurantId, branchId, tableId, request, http));
        branch.MapPost("/table-sessions/{tableSessionId:guid}/move", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableSessionId,
            MoveTableSessionRequest request,
            HttpContext http) => service.MoveTableSessionAsync(
                organizationId, restaurantId, branchId, tableSessionId, request, http));
        branch.MapPost("/table-sessions/{tableSessionId:guid}/request-bill", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableSessionId,
            TableSessionVersionRequest request,
            HttpContext http) => service.RequestTableBillAsync(
                organizationId, restaurantId, branchId, tableSessionId, request, http));
        branch.MapPost("/table-sessions/{tableSessionId:guid}/close", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableSessionId,
            TableSessionVersionRequest request,
            HttpContext http) => service.CloseTableSessionAsync(
                organizationId, restaurantId, branchId, tableSessionId, request, http));
        branch.MapPost("/table-sessions/{tableSessionId:guid}/bills/split", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableSessionId,
            SplitTableBillRequest request,
            HttpContext http) => service.SplitTableBillAsync(
                organizationId, restaurantId, branchId, tableSessionId, request, http));
        branch.MapPost("/table-sessions/{tableSessionId:guid}/bills/transfer", (
            OrderService service,
            Guid organizationId,
            Guid restaurantId,
            Guid branchId,
            Guid tableSessionId,
            TransferTableBillRequest request,
            HttpContext http) => service.TransferTableBillAsync(
                organizationId, restaurantId, branchId, tableSessionId, request, http));
    }
}

internal sealed partial class OrderService
{
    internal async Task<IResult> OrganizationTablesContextAsync(
        Guid organizationId,
        HttpContext http)
    {
        if (tenant.OrganizationId != organizationId || tenant.UserId is null)
            return Results.Forbid();

        var grants = await resolver.GetEffectivePermissionsAsync(
            http.User, organizationId, http.RequestAborted);
        if (grants is null)
            return Results.Forbid();

        var access = TableAccess.From(grants);
        if (!access.HasRead)
            return Results.Ok(Array.Empty<TableOrganizationBranchContext>());

        var branches = await (
            from branch in db.Branches.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on new { branch.OrganizationId, branch.RestaurantId }
                equals new { restaurant.OrganizationId, restaurant.RestaurantId }
            where branch.OrganizationId == organizationId
                && branch.Status == BranchStatus.Active
                && restaurant.Status == RestaurantStatus.Active
            orderby restaurant.Name, restaurant.RestaurantId, branch.Name, branch.BranchId
            select new
            {
                restaurant.RestaurantId,
                RestaurantName = restaurant.Name,
                branch.BranchId,
                BranchName = branch.Name
            }).ToListAsync(http.RequestAborted);

        var result = branches
            .Where(branch => access.CanRead(branch.RestaurantId, branch.BranchId))
            .Select(branch => new TableOrganizationBranchContext(
                branch.RestaurantId,
                branch.RestaurantName,
                branch.BranchId,
                branch.BranchName,
                true,
                access.CanManage(branch.RestaurantId, branch.BranchId),
                access.CanOpenSession(branch.RestaurantId, branch.BranchId),
                access.CanMoveSession(branch.RestaurantId, branch.BranchId),
                access.CanRequestBill(branch.RestaurantId, branch.BranchId),
                access.CanSplitBill(branch.RestaurantId, branch.BranchId),
                access.CanCloseSession(branch.RestaurantId, branch.BranchId),
                access.CanMarkClean(branch.RestaurantId, branch.BranchId)))
            .ToArray();

        return Results.Ok(result);
    }

    internal async Task<IResult> TablesContextAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.read", http);
        if (denial is not null) return denial;

        var tables = await db.DiningTables.AsNoTracking()
            .Where(table => table.OrganizationId == organizationId
                && table.RestaurantId == restaurantId
                && table.BranchId == branchId)
            .OrderBy(table => table.Code)
            .ThenBy(table => table.DiningTableId)
            .ToListAsync(Ct);
        var sessions = await db.TableSessions.AsNoTracking()
            .Where(session => session.OrganizationId == organizationId
                && session.RestaurantId == restaurantId
                && session.BranchId == branchId
                && session.Status != TableSessionStatus.Closed)
            .ToListAsync(Ct);
        var sessionIds = sessions.Select(session => session.TableSessionId).ToArray();
        var links = sessionIds.Length == 0
            ? []
            : await db.TableSessionOrders.AsNoTracking()
                .Where(link => link.OrganizationId == organizationId
                    && link.RestaurantId == restaurantId
                    && link.BranchId == branchId
                    && sessionIds.Contains(link.TableSessionId))
                .ToListAsync(Ct);
        var orderIds = links.Select(link => link.OrderId).Distinct().ToArray();
        var orders = orderIds.Length == 0
            ? []
            : await db.Orders.AsNoTracking()
                .Where(order => order.OrganizationId == organizationId
                    && order.RestaurantId == restaurantId
                    && order.BranchId == branchId
                    && orderIds.Contains(order.OrderId))
                .ToListAsync(Ct);
        var openBills = sessionIds.Length == 0
            ? []
            : await db.TableBills.AsNoTracking()
                .Where(bill => bill.OrganizationId == organizationId
                    && bill.RestaurantId == restaurantId
                    && bill.BranchId == branchId
                    && sessionIds.Contains(bill.TableSessionId)
                    && bill.Status == TableBillStatus.Open)
                .OrderBy(bill => bill.Number)
                .ToListAsync(Ct);
        var billIds = openBills.Select(bill => bill.TableBillId).ToArray();
        var billLines = billIds.Length == 0
            ? []
            : await db.TableBillLines.AsNoTracking()
                .Where(line => line.OrganizationId == organizationId
                    && line.RestaurantId == restaurantId
                    && line.BranchId == branchId
                    && billIds.Contains(line.TableBillId))
                .OrderBy(line => line.CreatedAtUtc)
                .ToListAsync(Ct);
        var orderLineIds = billLines.Select(line => line.OrderLineId).Distinct().ToArray();
        var orderLines = orderLineIds.Length == 0
            ? []
            : await db.OrderLines.AsNoTracking()
                .Where(line => line.OrganizationId == organizationId
                    && line.RestaurantId == restaurantId
                    && line.BranchId == branchId
                    && orderLineIds.Contains(line.OrderLineId))
                .ToDictionaryAsync(line => line.OrderLineId, Ct);

        var discountCalculations = await CalculateOrdersAsync(
            organizationId, restaurantId, branchId,
            orders.Select(order => order.OrderId).ToArray(),
            orderLines.Values.ToArray());
        var ordersById = orders.ToDictionary(order => order.OrderId);
        var linksBySession = links.ToLookup(link => link.TableSessionId);
        var billsBySession = openBills.ToLookup(bill => bill.TableSessionId);
        var billLinesByBill = billLines.ToLookup(line => line.TableBillId);
        var sessionsByTable = sessions.ToDictionary(session => session.DiningTableId);
        var orderContexts = sessions.ToDictionary(
            session => session.TableSessionId,
            session => (IReadOnlyList<TableOrderContext>)linksBySession[session.TableSessionId]
                .Where(link => ordersById.ContainsKey(link.OrderId))
                .Select(link => ordersById[link.OrderId])
                .OrderBy(order => order.OrderNumber)
                .ThenBy(order => order.OrderId)
                .Select(order => new TableOrderContext(
                    order.OrderId,
                    order.OrderNumber,
                    order.Channel.ToString(),
                    order.Status.ToString(),
                    order.PaymentStatus.ToString(),
                    order.SubtotalAmount,
                    order.DiscountAmount,
                    order.TotalAmount,
                    discountCalculations[order.OrderId].OrderDiscountPercentage,
                    DateTime.SpecifyKind(order.CreatedAtUtc, DateTimeKind.Utc)))
                .ToArray());

        var tableContexts = tables.Select(table =>
        {
            TableSessionContext? activeSession = null;
            if (sessionsByTable.TryGetValue(table.DiningTableId, out var session))
            {
                var bills = billsBySession[session.TableSessionId]
                    .Select(bill =>
                    {
                        var assignedLines = billLinesByBill[bill.TableBillId]
                            .Where(assignment => orderLines.ContainsKey(assignment.OrderLineId))
                            .Select(assignment =>
                            {
                                var line = orderLines[assignment.OrderLineId];
                                var amounts = discountCalculations[assignment.OrderId].Lines[line.OrderLineId];
                                var amount = checked(amounts.NetUnitAmount * assignment.Quantity);
                                var grossAmount = checked(amounts.GrossUnitAmount * assignment.Quantity);
                                return new TableBillLineContext(
                                    assignment.TableBillLineId,
                                    assignment.OrderId,
                                    assignment.OrderLineId,
                                    line.ProductNameSnapshot,
                                    line.Status.ToString(),
                                    assignment.Quantity,
                                    amounts.GrossUnitAmount,
                                    amount,
                                    grossAmount,
                                    checked(grossAmount - amount),
                                    amounts.NetUnitAmount,
                                    amounts.ProductDiscountPercentage,
                                    amounts.OrderDiscountPercentage,
                                    assignment.Version);
                            })
                            .ToArray();
                        return new TableBillContext(
                            bill.TableBillId,
                            bill.Number,
                            bill.Status.ToString(),
                            assignedLines.Sum(line => line.TotalAmount),
                            assignedLines);
                    })
                    .ToArray();
                activeSession = new TableSessionContext(
                    session.TableSessionId,
                    session.Status.ToString(),
                    session.Version,
                    DateTime.SpecifyKind(session.OpenedAtUtc, DateTimeKind.Utc),
                    orderContexts[session.TableSessionId],
                    bills);
            }

            return new DiningTableContext(
                table.DiningTableId,
                table.Code,
                table.Name,
                table.Capacity,
                table.Status.ToString(),
                table.Version,
                activeSession);
        }).ToArray();

        return Results.Ok(new TablesContextResponse(tableContexts));
    }

    internal async Task<IResult> CreateTableAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        CreateDiningTableRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.manage", http);
        if (denial is not null) return denial;

        var normalized = NormalizeTable(request.Code, request.Name, request.Capacity);
        if (normalized.Error is not null)
            return Results.BadRequest(new { error = normalized.Error });

        var now = UtcNow();
        var table = new DiningTable
        {
            DiningTableId = Guid.NewGuid(),
            OrganizationId = organizationId,
            RestaurantId = restaurantId,
            BranchId = branchId,
            Code = normalized.Code!,
            Name = normalized.Name!,
            Capacity = normalized.Capacity,
            Status = DiningTableStatus.Available,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.DiningTables.Add(table);
        try
        {
            await db.SaveChangesAsync(Ct);
            return Results.Created(
                $"/api/organizations/{organizationId}/restaurants/{restaurantId}/branches/{branchId}/tables/{table.DiningTableId}",
                DiningTableResponse.From(table));
        }
        catch (Exception exception) when (IsDuplicateTableCode(exception))
        {
            return Results.Conflict(new { error = "Ya existe una mesa con ese código en la sucursal." });
        }
    }

    internal async Task<IResult> UpdateTableAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableId,
        UpdateDiningTableRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.manage", http);
        if (denial is not null) return denial;

        var normalized = NormalizeTable(request.Code, request.Name, request.Capacity);
        if (normalized.Error is not null)
            return Results.BadRequest(new { error = normalized.Error });
        if (!HasValidVersion(request.ExpectedVersion))
            return Results.BadRequest(new { error = "expectedVersion debe contener 8 bytes de rowversion." });

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var table = await LockDiningTableAsync(organizationId, restaurantId, branchId, tableId);
            if (table is null) return Results.NotFound();
            if (!VersionsEqual(request.ExpectedVersion!, table.Version))
                return Results.Conflict(new { error = "La mesa cambió. Actualiza y vuelve a intentarlo." });

            table.Code = normalized.Code!;
            table.Name = normalized.Name!;
            table.Capacity = normalized.Capacity;
            table.UpdatedAtUtc = UtcNow();
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(DiningTableResponse.From(table));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "La mesa cambió. Actualiza y vuelve a intentarlo." });
        }
        catch (Exception exception) when (IsDuplicateTableCode(exception))
        {
            return Results.Conflict(new { error = "Ya existe una mesa con ese código en la sucursal." });
        }
        catch (Exception exception) when (IsTableDeadlock(exception))
        {
            return Results.Conflict(new { error = "La mesa cambió durante la operación. Actualiza y vuelve a intentarlo." });
        }
    }

    internal Task<IResult> ChangeTableAvailabilityAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableId,
        TableVersionRequest request,
        bool outOfService,
        HttpContext http) =>
        ChangeTableStatusAsync(
            organizationId,
            restaurantId,
            branchId,
            tableId,
            request.ExpectedVersion,
            "tables.manage",
            outOfService ? DiningTableStatus.Available : DiningTableStatus.OutOfService,
            outOfService ? DiningTableStatus.OutOfService : DiningTableStatus.Available,
            http,
            tableSessionId: null);

    internal async Task<IResult> MarkTableCleanAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableId,
        TableVersionRequest request,
        HttpContext http)
        => await ChangeTableStatusAsync(
            organizationId,
            restaurantId,
            branchId,
            tableId,
            request.ExpectedVersion,
            "tables.mark_clean",
            DiningTableStatus.Cleaning,
            DiningTableStatus.Available,
            http,
            tableSessionId: null);

    private async Task<IResult> ChangeTableStatusAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableId,
        byte[]? expectedVersion,
        string permission,
        DiningTableStatus expectedStatus,
        DiningTableStatus newStatus,
        HttpContext http,
        Guid? tableSessionId)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, permission, http);
        if (denial is not null) return denial;
        if (!HasValidVersion(expectedVersion))
            return Results.BadRequest(new { error = "expectedVersion debe contener 8 bytes de rowversion." });

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var table = await LockDiningTableAsync(organizationId, restaurantId, branchId, tableId);
            if (table is null) return Results.NotFound();
            if (!VersionsEqual(expectedVersion!, table.Version))
                return Results.Conflict(new { error = "La mesa cambió. Actualiza y vuelve a intentarlo." });
            if (table.Status != expectedStatus)
                return Results.Conflict(new { error = "La mesa no permite esa transición de estado." });

            var historySessionId = tableSessionId;
            if (permission == "tables.mark_clean")
            {
                historySessionId = await db.TableSessions.AsNoTracking()
                    .Where(session => session.OrganizationId == organizationId
                        && session.RestaurantId == restaurantId
                        && session.BranchId == branchId
                        && session.DiningTableId == tableId
                        && session.Status == TableSessionStatus.Closed)
                    .OrderByDescending(session => session.ClosedAtUtc)
                    .Select(session => (Guid?)session.TableSessionId)
                    .FirstOrDefaultAsync(Ct);
            }

            var previousStatus = table.Status;
            table.Status = newStatus;
            table.UpdatedAtUtc = UtcNow();
            db.DiningTableStatusHistory.Add(new DiningTableStatusHistory
            {
                DiningTableStatusHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                DiningTableId = tableId,
                PreviousStatus = previousStatus,
                NewStatus = newStatus,
                TableSessionId = historySessionId,
                OccurredAtUtc = table.UpdatedAtUtc,
                ActorUserId = tenant.UserId!.Value
            });
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(DiningTableResponse.From(table));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "La mesa cambió. Actualiza y vuelve a intentarlo." });
        }
    }

    internal async Task<IResult> OpenTableSessionAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableId,
        TableVersionRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.open_session", http);
        if (denial is not null) return denial;
        if (!HasValidVersion(request.ExpectedVersion))
            return Results.BadRequest(new { error = "expectedVersion debe contener 8 bytes de rowversion." });

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var table = await LockDiningTableAsync(organizationId, restaurantId, branchId, tableId);
            if (table is null) return Results.NotFound();
            if (!VersionsEqual(request.ExpectedVersion!, table.Version))
                return Results.Conflict(new { error = "La mesa cambió. Actualiza y vuelve a intentarlo." });
            if (table.Status != DiningTableStatus.Available)
                return Results.Conflict(new { error = "Solo se puede abrir sesión en una mesa disponible." });

            var now = UtcNow();
            var session = new TableSession
            {
                TableSessionId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                DiningTableId = tableId,
                Status = TableSessionStatus.Active,
                OpenedAtUtc = now,
                OpenedByUserId = tenant.UserId!.Value
            };
            var primaryBill = new TableBill
            {
                TableBillId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                TableSessionId = session.TableSessionId,
                Number = 1,
                Status = TableBillStatus.Open,
                CreatedAtUtc = now,
                CreatedByUserId = tenant.UserId.Value
            };
            table.Status = DiningTableStatus.Occupied;
            table.UpdatedAtUtc = now;
            db.TableSessions.Add(session);
            db.TableBills.Add(primaryBill);
            db.DiningTableStatusHistory.Add(new DiningTableStatusHistory
            {
                DiningTableStatusHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                DiningTableId = tableId,
                PreviousStatus = DiningTableStatus.Available,
                NewStatus = DiningTableStatus.Occupied,
                TableSessionId = session.TableSessionId,
                OccurredAtUtc = now,
                ActorUserId = tenant.UserId.Value
            });
            db.TableSessionHistory.Add(new TableSessionHistory
            {
                TableSessionHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                TableSessionId = session.TableSessionId,
                EventType = TableSessionHistoryEventType.Opened,
                ToDiningTableId = tableId,
                NewStatus = TableSessionStatus.Active,
                OccurredAtUtc = now,
                ActorUserId = tenant.UserId.Value
            });
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Created(
                $"/api/organizations/{organizationId}/restaurants/{restaurantId}/branches/{branchId}/table-sessions/{session.TableSessionId}",
                new OpenTableSessionResponse(
                    session.TableSessionId,
                    session.Status.ToString(),
                    session.Version,
                    table.DiningTableId,
                    table.Version,
                    primaryBill.TableBillId,
                    primaryBill.Number));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "La mesa cambió. Actualiza y vuelve a intentarlo." });
        }
        catch (Exception exception) when (IsTableWriteRace(exception))
        {
            return Results.Conflict(new { error = "La mesa ya tiene una sesión activa o cambió durante la apertura." });
        }
    }

    internal async Task<IResult> MoveTableSessionAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId,
        MoveTableSessionRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.move_session", http);
        if (denial is not null) return denial;
        if (request.DestinationDiningTableId == Guid.Empty
            || !HasValidVersion(request.ExpectedSessionVersion)
            || !HasValidVersion(request.ExpectedSourceTableVersion)
            || !HasValidVersion(request.ExpectedDestinationTableVersion))
        {
            return Results.BadRequest(new { error = "Los IDs y versiones esperadas deben ser válidos." });
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var session = await LockTableSessionAsync(
                organizationId, restaurantId, branchId, tableSessionId);
            if (session is null) return Results.NotFound();
            if (!VersionsEqual(request.ExpectedSessionVersion!, session.Version))
                return Results.Conflict(new { error = "La sesión cambió. Actualiza y vuelve a intentarlo." });
            if (session.Status == TableSessionStatus.Closed)
                return Results.Conflict(new { error = "No se puede trasladar una sesión cerrada." });
            if (session.DiningTableId == request.DestinationDiningTableId)
                return Results.BadRequest(new { error = "El destino debe ser una mesa diferente." });

            var sourceId = session.DiningTableId;
            var tables = new Dictionary<Guid, DiningTable>();
            foreach (var id in new[] { sourceId, request.DestinationDiningTableId }.Order())
            {
                var locked = await LockDiningTableAsync(organizationId, restaurantId, branchId, id);
                if (locked is null) return Results.NotFound();
                tables.Add(id, locked);
            }
            var source = tables[sourceId];
            var destination = tables[request.DestinationDiningTableId];
            if (!VersionsEqual(request.ExpectedSourceTableVersion!, source.Version)
                || !VersionsEqual(request.ExpectedDestinationTableVersion!, destination.Version))
            {
                return Results.Conflict(new { error = "Una de las mesas cambió. Actualiza y vuelve a intentarlo." });
            }
            if (source.Status != DiningTableStatus.Occupied
                || destination.Status != DiningTableStatus.Available)
            {
                return Results.Conflict(new { error = "El origen debe estar ocupado y el destino disponible." });
            }

            var now = UtcNow();
            var previousSessionStatus = session.Status;
            session.DiningTableId = destination.DiningTableId;
            source.Status = DiningTableStatus.Cleaning;
            source.UpdatedAtUtc = now;
            destination.Status = DiningTableStatus.Occupied;
            destination.UpdatedAtUtc = now;
            db.DiningTableStatusHistory.AddRange(
                new DiningTableStatusHistory
                {
                    DiningTableStatusHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    DiningTableId = source.DiningTableId,
                    PreviousStatus = DiningTableStatus.Occupied,
                    NewStatus = DiningTableStatus.Cleaning,
                    TableSessionId = tableSessionId,
                    OccurredAtUtc = now,
                    ActorUserId = tenant.UserId!.Value
                },
                new DiningTableStatusHistory
                {
                    DiningTableStatusHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    DiningTableId = destination.DiningTableId,
                    PreviousStatus = DiningTableStatus.Available,
                    NewStatus = DiningTableStatus.Occupied,
                    TableSessionId = tableSessionId,
                    OccurredAtUtc = now,
                    ActorUserId = tenant.UserId.Value
                });
            db.TableSessionHistory.Add(new TableSessionHistory
            {
                TableSessionHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                TableSessionId = tableSessionId,
                EventType = TableSessionHistoryEventType.Moved,
                FromDiningTableId = source.DiningTableId,
                ToDiningTableId = destination.DiningTableId,
                PreviousStatus = previousSessionStatus,
                NewStatus = session.Status,
                OccurredAtUtc = now,
                ActorUserId = tenant.UserId.Value
            });
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(new MoveTableSessionResponse(
                session.TableSessionId,
                session.Status.ToString(),
                session.Version,
                source.DiningTableId,
                source.Status.ToString(),
                source.Version,
                destination.DiningTableId,
                destination.Status.ToString(),
                destination.Version));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "La sesión o una mesa cambió. Actualiza y vuelve a intentarlo." });
        }
        catch (Exception exception) when (IsTableWriteRace(exception))
        {
            return Results.Conflict(new { error = "La sesión o las mesas cambiaron durante el traslado." });
        }
    }

    internal async Task<IResult> RequestTableBillAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId,
        TableSessionVersionRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.request_bill", http);
        if (denial is not null) return denial;
        if (!HasValidVersion(request.ExpectedSessionVersion))
            return Results.BadRequest(new { error = "expectedSessionVersion debe contener 8 bytes de rowversion." });

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, Ct);
        var session = await LockTableSessionAsync(organizationId, restaurantId, branchId, tableSessionId);
        if (session is null) return Results.NotFound();
        if (session.Status == TableSessionStatus.BillRequested)
        {
            await transaction.CommitAsync(Ct);
            return Results.Ok(TableSessionResponse.From(session));
        }
        if (session.Status == TableSessionStatus.Closed)
            return Results.Conflict(new { error = "No se puede solicitar cuenta para una sesión cerrada." });
        if (!VersionsEqual(request.ExpectedSessionVersion!, session.Version))
            return Results.Conflict(new { error = "La sesión cambió. Actualiza y vuelve a intentarlo." });

        var previousStatus = session.Status;
        session.Status = TableSessionStatus.BillRequested;
        db.TableSessionHistory.Add(new TableSessionHistory
        {
            TableSessionHistoryId = Guid.NewGuid(),
            OrganizationId = organizationId,
            RestaurantId = restaurantId,
            BranchId = branchId,
            TableSessionId = tableSessionId,
            EventType = TableSessionHistoryEventType.BillRequested,
            PreviousStatus = previousStatus,
            NewStatus = session.Status,
            OccurredAtUtc = UtcNow(),
            ActorUserId = tenant.UserId!.Value
        });
        try
        {
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(TableSessionResponse.From(session));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "La sesión cambió. Actualiza y vuelve a intentarlo." });
        }
    }

    internal async Task<IResult> CloseTableSessionAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId,
        TableSessionVersionRequest request,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.close_session", http);
        if (denial is not null) return denial;
        if (!HasValidVersion(request.ExpectedSessionVersion))
            return Results.BadRequest(new { error = "expectedSessionVersion debe contener 8 bytes de rowversion." });

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, Ct);
            var session = await LockTableSessionAsync(organizationId, restaurantId, branchId, tableSessionId);
            if (session is null) return Results.NotFound();
            if (!VersionsEqual(request.ExpectedSessionVersion!, session.Version))
                return Results.Conflict(new { error = "La sesión cambió. Actualiza y vuelve a intentarlo." });
            if (session.Status == TableSessionStatus.Closed)
                return Results.Conflict(new { error = "La sesión ya está cerrada." });

            var links = await db.TableSessionOrders.AsNoTracking()
                .Where(link => link.OrganizationId == organizationId
                    && link.RestaurantId == restaurantId
                    && link.BranchId == branchId
                    && link.TableSessionId == tableSessionId)
                .OrderBy(link => link.OrderId)
                .ToListAsync(Ct);
            var orders = new List<Order>(links.Count);
            var lines = new List<OrderLine>();
            foreach (var orderId in links.Select(link => link.OrderId).Order())
            {
                var order = await LockOrderAsync(organizationId, restaurantId, branchId, orderId);
                if (order is null)
                    return Results.Conflict(new { error = "La sesión contiene un pedido que ya no está disponible." });
                orders.Add(order);
                var orderLines = await LockOrderLinesAsync(
                    organizationId, restaurantId, branchId, orderId);
                lines.AddRange(orderLines);
            }
            if (lines.Any(line => line.Status is not (OrderLineStatus.Delivered or OrderLineStatus.Cancelled)))
                return Results.Conflict(new { error = "Todas las líneas activas deben estar entregadas o canceladas." });
            if (orders.Any(order => order.TotalAmount > 0m && order.PaymentStatus != OrderPaymentStatus.Paid))
                return Results.Conflict(new { error = "Todos los pedidos con importe exigible deben estar pagados." });

            var bills = await db.TableBills.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.TableBill WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                        AND TableSessionId = {tableSessionId}
                    ORDER BY Number, TableBillId
                    """)
                .ToListAsync(Ct);
            var openBills = bills.Where(bill => bill.Status == TableBillStatus.Open).ToArray();
            if (bills.Count == 0 || openBills.Length == 0)
                return Results.Conflict(new { error = "La sesión no tiene cuentas abiertas para cerrar." });

            var table = await LockDiningTableAsync(
                organizationId, restaurantId, branchId, session.DiningTableId);
            if (table is null) return Results.Conflict(new { error = "No se encontró la mesa actual de la sesión." });
            if (table.Status != DiningTableStatus.Occupied)
                return Results.Conflict(new { error = "La mesa no está ocupada por esta sesión." });

            var now = UtcNow();
            var previousStatus = session.Status;
            session.Status = TableSessionStatus.Closed;
            session.ClosedAtUtc = now;
            session.ClosedByUserId = tenant.UserId!.Value;
            table.Status = DiningTableStatus.Cleaning;
            table.UpdatedAtUtc = now;
            foreach (var bill in openBills)
            {
                bill.Status = TableBillStatus.Closed;
                bill.ClosedAtUtc = now;
            }
            db.DiningTableStatusHistory.Add(new DiningTableStatusHistory
            {
                DiningTableStatusHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                DiningTableId = table.DiningTableId,
                PreviousStatus = DiningTableStatus.Occupied,
                NewStatus = DiningTableStatus.Cleaning,
                TableSessionId = tableSessionId,
                OccurredAtUtc = now,
                ActorUserId = tenant.UserId.Value
            });
            db.TableSessionHistory.Add(new TableSessionHistory
            {
                TableSessionHistoryId = Guid.NewGuid(),
                OrganizationId = organizationId,
                RestaurantId = restaurantId,
                BranchId = branchId,
                TableSessionId = tableSessionId,
                EventType = TableSessionHistoryEventType.Closed,
                PreviousStatus = previousStatus,
                NewStatus = TableSessionStatus.Closed,
                OccurredAtUtc = now,
                ActorUserId = tenant.UserId.Value
            });
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            return Results.Ok(new CloseTableSessionResponse(
                session.TableSessionId,
                session.Status.ToString(),
                session.Version,
                table.DiningTableId,
                table.Status.ToString(),
                table.Version,
                openBills.Select(bill => bill.TableBillId).ToArray()));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "La sesión, un pedido o la mesa cambió durante el cierre." });
        }
        catch (Exception exception) when (IsTableWriteRace(exception))
        {
            return Results.Conflict(new { error = "La sesión cambió durante el cierre. Actualiza y vuelve a intentarlo." });
        }
    }

    private Task<DiningTable?> LockDiningTableAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableId) =>
        db.DiningTables.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.DiningTable WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND DiningTableId = {tableId}
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<TableSession?> LockTableSessionAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId) =>
        db.TableSessions.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.TableSession WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND TableSessionId = {tableSessionId}
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<Order?> LockOrderAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId) =>
        db.Orders.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.[Order] WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND OrderId = {orderId}
                """)
            .SingleOrDefaultAsync(Ct);

    private Task<List<OrderLine>> LockOrderLinesAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid orderId) =>
        db.OrderLines.FromSqlInterpolated($"""
                SELECT *
                FROM dbo.OrderLine WITH (UPDLOCK, HOLDLOCK)
                WHERE OrganizationId = {organizationId}
                    AND RestaurantId = {restaurantId}
                    AND BranchId = {branchId}
                    AND OrderId = {orderId}
                ORDER BY OrderLineId
                """)
            .ToListAsync(Ct);

    private static (string? Code, string? Name, short Capacity, string? Error) NormalizeTable(
        string? code,
        string? name,
        short capacity)
    {
        var normalizedCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        var normalizedName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (normalizedCode is null || normalizedCode.Length > 40)
            return (null, null, 0, "Code es obligatorio y admite hasta 40 caracteres.");
        if (normalizedName is null || normalizedName.Length > 80)
            return (null, null, 0, "Name es obligatorio y admite hasta 80 caracteres.");
        if (capacity is < 1 or > 999)
            return (null, null, 0, "Capacity debe estar entre 1 y 999.");
        return (normalizedCode, normalizedName, capacity, null);
    }

    private static bool HasValidVersion(byte[]? version) => version is { Length: 8 };

    private static bool VersionsEqual(byte[] expected, byte[] actual) =>
        CryptographicOperations.FixedTimeEquals(expected, actual);

    private static bool IsTableWriteRace(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 };

    private static bool IsDuplicateTableCode(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 };

    private static bool IsTableDeadlock(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 1205 };

    private sealed record TablePermissionScope(
        bool Organization,
        Guid[] Restaurants,
        Guid[] Branches)
    {
        public bool Includes(Guid restaurantId, Guid branchId) =>
            Organization || Restaurants.Contains(restaurantId) || Branches.Contains(branchId);
    }

    private sealed record TableAccess(
        TablePermissionScope Read,
        TablePermissionScope Manage,
        TablePermissionScope OpenSession,
        TablePermissionScope MoveSession,
        TablePermissionScope RequestBill,
        TablePermissionScope SplitBill,
        TablePermissionScope CloseSession,
        TablePermissionScope MarkClean)
    {
        public bool HasRead =>
            Read.Organization || Read.Restaurants.Length > 0 || Read.Branches.Length > 0;

        public bool CanRead(Guid restaurantId, Guid branchId) =>
            Read.Includes(restaurantId, branchId);

        public bool CanManage(Guid restaurantId, Guid branchId) =>
            Manage.Includes(restaurantId, branchId);

        public bool CanOpenSession(Guid restaurantId, Guid branchId) =>
            OpenSession.Includes(restaurantId, branchId);

        public bool CanMoveSession(Guid restaurantId, Guid branchId) =>
            MoveSession.Includes(restaurantId, branchId);

        public bool CanRequestBill(Guid restaurantId, Guid branchId) =>
            RequestBill.Includes(restaurantId, branchId);

        public bool CanSplitBill(Guid restaurantId, Guid branchId) =>
            SplitBill.Includes(restaurantId, branchId);

        public bool CanCloseSession(Guid restaurantId, Guid branchId) =>
            CloseSession.Includes(restaurantId, branchId);

        public bool CanMarkClean(Guid restaurantId, Guid branchId) =>
            MarkClean.Includes(restaurantId, branchId);

        public static TableAccess From(IReadOnlyList<EffectivePermissionGrant> grants) => new(
            For(grants, "tables.read"),
            For(grants, "tables.manage"),
            For(grants, "tables.open_session"),
            For(grants, "tables.move_session"),
            For(grants, "tables.request_bill"),
            For(grants, "tables.split_bill"),
            For(grants, "tables.close_session"),
            For(grants, "tables.mark_clean"));

        private static TablePermissionScope For(
            IReadOnlyList<EffectivePermissionGrant> grants,
            string permissionKey)
        {
            var matching = grants.Where(grant => grant.PermissionKey == permissionKey).ToArray();
            return new TablePermissionScope(
                matching.Any(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Organization)),
                matching.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
                    .Select(grant => grant.ResourceId).Distinct().ToArray(),
                matching.Where(grant => grant.ScopeType == nameof(MembershipRoleScopeType.Branch))
                    .Select(grant => grant.ResourceId).Distinct().ToArray());
        }
    }
}

internal sealed record CreateDiningTableRequest(
    [property: System.Text.Json.Serialization.JsonRequired] string? Code,
    [property: System.Text.Json.Serialization.JsonRequired] string? Name,
    [property: System.Text.Json.Serialization.JsonRequired] short Capacity);

internal sealed record UpdateDiningTableRequest(
    [property: System.Text.Json.Serialization.JsonRequired] string? Code,
    [property: System.Text.Json.Serialization.JsonRequired] string? Name,
    [property: System.Text.Json.Serialization.JsonRequired] short Capacity,
    [property: System.Text.Json.Serialization.JsonRequired] byte[]? ExpectedVersion);

internal sealed record TableVersionRequest(
    [property: System.Text.Json.Serialization.JsonRequired] byte[]? ExpectedVersion);

internal sealed record TableSessionVersionRequest(
    [property: System.Text.Json.Serialization.JsonRequired] byte[]? ExpectedSessionVersion);

internal sealed record MoveTableSessionRequest(
    [property: System.Text.Json.Serialization.JsonRequired] Guid DestinationDiningTableId,
    [property: System.Text.Json.Serialization.JsonRequired] byte[]? ExpectedSessionVersion,
    [property: System.Text.Json.Serialization.JsonRequired] byte[]? ExpectedSourceTableVersion,
    [property: System.Text.Json.Serialization.JsonRequired] byte[]? ExpectedDestinationTableVersion);

internal sealed record DiningTableResponse(
    Guid DiningTableId,
    string Code,
    string Name,
    short Capacity,
    string Status,
    byte[] Version)
{
    public static DiningTableResponse From(DiningTable table) => new(
        table.DiningTableId,
        table.Code,
        table.Name,
        table.Capacity,
        table.Status.ToString(),
        table.Version);
}

internal sealed record OpenTableSessionResponse(
    Guid TableSessionId,
    string Status,
    byte[] Version,
    Guid DiningTableId,
    byte[] DiningTableVersion,
    Guid PrimaryTableBillId,
    short PrimaryTableBillNumber);

internal sealed record MoveTableSessionResponse(
    Guid TableSessionId,
    string Status,
    byte[] Version,
    Guid SourceDiningTableId,
    string SourceStatus,
    byte[] SourceVersion,
    Guid DestinationDiningTableId,
    string DestinationStatus,
    byte[] DestinationVersion);

internal sealed record TableSessionResponse(Guid TableSessionId, string Status, byte[] Version)
{
    public static TableSessionResponse From(TableSession session) => new(
        session.TableSessionId,
        session.Status.ToString(),
        session.Version);
}

internal sealed record CloseTableSessionResponse(
    Guid TableSessionId,
    string Status,
    byte[] Version,
    Guid DiningTableId,
    string DiningTableStatus,
    byte[] DiningTableVersion,
    IReadOnlyList<Guid> ClosedTableBillIds);

internal sealed record TablesContextResponse(IReadOnlyList<DiningTableContext> Tables);

internal sealed record TableOrganizationBranchContext(
    Guid RestaurantId,
    string RestaurantName,
    Guid BranchId,
    string BranchName,
    bool CanRead,
    bool CanManage,
    bool CanOpenSession,
    bool CanMoveSession,
    bool CanRequestBill,
    bool CanSplitBill,
    bool CanCloseSession,
    bool CanMarkClean);

internal sealed record DiningTableContext(
    Guid DiningTableId,
    string Code,
    string Name,
    short Capacity,
    string Status,
    byte[] Version,
    TableSessionContext? ActiveSession);

internal sealed record TableSessionContext(
    Guid TableSessionId,
    string Status,
    byte[] Version,
    DateTime OpenedAtUtc,
    IReadOnlyList<TableOrderContext> Orders,
    IReadOnlyList<TableBillContext> OpenBills);

internal sealed record TableOrderContext(
    Guid OrderId,
    long OrderNumber,
    string Channel,
    string Status,
    string PaymentStatus,
    decimal SubtotalAmount,
    decimal DiscountAmount,
    decimal TotalAmount,
    decimal? DiscountPercentage,
    DateTime CreatedAtUtc);

internal sealed record TableBillContext(
    Guid TableBillId,
    short Number,
    string Status,
    decimal TotalAmount,
    IReadOnlyList<TableBillLineContext> Lines);

internal sealed record TableBillLineContext(
    Guid TableBillLineId,
    Guid OrderId,
    Guid OrderLineId,
    string ProductName,
    string Status,
    int Quantity,
    decimal UnitAmount,
    decimal TotalAmount,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal NetUnitAmount,
    decimal? DiscountPercentage,
    decimal? OrderDiscountPercentage,
    byte[] Version);
