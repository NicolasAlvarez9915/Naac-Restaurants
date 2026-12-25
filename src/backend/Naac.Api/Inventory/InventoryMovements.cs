using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Inventory;

internal sealed partial class InventoryService
{
    private IQueryable<InventoryMovement> Ledger(Guid itemId) =>
        Entries<InventoryMovement>().Where(m => m.BranchId == BranchId && m.InventoryItemId == itemId);

    internal async Task<IResult> BalancesAsync()
    {
        var rows = await (
            from item in Entries<InventoryItem>().AsNoTracking()
            join unit in db.UnitsOfMeasure on item.BaseUnitOfMeasureId equals unit.UnitOfMeasureId
            join balance in Entries<InventoryBalance>().Where(b => b.BranchId == BranchId)
                on item.InventoryItemId equals balance.InventoryItemId into balances
            from balance in balances.DefaultIfEmpty()
            where item.Status == InventoryStatus.Active
            orderby item.Name, item.InventoryItemId
            let quantity = balance == null ? 0m : balance.OnHandBaseQuantity
            select new
            {
                item.InventoryItemId, item.Name,
                BaseUnit = new { unit.UnitOfMeasureId, unit.Code, unit.Name, unit.Symbol },
                OnHandBaseQuantity = quantity, AvailableBaseQuantity = quantity
            }).ToListAsync(Ct);
        return Results.Ok(rows);
    }

    internal async Task<IResult> MovementsAsync(Guid itemId, DateTimeOffset? from, DateTimeOffset? to, Guid? cursor, int limit)
    {
        if (limit is < 1 or > 100 || from >= to || from?.Offset.Ticks is not (null or 0) || to?.Offset.Ticks is not (null or 0))
            return Invalid("Indica fechas UTC en orden y un límite entre 1 y 100.");
        if (!await Entries<InventoryItem>().AnyAsync(i => i.InventoryItemId == itemId, Ct)) return Results.NotFound();
        var query = Ledger(itemId).AsNoTracking();
        if (from.HasValue) query = query.Where(m => m.OccurredAtUtc >= from.Value.UtcDateTime);
        if (to.HasValue) query = query.Where(m => m.OccurredAtUtc < to.Value.UtcDateTime);
        if (cursor.HasValue)
        {
            var at = await query.Where(m => m.InventoryMovementId == cursor)
                .Select(m => (DateTime?)m.OccurredAtUtc).SingleOrDefaultAsync(Ct);
            if (at is null) return Invalid("El cursor no pertenece a esta consulta.");
            query = query.Where(m => m.OccurredAtUtc < at ||
                (m.OccurredAtUtc == at && m.InventoryMovementId.CompareTo(cursor.Value) < 0));
        }
        var rows = await query.OrderByDescending(m => m.OccurredAtUtc).ThenByDescending(m => m.InventoryMovementId)
            .Take(limit + 1).ToListAsync(Ct);
        return Results.Ok(new
        {
            Items = rows.Take(limit).Select(MovementView),
            NextCursor = rows.Count > limit ? rows[limit - 1].InventoryMovementId : (Guid?)null
        });
    }

    private static object MovementView(InventoryMovement m) => new
    {
        m.InventoryMovementId, m.BranchId, m.InventoryItemId, MovementType = m.MovementType.ToString(),
        Direction = m.Direction.ToString(), m.EnteredQuantity, m.EnteredUnitOfMeasureId, m.BaseQuantity,
        m.ReasonCode, m.ReasonText, m.InventoryTransferLineId, OccurredAtUtc = Utc(m.OccurredAtUtc), m.ActorUserId
    };

