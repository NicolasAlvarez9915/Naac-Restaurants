using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Inventory;

internal sealed partial class InventoryService
{
    private IQueryable<InventoryTransfer> Transfers => Entries<InventoryTransfer>()
        .Where(t => t.SourceBranchId == BranchId || t.DestinationBranchId == BranchId);

    private IQueryable<InventoryTransferLine> TransferLines(Guid id) => Entries<InventoryTransferLine>()
        .Where(l => l.InventoryTransferId == id).OrderBy(l => l.InventoryItemId);

    private static object Header(InventoryTransfer t) => new
    {
        t.InventoryTransferId, t.SourceBranchId, t.DestinationBranchId, Status = t.Status.ToString(),
        t.ReasonCode, t.ReasonText, t.Version, CreatedAtUtc = Utc(t.CreatedAtUtc), t.CreatedByUserId,
        DispatchedAtUtc = Utc(t.DispatchedAtUtc), t.DispatchedByUserId, ReceivedAtUtc = Utc(t.ReceivedAtUtc),
        t.ReceivedByUserId, CancelledAtUtc = Utc(t.CancelledAtUtc), t.CancelledByUserId
    };

    internal async Task<IResult> TransfersAsync(Guid? cursor, int limit)
    {
        if (limit is < 1 or > 100) return Invalid("El límite debe estar entre 1 y 100.");
        var query = Transfers.AsNoTracking();
        if (cursor.HasValue)
        {
            var at = await query.Where(t => t.InventoryTransferId == cursor)
                .Select(t => (DateTime?)t.CreatedAtUtc).SingleOrDefaultAsync(Ct);
            if (at is null) return Invalid("El cursor no pertenece a esta consulta.");
            query = query.Where(t => t.CreatedAtUtc < at ||
                (t.CreatedAtUtc == at && t.InventoryTransferId.CompareTo(cursor.Value) < 0));
        }
        var rows = await query.OrderByDescending(t => t.CreatedAtUtc).ThenByDescending(t => t.InventoryTransferId)
            .Take(limit + 1).ToListAsync(Ct);
        return Results.Ok(new
        {
            Items = rows.Take(limit).Select(Header),
            NextCursor = rows.Count > limit ? rows[limit - 1].InventoryTransferId : (Guid?)null
        });
    }

    internal async Task<IResult> TransferAsync(Guid id)
    {
        var transfer = await Transfers.AsNoTracking().SingleOrDefaultAsync(t => t.InventoryTransferId == id, Ct);
        if (transfer is null) return Results.NotFound();
        var lines = await TransferLines(id).AsNoTracking().Select(l => new
        {
            l.InventoryTransferLineId, l.InventoryItemId, l.RequestedBaseQuantity, l.DispatchedBaseQuantity,
            l.ReceivedBaseQuantity, l.DiscrepancyCode, l.DiscrepancyText
        }).ToListAsync(Ct);
        var history = await Entries<InventoryTransferStatusHistory>().AsNoTracking()
            .Where(h => h.InventoryTransferId == id).OrderBy(h => h.ChangedAtUtc).ThenBy(h => h.ToStatus)
            .Select(h => new
            {
                FromStatus = h.FromStatus.HasValue ? h.FromStatus.Value.ToString() : null,
                ToStatus = h.ToStatus.ToString(), ChangedAtUtc = Utc(h.ChangedAtUtc), h.ChangedByUserId,
                h.ReasonCode, h.ReasonText
            }).ToListAsync(Ct);
        return Results.Ok(new { Transfer = Header(transfer), Lines = lines, History = history });
    }

    internal async Task<IResult> CreateTransferAsync(CreateTransferRequest request)
    {
        if (request.DestinationBranchId == BranchId) return Invalid("Selecciona una sucursal de destino distinta.");
        var denial = await CheckBranchAsync(request.DestinationBranchId, null, "inventory.record_movement");
        if (denial is not null) return denial;
        var text = CleanText(request.ReasonText);
        if (request.ReasonCode is not ("RESTOCK" or "REBALANCE" or "PREPARATION" or "OTHER")
            || text?.Length > 500 || (request.ReasonCode == "OTHER" && text is null))
            return Invalid("Indica un motivo válido y detalla el motivo OTHER.");
        var transfer = new InventoryTransfer
        {
            OrganizationId = Org, InventoryTransferId = Guid.NewGuid(), SourceBranchId = BranchId,
            DestinationBranchId = request.DestinationBranchId, ReasonCode = request.ReasonCode, ReasonText = text,
            Status = InventoryTransferStatus.Draft, CreatedAtUtc = DateTime.UtcNow, CreatedByUserId = Actor
        };
        var error = await SetLinesAsync(transfer, [], request.Lines);
        if (error is not null) return error;
        db.InventoryTransfers.Add(transfer);
        AddHistory(transfer, null, transfer.CreatedAtUtc);
        Audit("transfer.created", nameof(InventoryTransfer), transfer.InventoryTransferId,
            new { BranchId, request.DestinationBranchId, request.ReasonCode, request.Lines });
        await db.SaveChangesAsync(Ct);
        return Results.Ok(Header(transfer));
    }

