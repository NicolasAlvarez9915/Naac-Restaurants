using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Inventory;

internal sealed partial class InventoryService
{
    internal async Task<IResult> ItemsAsync() => Results.Ok(await LoadItemsAsync());

    private async Task<IEnumerable<object>> LoadItemsAsync()
    {
        var items = await Entries<InventoryItem>().AsNoTracking().OrderBy(i => i.Name).ThenBy(i => i.InventoryItemId)
            .ToListAsync(Ct);
        var units = await db.UnitsOfMeasure.AsNoTracking().ToDictionaryAsync(u => u.UnitOfMeasureId, Ct);
        var alternatives = (await Entries<InventoryItemUnit>().AsNoTracking().ToListAsync(Ct))
            .ToLookup(u => u.InventoryItemId);
        object Describe(Guid id, decimal factor, bool active)
        {
            var unit = units[id];
            return new
            {
                unit.UnitOfMeasureId, unit.Code, unit.Name, unit.Symbol, Dimension = unit.Dimension.ToString(),
                BaseQuantityPerUnit = factor, IsActive = active && unit.Status == InventoryStatus.Active
            };
        }

        return items.Select(i => new
        {
            i.InventoryItemId, i.Name, i.Description, ItemKind = i.ItemKind.ToString(),
            IsActive = i.Status == InventoryStatus.Active, i.BaseUnitOfMeasureId,
            BaseUnit = Describe(i.BaseUnitOfMeasureId, 1m, true),
            Units = alternatives[i.InventoryItemId].OrderBy(u => units[u.UnitOfMeasureId].Code, StringComparer.Ordinal)
                .Select(u => Describe(u.UnitOfMeasureId, u.BaseQuantityPerUnit, u.IsActive))
        });
    }

    internal async Task<IResult> SaveItemAsync(Guid? id, CreateItemRequest request, bool active)
    {
        var name = request.Name?.Trim();
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (name is null or { Length: 0 or > 160 } || description?.Length > 500 ||
            request.ItemKind is not ("Ingredient" or "FinishedGood" or "Supply"))
            return Invalid("Revisa el nombre, la descripción y el tipo de artículo.");

        var kind = Enum.Parse<InventoryItemKind>(request.ItemKind);
        var now = DateTime.UtcNow;
        var item = id.HasValue ? await Entries<InventoryItem>().SingleOrDefaultAsync(i => i.InventoryItemId == id, Ct)
            : new InventoryItem
            {
                OrganizationId = Org, InventoryItemId = Guid.NewGuid(), CreatedAtUtc = now, CreatedByUserId = Actor
            };
        if (item is null) return Results.NotFound();
        var unit = await db.UnitsOfMeasure.AsNoTracking().SingleOrDefaultAsync(u =>
            u.UnitOfMeasureId == request.BaseUnitOfMeasureId, Ct);
        if (unit is null) return Results.NotFound();
        if (unit.Status != InventoryStatus.Active && (!id.HasValue || item.BaseUnitOfMeasureId != unit.UnitOfMeasureId || active))
            return Conflict("Selecciona una unidad base activa.");

        if (id.HasValue)
        {
            var changedBase = item.BaseUnitOfMeasureId != unit.UnitOfMeasureId;
            if ((changedBase || kind != item.ItemKind) && await ReferencedAsync(item.InventoryItemId))
                return Conflict("El artículo tiene referencias. No se puede cambiar su tipo ni su unidad base.");
            if (changedBase && await Entries<InventoryItemUnit>().AnyAsync(u => u.InventoryItemId == id, Ct))
                return Conflict("La unidad base ya define los factores de las conversiones existentes.");
            if (!active && (await Entries<ProductInventoryTracking>().AnyAsync(t => t.DirectInventoryItemId == id, Ct)
                || await ActiveLines().AnyAsync(l => l.InventoryItemId == id, Ct)))
                return Conflict("Hay un producto directo o una receta activa que utiliza este artículo.");
        }
        else
        {
            db.InventoryItems.Add(item);
        }

        item.Name = name;
        item.Description = description;
        item.ItemKind = kind;
        item.BaseUnitOfMeasureId = unit.UnitOfMeasureId;
        item.Status = active ? InventoryStatus.Active : InventoryStatus.Inactive;
        Touch(item);
        Audit(id.HasValue ? "item.updated" : "item.created", nameof(InventoryItem), item.InventoryItemId,
            new { item.Name, item.Description, item.ItemKind, item.BaseUnitOfMeasureId, item.Status });
        return Results.Ok(new { item.InventoryItemId });
    }