    internal async Task<IResult> RecordAsync(MovementRequest request)
    {
        if (request.IdempotencyKey == Guid.Empty) return Invalid("Indica una clave de idempotencia.");
        if (request.MovementType == "CountCorrection" && !await AllowedAsync(BranchId, "inventory.adjust"))
            return Results.Forbid();
        var text = CleanText(request.ReasonText);
        var previous = await db.InventoryMovements.FromSql($"""
            SELECT * FROM dbo.InventoryMovement WITH (UPDLOCK, HOLDLOCK)
            WHERE OrganizationId = {Org} AND IdempotencyKey = {request.IdempotencyKey}
            """).AsNoTracking().SingleOrDefaultAsync(Ct);
        if (previous is not null)
        {
            return previous.BranchId == BranchId && previous.InventoryTransferLineId is null
                && previous.MovementType is not (InventoryMovementType.SaleConsumption or InventoryMovementType.TransferIn or InventoryMovementType.TransferOut)
                && previous.InventoryItemId == request.InventoryItemId && previous.MovementType.ToString() == request.MovementType
                && previous.Direction.ToString() == request.Direction && previous.EnteredQuantity == request.Quantity
                && previous.EnteredUnitOfMeasureId == request.UnitOfMeasureId && previous.ReasonCode == request.ReasonCode
                && previous.ReasonText == text
                ? Results.Ok(MovementView(previous)) : Conflict("La clave ya se utilizó para otra operación.");
        }

        var code = request.MovementType switch
        {
            "InitialStock" when request.Direction == "Inbound" => "INITIAL_STOCK",
            "PurchaseReceipt" when request.Direction == "Inbound" => "PURCHASE_RECEIPT",
            "ProductionConsumption" when request.Direction == "Outbound" => "PRODUCTION_CONSUMPTION",
            "WasteSpoilage" when request.Direction == "Outbound" => "WASTE_SPOILAGE",
            "Damage" when request.Direction == "Outbound" => "DAMAGE",
            "SupplierReturn" when request.Direction == "Outbound" => "SUPPLIER_RETURN",
            "CountCorrection" => "COUNT_CORRECTION",
            "Other" => "OTHER",
            _ => null
        };
        if (code is null || request.ReasonCode != code || request.Direction is not ("Inbound" or "Outbound")
            || text?.Length > 500 || (text is null && code is "COUNT_CORRECTION" or "OTHER" or "DAMAGE" or "WASTE_SPOILAGE" or "SUPPLIER_RETURN"))
            return Invalid("Revisa el tipo, la dirección y el motivo del movimiento.");
        if (!ValidDecimal(request.Quantity, 6)) return Invalid("La cantidad debe ser positiva con hasta seis decimales.");

        var item = await Entries<InventoryItem>().AsNoTracking().SingleOrDefaultAsync(i => i.InventoryItemId == request.InventoryItemId, Ct);
        if (item is null) return Results.NotFound();
        var basis = await db.UnitsOfMeasure.AsNoTracking().SingleAsync(u => u.UnitOfMeasureId == item.BaseUnitOfMeasureId, Ct);
        if (item.Status != InventoryStatus.Active || basis.Status != InventoryStatus.Active)
            return Conflict("El artículo y su unidad base deben estar activos.");
        var factor = 1m;
        if (request.UnitOfMeasureId != basis.UnitOfMeasureId)
        {
            var conversion = await (
                from alternative in Entries<InventoryItemUnit>()
                join unit in db.UnitsOfMeasure on alternative.UnitOfMeasureId equals unit.UnitOfMeasureId
                where alternative.InventoryItemId == request.InventoryItemId && alternative.UnitOfMeasureId == request.UnitOfMeasureId
                    && alternative.IsActive && unit.Status == InventoryStatus.Active && unit.Dimension == basis.Dimension
                select (decimal?)alternative.BaseQuantityPerUnit).SingleOrDefaultAsync(Ct);
            if (!conversion.HasValue) return Conflict("La unidad no es una conversión activa de este artículo.");
            factor = conversion.Value;
        }
        var quantity = decimal.Round(request.Quantity * factor, 6, MidpointRounding.AwayFromZero);
        if (!ValidDecimal(quantity, 6)) return Invalid("La cantidad convertida es cero o excede el límite de almacenamiento.");
        var movement = new InventoryMovement
        {
            InventoryItemId = request.InventoryItemId, MovementType = Enum.Parse<InventoryMovementType>(request.MovementType!),
            Direction = Enum.Parse<InventoryDirection>(request.Direction), EnteredQuantity = request.Quantity,
            EnteredUnitOfMeasureId = request.UnitOfMeasureId, BaseQuantity = quantity, ReasonCode = code,
            ReasonText = text, IdempotencyKey = request.IdempotencyKey
        };
        var error = await PostAsync(movement);
        if (error is not null) return error;
        // Read back SQL decimal scales and timestamps so replays have the same wire representation.
        await db.SaveChangesAsync(Ct);
        var persisted = await Ledger(movement.InventoryItemId).AsNoTracking()
            .SingleAsync(m => m.InventoryMovementId == movement.InventoryMovementId, Ct);
        return Results.Ok(MovementView(persisted));
    }

    private async Task<IResult?> PostAsync(InventoryMovement movement)
    {
        // Lock the key range even when the branch has no balance row yet.
        var balance = await db.InventoryBalances.FromSql($"""
            SELECT * FROM dbo.InventoryBalance WITH (UPDLOCK, HOLDLOCK)
            WHERE OrganizationId = {Org} AND BranchId = {BranchId} AND InventoryItemId = {movement.InventoryItemId}
            """).SingleOrDefaultAsync(Ct);
        if (movement.MovementType == InventoryMovementType.InitialStock &&
            (balance is not null || await Ledger(movement.InventoryItemId).AnyAsync(Ct)))
            return Conflict("Ya existe saldo o historial. Utiliza una corrección de conteo.");
        var before = balance?.OnHandBaseQuantity ?? 0m;
        var after = before + (movement.Direction == InventoryDirection.Inbound ? movement.BaseQuantity : -movement.BaseQuantity);
        if (after < 0) return Conflict("Existencia insuficiente en la sucursal.");
        if (after >= 10000000000000m) return Conflict("El saldo excede el límite de almacenamiento.");
        if (balance is null)
        {
            balance = new InventoryBalance { OrganizationId = Org, BranchId = BranchId, InventoryItemId = movement.InventoryItemId };
            db.InventoryBalances.Add(balance);
        }
        movement.OrganizationId = Org;
        movement.InventoryMovementId = Guid.NewGuid();
        movement.BranchId = BranchId;
        movement.ActorUserId = Actor;
        movement.OccurredAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).UtcDateTime;
        balance.OnHandBaseQuantity = after;
        balance.UpdatedAtUtc = movement.OccurredAtUtc;
        db.InventoryMovements.Add(movement);
        Audit("movement.recorded", nameof(InventoryMovement), movement.InventoryMovementId,
            new { RestaurantId, BranchId, movement.InventoryItemId, movement.ReasonCode, movement.InventoryTransferLineId, before, after });
        return null;
    }
}
