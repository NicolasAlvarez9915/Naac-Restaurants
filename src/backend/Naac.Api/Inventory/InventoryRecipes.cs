using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Inventory;

internal sealed partial class InventoryService
{
    private IQueryable<InventoryRecipe> Recipes => Entries<InventoryRecipe>()
        .Where(r => r.RestaurantId == RestaurantId && r.ProductId == ProductId);

    private IQueryable<InventoryRecipeLine> Lines(Guid recipeId) =>
        Entries<InventoryRecipeLine>().Where(l => l.InventoryRecipeId == recipeId);

    private Task<ProductInventoryTracking?> CurrentTrackingAsync() => Entries<ProductInventoryTracking>()
        .SingleOrDefaultAsync(t => t.RestaurantId == RestaurantId && t.ProductId == ProductId, Ct);

    private IResult TrackingResult(ProductInventoryTracking? tracking) => Results.Ok(new
    {
        ProductId, TrackingMode = (tracking?.TrackingMode ?? InventoryTrackingMode.NotTracked).ToString(),
        DirectInventoryItemId = tracking?.DirectInventoryItemId, Version = tracking?.Version
    });

    internal async Task<IResult> TrackingAsync() => TrackingResult(await CurrentTrackingAsync());

    internal async Task<IResult> SetTrackingAsync(TrackingRequest request)
    {
        if (request.TrackingMode is not ("NotTracked" or "DirectStock" or "RecipeTracked")
            || (request.TrackingMode == "DirectStock") != request.DirectInventoryItemId.HasValue
            || request.ExpectedVersion is { Length: not 8 })
            return Invalid("Revisa el modo, el artículo directo y la versión.");

        var tracking = await CurrentTrackingAsync();
        if (tracking is null ? request.ExpectedVersion is not null :
            request.ExpectedVersion is null || !tracking.Version.SequenceEqual(request.ExpectedVersion)) return Stale();
        if (request.DirectInventoryItemId is Guid itemId)
        {
            var item = await (from i in Entries<InventoryItem>()
                              join u in db.UnitsOfMeasure on i.BaseUnitOfMeasureId equals u.UnitOfMeasureId
                              where i.InventoryItemId == itemId
                              select new { i.Status, i.ItemKind, u.Dimension, UnitStatus = u.Status }).SingleOrDefaultAsync(Ct);
            if (item is null) return Results.NotFound();
            if (item.Status != InventoryStatus.Active || item.ItemKind != InventoryItemKind.FinishedGood ||
                item.Dimension != UnitDimension.Count || item.UnitStatus != InventoryStatus.Active)
                return Conflict("El seguimiento directo requiere un producto terminado activo con unidad de conteo activa.");
        }

        var active = await Recipes.SingleOrDefaultAsync(r => r.Status == InventoryRecipeStatus.Active, Ct);
        var mode = Enum.Parse<InventoryTrackingMode>(request.TrackingMode);
        if (mode == InventoryTrackingMode.RecipeTracked)
        {
            if (active is null) return Conflict("Activa primero una receta completa.");
            var error = await ValidateRecipeAsync(active.InventoryRecipeId);
            if (error is not null) return error;
        }
        else if (active is not null)
        {
            Retire(active);
        }

        tracking = SetTracking(tracking, mode, request.DirectInventoryItemId);
        await db.SaveChangesAsync(Ct);
        return TrackingResult(tracking);
    }

    private ProductInventoryTracking SetTracking(ProductInventoryTracking? tracking, InventoryTrackingMode mode, Guid? itemId)
    {
        if (tracking is null)
        {
            tracking = new ProductInventoryTracking { OrganizationId = Org, RestaurantId = RestaurantId, ProductId = ProductId };
            db.ProductInventoryTrackings.Add(tracking);
        }
        else
        {
            db.Entry(tracking).Property(t => t.UpdatedAtUtc).IsModified = true;
        }
        tracking.TrackingMode = mode;
        tracking.DirectInventoryItemId = itemId;
        tracking.UpdatedAtUtc = DateTime.UtcNow;
        tracking.UpdatedByUserId = Actor;
        Audit("tracking.changed", nameof(ProductInventoryTracking), ProductId, new { RestaurantId, mode, itemId });
        return tracking;
    }