    private IQueryable<InventoryItem> UsableItems(Guid[] ids) =>
        from item in Entries<InventoryItem>().AsNoTracking()
        join unit in db.UnitsOfMeasure on item.BaseUnitOfMeasureId equals unit.UnitOfMeasureId
        where ids.Contains(item.InventoryItemId) && item.Status == InventoryStatus.Active && unit.Status == InventoryStatus.Active
        select item;

    private async Task<IResult?> SetLinesAsync(InventoryTransfer transfer, List<InventoryTransferLine> existing,
        TransferLineRequest[]? requested)
    {
        if (requested is not { Length: > 0 } || requested.Any(l => l is null || !ValidDecimal(l.RequestedBaseQuantity, 6)))
            return Invalid("Indica artículos con cantidades positivas de hasta seis decimales.");
        var ids = requested.Select(l => l.InventoryItemId).Distinct().ToArray();
        if (ids.Length != requested.Length) return Invalid("No repitas artículos en la transferencia.");
        if (await Entries<InventoryItem>().CountAsync(i => ids.Contains(i.InventoryItemId), Ct) != ids.Length)
            return Results.NotFound();
        if (await UsableItems(ids).CountAsync(Ct) != ids.Length) return Conflict("El artículo o su unidad base está inactivo.");

        var remaining = existing.ToDictionary(l => l.InventoryItemId);
        foreach (var line in requested)
        {
            if (!remaining.Remove(line.InventoryItemId, out var row))
            {
                row = new InventoryTransferLine
                {
                    OrganizationId = Org, InventoryTransferId = transfer.InventoryTransferId,
                    InventoryTransferLineId = Guid.NewGuid(), InventoryItemId = line.InventoryItemId
                };
                db.InventoryTransferLines.Add(row);
            }
            row.RequestedBaseQuantity = line.RequestedBaseQuantity;
        }
        db.InventoryTransferLines.RemoveRange(remaining.Values);
        return null;
    }

