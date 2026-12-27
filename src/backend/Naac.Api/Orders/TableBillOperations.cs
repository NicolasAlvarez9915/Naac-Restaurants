using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Orders;

internal sealed partial class OrderService
{
    internal Task<IResult> SplitTableBillAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId,
        SplitTableBillRequest request,
        HttpContext http) =>
        MoveTableBillLinesAsync(
            organizationId, restaurantId, branchId, tableSessionId,
            request.SourceTableBillId, destinationTableBillId: null, request.Lines, split: true, http);

    internal Task<IResult> TransferTableBillAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId,
        TransferTableBillRequest request,
        HttpContext http) =>
        MoveTableBillLinesAsync(
            organizationId, restaurantId, branchId, tableSessionId,
            request.SourceTableBillId, request.DestinationTableBillId, request.Lines, split: false, http);

    private async Task<IResult> MoveTableBillLinesAsync(
        Guid organizationId,
        Guid restaurantId,
        Guid branchId,
        Guid tableSessionId,
        Guid sourceTableBillId,
        Guid? destinationTableBillId,
        IReadOnlyList<MoveTableBillLineRequest>? requestedLines,
        bool split,
        HttpContext http)
    {
        var denial = await AuthorizeBranchAsync(
            organizationId, restaurantId, branchId, "tables.split_bill", http);
        if (denial is not null) return denial;

        var validationError = ValidateMoveTableBillRequest(
            sourceTableBillId, destinationTableBillId, requestedLines, split);
        if (validationError is not null)
            return Results.BadRequest(new { error = validationError });
        var linesToMove = requestedLines!;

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

            var session = await LockTableSessionAsync(
                organizationId, restaurantId, branchId, tableSessionId);
            if (session is null) return Results.NotFound();
            if (session.Status == TableSessionStatus.Closed)
                return Results.Conflict(new { error = "No se pueden reorganizar cuentas de una sesión cerrada." });

            var bills = await db.TableBills.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.TableBill WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                        AND TableSessionId = {tableSessionId}
                    ORDER BY TableBillId
                    """)
                .ToListAsync(Ct);
            var sourceBill = bills.SingleOrDefault(bill => bill.TableBillId == sourceTableBillId);
            if (sourceBill is null) return Results.NotFound();
            if (sourceBill.Status != TableBillStatus.Open)
                return Results.Conflict(new { error = "La cuenta fuente no está abierta." });
            if (destinationTableBillId == sourceTableBillId)
                return Results.Conflict(new { error = "La cuenta fuente y destino deben ser distintas." });

            TableBill? destinationBill = null;
            if (destinationTableBillId.HasValue)
            {
                destinationBill = bills.SingleOrDefault(bill =>
                    bill.TableBillId == destinationTableBillId.Value);
                if (destinationBill is null) return Results.NotFound();
                if (destinationBill.Status != TableBillStatus.Open)
                    return Results.Conflict(new { error = "La cuenta destino no está abierta." });
            }
            else if (bills.Count == 0 || bills.Max(bill => bill.Number) == short.MaxValue)
            {
                return Results.Conflict(new { error = "No hay números de cuenta disponibles para esta sesión." });
            }

            var orderLineIds = linesToMove.Select(line => line.OrderLineId).Distinct().ToArray();
            var orderIds = linesToMove.Select(line => line.OrderId).Distinct().ToArray();
            var inScopeOrderIds = await db.Orders.AsNoTracking()
                .Where(order => order.OrganizationId == organizationId
                    && order.RestaurantId == restaurantId
                    && order.BranchId == branchId
                    && orderIds.Contains(order.OrderId))
                .Select(order => order.OrderId)
                .ToArrayAsync(Ct);
            if (inScopeOrderIds.Length != orderIds.Length)
                return Results.NotFound();

            var sessionOrders = await db.TableSessionOrders.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.TableSessionOrder WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                        AND TableSessionId = {tableSessionId}
                    """)
                .Where(link => orderIds.Contains(link.OrderId))
                .ToListAsync(Ct);
            var associatedOrderIds = sessionOrders.Select(link => link.OrderId).ToHashSet();
            if (orderIds.Any(orderId => !associatedOrderIds.Contains(orderId)))
                return Results.Conflict(new { error = "Una o más órdenes no pertenecen a esta sesión." });

            var lines = await db.OrderLines.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.OrderLine WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                    """)
                .Where(line => orderLineIds.Contains(line.OrderLineId))
                .OrderBy(line => line.OrderLineId)
                .ToListAsync(Ct);
            if (lines.Count != orderLineIds.Length)
                return Results.NotFound();
            var linesById = lines.ToDictionary(line => line.OrderLineId);
            foreach (var requested in linesToMove)
            {
                if (!linesById.TryGetValue(requested.OrderLineId, out var line)
                    || line.OrderId != requested.OrderId)
                {
                    return Results.Conflict(new { error = "Una o más líneas no pertenecen a la orden indicada." });
                }
                if (line.Status == OrderLineStatus.Cancelled)
                    return Results.Conflict(new { error = "No se pueden mover líneas canceladas." });
            }

            var paidLineIds = await db.PaymentAllocations.AsNoTracking()
                .Where(allocation => allocation.OrganizationId == organizationId
                    && allocation.RestaurantId == restaurantId
                    && allocation.BranchId == branchId
                    && orderIds.Contains(allocation.OrderId)
                    && orderLineIds.Contains(allocation.OrderLineId))
                .Select(allocation => allocation.OrderLineId)
                .Distinct()
                .ToArrayAsync(Ct);
            if (paidLineIds.Length > 0)
                return Results.Conflict(new { error = "No se pueden mover líneas con pagos asignados." });

            var assignments = await db.TableBillLines.FromSqlInterpolated($"""
                    SELECT *
                    FROM dbo.TableBillLine WITH (UPDLOCK, HOLDLOCK)
                    WHERE OrganizationId = {organizationId}
                        AND RestaurantId = {restaurantId}
                        AND BranchId = {branchId}
                        AND TableSessionId = {tableSessionId}
                    ORDER BY TableBillLineId
                    """)
                .ToListAsync(Ct);
            assignments = assignments.Where(assignment => orderLineIds.Contains(assignment.OrderLineId)).ToList();

            foreach (var requested in linesToMove)
            {
                var matching = assignments.Where(assignment =>
                    assignment.OrderId == requested.OrderId
                    && assignment.OrderLineId == requested.OrderLineId).ToArray();
                var sourceAssignment = matching.SingleOrDefault(assignment =>
                    assignment.TableBillId == sourceBill.TableBillId);
                if (sourceAssignment is null)
                    return Results.Conflict(new { error = "No existe la asignación fuente vigente para la línea." });
                if (!CryptographicOperations.FixedTimeEquals(
                    requested.ExpectedAssignmentVersion!, sourceAssignment.Version))
                {
                    return Results.Conflict(new { error = "La asignación cambió; actualiza las cuentas e inténtalo de nuevo." });
                }

                var line = linesById[requested.OrderLineId];
                if (matching.Sum(assignment => (long)assignment.Quantity) != line.Quantity)
                {
                    return Results.Conflict(new
                    {
                        error = "La cantidad asignada de la línea no coincide con su cantidad activa."
                    });
                }
                if (requested.Quantity > sourceAssignment.Quantity)
                    return Results.Conflict(new { error = "La cantidad solicitada supera la asignación fuente." });

                if (destinationBill is not null)
                {
                    var targetAssignment = matching.SingleOrDefault(assignment =>
                        assignment.TableBillId == destinationBill.TableBillId);
                    if (targetAssignment is not null
                        && targetAssignment.Quantity + requested.Quantity > 999)
                    {
                        return Results.Conflict(new { error = "La cantidad de la asignación destino superaría 999." });
                    }
                }
            }

            if (destinationBill is null)
            {
                destinationBill = new TableBill
                {
                    TableBillId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    TableSessionId = tableSessionId,
                    Number = checked((short)(bills.Max(bill => bill.Number) + 1)),
                    Status = TableBillStatus.Open,
                    CreatedAtUtc = UtcNow(),
                    CreatedByUserId = tenant.UserId!.Value
                };
                db.TableBills.Add(destinationBill);
                bills.Add(destinationBill);
            }

            var now = UtcNow();
            foreach (var requested in linesToMove)
            {
                var sourceAssignment = assignments.Single(assignment =>
                    assignment.TableBillId == sourceBill.TableBillId
                    && assignment.OrderId == requested.OrderId
                    && assignment.OrderLineId == requested.OrderLineId);
                var movedFromCompleteAssignment = requested.Quantity == sourceAssignment.Quantity;
                var targetAssignment = assignments.SingleOrDefault(assignment =>
                    assignment.TableBillId == destinationBill.TableBillId
                    && assignment.OrderId == requested.OrderId
                    && assignment.OrderLineId == requested.OrderLineId);

                if (requested.Quantity == sourceAssignment.Quantity)
                    db.TableBillLines.Remove(sourceAssignment);
                else
                {
                    sourceAssignment.Quantity -= requested.Quantity;
                    sourceAssignment.UpdatedAtUtc = now;
                }

                if (targetAssignment is null)
                {
                    targetAssignment = new TableBillLine
                    {
                        TableBillLineId = Guid.NewGuid(),
                        OrganizationId = organizationId,
                        RestaurantId = restaurantId,
                        BranchId = branchId,
                        TableSessionId = tableSessionId,
                        TableBillId = destinationBill.TableBillId,
                        OrderId = requested.OrderId,
                        OrderLineId = requested.OrderLineId,
                        Quantity = requested.Quantity,
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now
                    };
                    db.TableBillLines.Add(targetAssignment);
                    assignments.Add(targetAssignment);
                }
                else
                {
                    targetAssignment.Quantity += requested.Quantity;
                    targetAssignment.UpdatedAtUtc = now;
                }

                db.TableBillLineHistory.Add(new TableBillLineHistory
                {
                    TableBillLineHistoryId = Guid.NewGuid(),
                    OrganizationId = organizationId,
                    RestaurantId = restaurantId,
                    BranchId = branchId,
                    TableSessionId = tableSessionId,
                    OrderId = requested.OrderId,
                    OrderLineId = requested.OrderLineId,
                    EventType = split || !movedFromCompleteAssignment
                        ? TableBillLineHistoryEventType.Split
                        : TableBillLineHistoryEventType.Moved,
                    FromTableBillId = sourceBill.TableBillId,
                    ToTableBillId = destinationBill.TableBillId,
                    Quantity = requested.Quantity,
                    OccurredAtUtc = now,
                    ActorUserId = tenant.UserId!.Value
                });
            }

            await db.SaveChangesAsync(Ct);
            var affectedBillIds = new[] { sourceBill.TableBillId, destinationBill.TableBillId };
            var affectedAssignments = await db.TableBillLines.AsNoTracking()
                .Where(assignment => assignment.OrganizationId == organizationId
                    && assignment.RestaurantId == restaurantId
                    && assignment.BranchId == branchId
                    && assignment.TableSessionId == tableSessionId
                    && affectedBillIds.Contains(assignment.TableBillId)
                    && orderLineIds.Contains(assignment.OrderLineId))
                .OrderBy(assignment => assignment.OrderId)
                .ThenBy(assignment => assignment.OrderLineId)
                .ToListAsync(Ct);
            var response = new MoveTableBillResponse(
                affectedBillIds.Select(id =>
                {
                    var bill = bills.Single(item => item.TableBillId == id);
                    var currentAssignments = affectedAssignments
                        .Where(assignment => assignment.TableBillId == id)
                        .Select(assignment => new TableBillAssignmentResponse(
                            assignment.TableBillLineId,
                            assignment.OrderId,
                            assignment.OrderLineId,
                            assignment.Quantity,
                            assignment.Version))
                        .ToArray();
                    return new TableBillMutationResponse(
                        bill.TableBillId, bill.Number, bill.Status.ToString(), bill.Version, currentAssignments);
                }).ToArray());
            await transaction.CommitAsync(Ct);
            return Results.Ok(response);
        }
        catch (Exception exception) when (IsTableWriteRace(exception))
        {
            return Results.Conflict(new
            {
                error = "La cuenta o una asignación cambió durante la operación; actualiza e inténtalo de nuevo."
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new
            {
                error = "La asignación cambió durante la operación; actualiza e inténtalo de nuevo."
            });
        }
    }

    private static string? ValidateMoveTableBillRequest(
        Guid sourceTableBillId,
        Guid? destinationTableBillId,
        IReadOnlyList<MoveTableBillLineRequest>? lines,
        bool split)
    {
        if (sourceTableBillId == Guid.Empty
            || (destinationTableBillId.HasValue && destinationTableBillId.Value == Guid.Empty)
            || (split && destinationTableBillId.HasValue)
            || (!split && !destinationTableBillId.HasValue))
        {
            return "Los identificadores de cuenta deben ser válidos para la operación.";
        }
        if (lines is null || lines.Count == 0)
            return "Debe indicarse al menos una línea para mover.";
        if (lines.Any(line => line is null
            || line.OrderId == Guid.Empty
            || line.OrderLineId == Guid.Empty
            || line.Quantity is < 1 or > 999
            || line.ExpectedAssignmentVersion is not { Length: 8 }))
        {
            return "Cada línea requiere IDs válidos, cantidad entre 1 y 999 y rowversion de 8 bytes.";
        }
        if (lines.Select(line => (line.OrderId, line.OrderLineId)).Distinct().Count() != lines.Count)
            return "No se puede repetir una línea en la misma operación.";
        return null;
    }
}

internal sealed record SplitTableBillRequest(
    [property: System.Text.Json.Serialization.JsonRequired] Guid SourceTableBillId,
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<MoveTableBillLineRequest>? Lines);

internal sealed record TransferTableBillRequest(
    [property: System.Text.Json.Serialization.JsonRequired] Guid SourceTableBillId,
    [property: System.Text.Json.Serialization.JsonRequired] Guid DestinationTableBillId,
    [property: System.Text.Json.Serialization.JsonRequired] IReadOnlyList<MoveTableBillLineRequest>? Lines);

internal sealed record MoveTableBillLineRequest(
    [property: System.Text.Json.Serialization.JsonRequired] Guid OrderId,
    [property: System.Text.Json.Serialization.JsonRequired] Guid OrderLineId,
    [property: System.Text.Json.Serialization.JsonRequired] int Quantity,
    [property: System.Text.Json.Serialization.JsonRequired] byte[]? ExpectedAssignmentVersion);

internal sealed record MoveTableBillResponse(
    IReadOnlyList<TableBillMutationResponse> Bills);

internal sealed record TableBillMutationResponse(
    Guid TableBillId,
    short Number,
    string Status,
    byte[] Version,
    IReadOnlyList<TableBillAssignmentResponse> Assignments);

internal sealed record TableBillAssignmentResponse(
    Guid TableBillLineId,
    Guid OrderId,
    Guid OrderLineId,
    int Quantity,
    byte[] Version);