    private void Retire(InventoryRecipe recipe)
    {
        recipe.Status = InventoryRecipeStatus.Inactive;
        Audit("recipe.inactivated", nameof(InventoryRecipe), recipe.InventoryRecipeId,
            new { RestaurantId, ProductId, recipe.VersionNumber });
    }

    private static object Summary(InventoryRecipe r) => new
    {
        r.InventoryRecipeId, r.ProductId, r.VersionNumber, r.Name, Status = r.Status.ToString(),
        IsActive = r.Status == InventoryRecipeStatus.Active, r.Version,
        CreatedAtUtc = DateTime.SpecifyKind(r.CreatedAtUtc, DateTimeKind.Utc), r.CreatedByUserId,
        ActivatedAtUtc = r.ActivatedAtUtc is DateTime at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : (DateTime?)null,
        r.ActivatedByUserId
    };

    internal async Task<IResult> RecipesAsync() => Results.Ok((await Recipes.AsNoTracking()
        .OrderByDescending(r => r.VersionNumber).ToListAsync(Ct)).Select(Summary));

    internal async Task<IResult> RecipeAsync(Guid recipeId)
    {
        var recipe = await Recipes.AsNoTracking().SingleOrDefaultAsync(r => r.InventoryRecipeId == recipeId, Ct);
        if (recipe is null) return Results.NotFound();
        var lines = await Lines(recipeId).AsNoTracking().OrderBy(l => l.DisplayOrder).ThenBy(l => l.InventoryRecipeLineId)
            .Select(l => new { l.InventoryRecipeLineId, l.InventoryItemId, l.UnitOfMeasureId, l.Quantity, l.DisplayOrder })
            .ToListAsync(Ct);
        return Results.Ok(new { Recipe = Summary(recipe), Lines = lines });
    }

    internal async Task<IResult> CreateDraftAsync(DraftRequest request)
    {
        var name = request.Name?.Trim();
        if (name is null or { Length: 0 or > 160 }) return Invalid("El nombre debe tener entre 1 y 160 caracteres.");
        var last = await Recipes.MaxAsync(r => (int?)r.VersionNumber, Ct) ?? 0;
        if (last == int.MaxValue) return Conflict("No quedan números de versión disponibles.");
        var draft = new InventoryRecipe
        {
            OrganizationId = Org, RestaurantId = RestaurantId, ProductId = ProductId, InventoryRecipeId = Guid.NewGuid(),
            VersionNumber = last + 1, Name = name, Status = InventoryRecipeStatus.Draft,
            CreatedAtUtc = DateTime.UtcNow, CreatedByUserId = Actor
        };
        db.InventoryRecipes.Add(draft);
        Audit("recipe.created", nameof(InventoryRecipe), draft.InventoryRecipeId,
            new { RestaurantId, ProductId, draft.VersionNumber, name });
        await db.SaveChangesAsync(Ct);
        return Results.Ok(Summary(draft));
    }

    private static IResult? CheckDraft(InventoryRecipe draft, byte[]? expected)
    {
        if (expected is not { Length: 8 }) return Invalid("Envía la versión del borrador.");
        if (!draft.Version.SequenceEqual(expected)) return Stale();
        return draft.Status == InventoryRecipeStatus.Draft ? null : Conflict("Solo se puede modificar un borrador.");
    }