    internal async Task<IResult> ChangeTransferAsync(Guid id, byte[]? expected, TransferOperation operation,
        TransferLineRequest[]? requested = null, ReceiptLineRequest[]? receipts = null)
    {
        var receiving = operation == TransferOperation.Receive;
        var transfer = await Transfers.SingleOrDefaultAsync(t => t.InventoryTransferId == id, Ct);
        if (transfer is null || (receiving ? transfer.DestinationBranchId : transfer.SourceBranchId) != BranchId)
            return Results.NotFound();
        var other = receiving ? transfer.SourceBranchId : transfer.DestinationBranchId;
        var denial = await CheckBranchAsync(other, null, "inventory.record_movement");
        if (denial is not null) return denial;
        if (expected is not { Length: 8 }) return Invalid("Envía la versión de la transferencia.");
        if (!transfer.Version.SequenceEqual(expected)) return Stale();
        var before = transfer.Status;
        if (before != (receiving ? InventoryTransferStatus.InTransit : InventoryTransferStatus.Draft))
            return Conflict("El estado actual no permite esta operación.");
        var now = DateTime.UtcNow;
        var lines = await TransferLines(id).ToListAsync(Ct);
        string action;
        switch (operation)
        {
            case TransferOperation.Edit:
                var error = await SetLinesAsync(transfer, lines, requested);
                if (error is not null) return error;
                // A line edit must also consume the header's rowversion.
                db.Entry(transfer).Property(t => t.ReasonCode).IsModified = true;
                action = "lines-replaced";
                break;
            case TransferOperation.Cancel:
                transfer.Status = InventoryTransferStatus.Cancelled;
                transfer.CancelledAtUtc = now;
                transfer.CancelledByUserId = Actor;
                action = "cancelled";
                break;
            case TransferOperation.Dispatch:
            case TransferOperation.Receive:
                var failure = await MoveTransferAsync(lines, receiving, receipts);
                if (failure is not null) return failure;
                if (receiving)
                {
                    transfer.Status = InventoryTransferStatus.Received;
                    transfer.ReceivedAtUtc = now;
                    transfer.ReceivedByUserId = Actor;
                    action = "received";
                }
                else
                {
                    transfer.Status = InventoryTransferStatus.InTransit;
                    transfer.DispatchedAtUtc = now;
                    transfer.DispatchedByUserId = Actor;
                    action = "dispatched";
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }
        if (transfer.Status != before) AddHistory(transfer, before, now);
        Audit($"transfer.{action}", nameof(InventoryTransfer), id,
            new { transfer.SourceBranchId, transfer.DestinationBranchId, before, transfer.Status, requested, receipts });
        await db.SaveChangesAsync(Ct);
        return Results.Ok(Header(transfer));
    }

    private async Task<IResult?> MoveTransferAsync(List<InventoryTransferLine> lines, bool receiving, ReceiptLineRequest[]? receipts)
    {
        if (lines.Count == 0) return Conflict("La transferencia no tiene líneas.");
        var byLine = new Dictionary<Guid, ReceiptLineRequest>();
        if (receiving)
        {
            if (receipts is null || receipts.Length != lines.Count || receipts.Any(r => r is null ||
                !byLine.TryAdd(r.InventoryTransferLineId, r)) || lines.Any(l => !byLine.ContainsKey(l.InventoryTransferLineId)))
                return Invalid("Incluye todas las líneas de la transferencia exactamente una vez.");
        }
        var ids = lines.Select(l => l.InventoryItemId).ToArray();
        var units = await UsableItems(ids).ToDictionaryAsync(i => i.InventoryItemId, i => i.BaseUnitOfMeasureId, Ct);
        if (units.Count != lines.Count) return Conflict("El artículo o su unidad base está inactivo.");
        foreach (var line in lines)
        {
            var quantity = line.RequestedBaseQuantity;
            if (receiving)
            {
                var receipt = byLine[line.InventoryTransferLineId];
                quantity = receipt.ReceivedBaseQuantity;
                var code = receipt.DiscrepancyCode;
                var text = CleanText(receipt.DiscrepancyText);
                if (!line.DispatchedBaseQuantity.HasValue) return Conflict("Falta la cantidad despachada.");
                if ((quantity != 0 && !ValidDecimal(quantity, 6)) || text?.Length > 500 ||
                    (quantity != line.DispatchedBaseQuantity && code is null) ||
                    code is not (null or "SHORTAGE" or "DAMAGE" or "EXCESS" or "OTHER") || (code == "OTHER" && text is null))
                    return Invalid("Revisa la cantidad recibida y el motivo de cada diferencia.");
                line.ReceivedBaseQuantity = quantity;
                line.DiscrepancyCode = code;
                line.DiscrepancyText = text;
                if (quantity == 0) continue;
            }
            else
            {
                line.DispatchedBaseQuantity = quantity;
            }
            var failure = await PostAsync(new InventoryMovement
            {
                InventoryItemId = line.InventoryItemId, InventoryTransferLineId = line.InventoryTransferLineId,
                MovementType = receiving ? InventoryMovementType.TransferIn : InventoryMovementType.TransferOut,
                Direction = receiving ? InventoryDirection.Inbound : InventoryDirection.Outbound,
                EnteredQuantity = quantity, EnteredUnitOfMeasureId = units[line.InventoryItemId], BaseQuantity = quantity,
                ReasonCode = receiving ? "TRANSFER_IN" : "TRANSFER_OUT", IdempotencyKey = Guid.NewGuid()
            });
            if (failure is not null) return failure;
        }
        return null;
    }

    private void AddHistory(InventoryTransfer transfer, InventoryTransferStatus? previous, DateTime now) =>
        db.InventoryTransferStatusHistory.Add(new InventoryTransferStatusHistory
        {
            OrganizationId = Org, InventoryTransferStatusHistoryId = Guid.NewGuid(),
            InventoryTransferId = transfer.InventoryTransferId, FromStatus = previous, ToStatus = transfer.Status,
            ChangedByUserId = Actor, ChangedAtUtc = now, ReasonCode = transfer.ReasonCode, ReasonText = transfer.ReasonText
        });
}