    private void Touch(InventoryItem item)
    {
        item.UpdatedAtUtc = DateTime.UtcNow;
        item.UpdatedByUserId = Actor;
    }

    private async Task<bool> ReferencedAsync(Guid id) =>
        await Entries<InventoryBalance>().AnyAsync(b => b.InventoryItemId == id, Ct)
        || await Entries<ProductInventoryTracking>().AnyAsync(t => t.DirectInventoryItemId == id, Ct)
        || await Entries<InventoryRecipeLine>().AnyAsync(l => l.InventoryItemId == id, Ct)
        || await Entries<InventoryMovement>().AnyAsync(m => m.InventoryItemId == id, Ct)
        || await Entries<InventoryTransferLine>().AnyAsync(l => l.InventoryItemId == id, Ct);

    private IQueryable<InventoryRecipeLine> ActiveLines() =>
        from line in Entries<InventoryRecipeLine>()
        join recipe in Entries<InventoryRecipe>() on line.InventoryRecipeId equals recipe.InventoryRecipeId
        where recipe.Status == InventoryRecipeStatus.Active
        select line;

    internal async Task<IResult> SaveUnitAsync(Guid itemId, Guid unitId, decimal factor, bool active, bool create)
    {
        if (!ValidDecimal(factor, 9)) return Invalid("El factor debe ser positivo, con hasta 10 enteros y 9 decimales.");
        var item = await Entries<InventoryItem>().SingleOrDefaultAsync(i => i.InventoryItemId == itemId, Ct);
        if (item is null) return Results.NotFound();
        if (unitId == item.BaseUnitOfMeasureId) return Conflict("La unidad base ya tiene factor 1.");
        var unit = await db.UnitsOfMeasure.AsNoTracking().SingleOrDefaultAsync(u => u.UnitOfMeasureId == unitId, Ct);
        if (unit is null) return Results.NotFound();
        if (unit.Status != InventoryStatus.Active) return Conflict("La unidad está inactiva.");
        var dimension = await db.UnitsOfMeasure.Where(u => u.UnitOfMeasureId == item.BaseUnitOfMeasureId)
            .Select(u => u.Dimension).SingleAsync(Ct);
        if (dimension != unit.Dimension) return Invalid("La unidad debe tener la misma dimensión que la base.");
        var conversion = await Entries<InventoryItemUnit>().SingleOrDefaultAsync(u =>
            u.InventoryItemId == itemId && u.UnitOfMeasureId == unitId, Ct);
        if (create && conversion is not null) return Conflict("Esta conversión ya existe.");
        if (!create && conversion is null) return Results.NotFound();
        if (conversion is null)
        {
            conversion = new InventoryItemUnit
            {
                OrganizationId = Org, InventoryItemId = itemId, UnitOfMeasureId = unitId, CreatedAtUtc = DateTime.UtcNow
            };
            db.InventoryItemUnits.Add(conversion);
        }
        else
        {
            // Transfers store base quantities only. Any entered conversion is on the linked movement.
            if (conversion.BaseQuantityPerUnit != factor &&
                (await Entries<InventoryRecipeLine>().AnyAsync(l => l.InventoryItemId == itemId && l.UnitOfMeasureId == unitId, Ct)
                || await Entries<InventoryMovement>().AnyAsync(m => m.InventoryItemId == itemId && m.EnteredUnitOfMeasureId == unitId, Ct)))
                return Conflict("El factor ya se utilizó y debe conservarse.");
            if (!active && await ActiveLines().AnyAsync(l => l.InventoryItemId == itemId && l.UnitOfMeasureId == unitId, Ct))
                return Conflict("Una receta activa utiliza esta conversión.");
        }

        conversion.BaseQuantityPerUnit = factor;
        conversion.IsActive = active;
        conversion.UpdatedAtUtc = DateTime.UtcNow;
        Touch(item);
        Audit(create ? "unit.created" : "unit.updated", nameof(InventoryItemUnit), itemId,
            new { unitId, factor, active });
        return Results.Ok(new { conversion.InventoryItemId, conversion.UnitOfMeasureId });
    }
}