    internal async Task<IResult> ReplaceLinesAsync(Guid recipeId, LinesRequest request)
    {
        var draft = await Recipes.SingleOrDefaultAsync(r => r.InventoryRecipeId == recipeId, Ct);
        if (draft is null) return Results.NotFound();
        var error = CheckDraft(draft, request.ExpectedVersion);
        if (error is not null) return error;
        var lines = request.Lines;
        if (lines is null || lines.Any(l => l is null || !ValidDecimal(l.Quantity, 6) || l.DisplayOrder < 0))
            return Invalid("Cada línea requiere cantidad positiva con hasta seis decimales y orden no negativo.");
        if (lines.DistinctBy(l => (l.InventoryItemId, l.UnitOfMeasureId)).Count() != lines.Length)
            return Conflict("No repitas el mismo artículo y unidad.");
        error = await ValidateLinesAsync(lines);
        if (error is not null) return error;

        // Updating children alone would not advance the draft's SQL Server rowversion.
        db.Entry(draft).Property(r => r.Name).IsModified = true;
        await Lines(recipeId).ExecuteDeleteAsync(Ct);
        db.InventoryRecipeLines.AddRange(lines.Select(l => new InventoryRecipeLine
        {
            OrganizationId = Org, InventoryRecipeId = recipeId, InventoryRecipeLineId = Guid.NewGuid(),
            InventoryItemId = l.InventoryItemId, UnitOfMeasureId = l.UnitOfMeasureId,
            Quantity = l.Quantity, DisplayOrder = l.DisplayOrder
        }));
        Audit("recipe.lines-replaced", nameof(InventoryRecipe), recipeId, new { RestaurantId, ProductId, lines });
        await db.SaveChangesAsync(Ct);
        return Results.Ok(Summary(draft));
    }

    private async Task<IResult?> ValidateRecipeAsync(Guid recipeId)
    {
        var lines = await Lines(recipeId).Select(l => new RecipeLineRequest(
            l.InventoryItemId, l.UnitOfMeasureId, l.Quantity, l.DisplayOrder)).ToArrayAsync(Ct);
        return lines.Length == 0 ? Conflict("La receta necesita al menos una línea.") : await ValidateLinesAsync(lines);
    }

    private async Task<IResult?> ValidateLinesAsync(RecipeLineRequest[] lines)
    {
        var ids = lines.Select(l => l.InventoryItemId).Distinct().ToArray();
        var items = await Entries<InventoryItem>().AsNoTracking().Where(i => ids.Contains(i.InventoryItemId))
            .ToDictionaryAsync(i => i.InventoryItemId, Ct);
        var units = await db.UnitsOfMeasure.AsNoTracking().ToDictionaryAsync(u => u.UnitOfMeasureId, Ct);
        var alternatives = await Entries<InventoryItemUnit>().Where(u => ids.Contains(u.InventoryItemId) && u.IsActive)
            .Select(u => new { u.InventoryItemId, u.UnitOfMeasureId }).ToHashSetAsync(Ct);
        foreach (var line in lines)
        {
            if (!items.TryGetValue(line.InventoryItemId, out var item)
                || !units.TryGetValue(line.UnitOfMeasureId, out var unit)) return Results.NotFound();
            var basis = units[item.BaseUnitOfMeasureId];
            if (item.Status != InventoryStatus.Active || basis.Status != InventoryStatus.Active ||
                unit.Status != InventoryStatus.Active || unit.Dimension != basis.Dimension ||
                (unit.UnitOfMeasureId != basis.UnitOfMeasureId &&
                 !alternatives.Contains(new { line.InventoryItemId, line.UnitOfMeasureId })))
                return Conflict("Revisa el artículo y la unidad base o conversión activa de cada línea.");
        }
        return null;
    }

    internal async Task<IResult> ActivateAsync(Guid recipeId, byte[]? expected)
    {
        var draft = await Recipes.SingleOrDefaultAsync(r => r.InventoryRecipeId == recipeId, Ct);
        if (draft is null) return Results.NotFound();
        var error = CheckDraft(draft, expected) ?? await ValidateRecipeAsync(recipeId);
        if (error is not null) return error;
        var tracking = await CurrentTrackingAsync();
        var previous = await Recipes.SingleOrDefaultAsync(r => r.Status == InventoryRecipeStatus.Active, Ct);
        if (previous is not null)
        {
            Retire(previous);
            // Free the filtered unique index inside the same serializable transaction.
            await db.SaveChangesAsync(Ct);
        }
        draft.Status = InventoryRecipeStatus.Active;
        draft.ActivatedAtUtc = DateTime.UtcNow;
        draft.ActivatedByUserId = Actor;
        SetTracking(tracking, InventoryTrackingMode.RecipeTracked, null);
        Audit("recipe.activated", nameof(InventoryRecipe), recipeId, new { RestaurantId, ProductId, draft.VersionNumber });
        await db.SaveChangesAsync(Ct);
        return Results.Ok(Summary(draft));
    }
}
