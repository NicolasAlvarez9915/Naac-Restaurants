using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Catalog;

internal sealed partial class CatalogService
{
    private static IResult PriceConflict() =>
        Conflict("El precio vigente cambió o la vigencia se solapa. Actualiza los datos antes de reintentar.");

    internal async Task<IResult> PricesAsync(Guid productId)
    {
        if (!await Publications.AnyAsync(b => b.ProductId == productId, Ct)) return Results.NotFound();
        var variants = await Entries<ProductVariant>().Where(v => v.ProductId == productId)
            .OrderBy(v => v.DisplayOrder).ThenBy(v => v.Name).ThenBy(v => v.ProductVariantId)
            .Select(v => new { v.ProductVariantId, v.Name, IsActive = v.Status == CatalogStatus.Active }).ToListAsync(Ct);
        var history = await Entries<BranchPrice>().Where(p => p.BranchId == BranchId && p.ProductId == productId)
            .OrderByDescending(p => p.ValidFromUtc).ThenBy(p => p.BranchPriceId)
            .Select(p => new { PriceId = p.BranchPriceId, p.ProductVariantId, p.Amount,
                ValidFromUtc = DateTime.SpecifyKind(p.ValidFromUtc, DateTimeKind.Utc),
                ValidToUtc = p.ValidToUtc.HasValue ? DateTime.SpecifyKind(p.ValidToUtc.Value, DateTimeKind.Utc) : (DateTime?)null })
            .ToListAsync(Ct);
        return Results.Ok(new { BranchId, productId, variants, history });
    }

    internal async Task<IResult> OptionPricesAsync(Guid productId)
    {
        if (!await Publications.AnyAsync(b => b.ProductId == productId, Ct)) return Results.NotFound();
        var options = await (
            from r in Entries<ProductModifierGroup>()
            join g in Entries<ModifierGroup>() on r.ModifierGroupId equals g.ModifierGroupId
            join o in Entries<ModifierOption>() on g.ModifierGroupId equals o.ModifierGroupId
            where r.ProductId == productId
            orderby r.DisplayOrder, g.Name, g.ModifierGroupId, o.DisplayOrder, o.Name, o.ModifierOptionId
            select new { g.ModifierGroupId, GroupName = g.Name, GroupActive = g.Status == CatalogStatus.Active,
                o.ModifierOptionId, o.Name, IsActive = o.Status == CatalogStatus.Active }
        ).ToListAsync(Ct);
        var history = await Entries<BranchModifierOptionPrice>().Where(p => p.BranchId == BranchId && p.ProductId == productId)
            .OrderByDescending(p => p.ValidFromUtc).ThenBy(p => p.BranchModifierOptionPriceId)
            .Select(p => new { PriceId = p.BranchModifierOptionPriceId, p.ModifierGroupId, p.ModifierOptionId, p.Amount,
                ValidFromUtc = DateTime.SpecifyKind(p.ValidFromUtc, DateTimeKind.Utc),
                ValidToUtc = p.ValidToUtc.HasValue ? DateTime.SpecifyKind(p.ValidToUtc.Value, DateTimeKind.Utc) : (DateTime?)null })
            .ToListAsync(Ct);
        return Results.Ok(new { BranchId, productId, options, history });
    }

    internal async Task<IResult> SetPriceAsync(Guid productId, Guid? variantId, PriceRequest request)
    {
        if (!await Publications.AnyAsync(b => b.ProductId == productId, Ct)) return Results.NotFound();
        var variants = Entries<ProductVariant>().Where(v => v.ProductId == productId);
        if (variantId.HasValue && !await variants.AnyAsync(v => v.ProductVariantId == variantId, Ct))
        {
            return Results.NotFound();
        }
        if (!variantId.HasValue && await variants.AnyAsync(v => v.Status == CatalogStatus.Active, Ct))
        {
            return Conflict("El producto tiene variantes activas. Configura el precio de cada variante.");
        }

        var prices = Entries<BranchPrice>().Where(p => p.BranchId == BranchId && p.ProductId == productId
            && p.ProductVariantId == variantId);
        var next = new BranchPrice { BranchPriceId = Guid.NewGuid(), ProductVariantId = variantId };
        return await ChangePriceAsync(productId, request, prices, next, p => p.BranchPriceId,
            "price.changed", new { variantId });
    }

    internal async Task<IResult> SetOptionPriceAsync(Guid productId, Guid groupId, Guid optionId, PriceRequest request)
    {
        if (!await Publications.AnyAsync(b => b.ProductId == productId, Ct)
            || !await Entries<ProductModifierGroup>().AnyAsync(r => r.ProductId == productId && r.ModifierGroupId == groupId, Ct)
            || !await Entries<ModifierOption>().AnyAsync(o => o.ModifierGroupId == groupId && o.ModifierOptionId == optionId, Ct))
        {
            return Results.NotFound();
        }

        var prices = Entries<BranchModifierOptionPrice>().Where(p => p.BranchId == BranchId && p.ProductId == productId
            && p.ModifierGroupId == groupId && p.ModifierOptionId == optionId);
        var next = new BranchModifierOptionPrice
        {
            BranchModifierOptionPriceId = Guid.NewGuid(), ModifierGroupId = groupId, ModifierOptionId = optionId
        };
        return await ChangePriceAsync(productId, request, prices, next, p => p.BranchModifierOptionPriceId,
            "option-price.changed", new { groupId, optionId });
    }

    private async Task<IResult> ChangePriceAsync<T>(Guid productId, PriceRequest request, IQueryable<T> prices,
        T next, Func<T, Guid> key, string action, object target) where T : class, ICatalogPrice
    {
        if (request.Amount is < 0 or > 99999999999999999.99m || decimal.Round(request.Amount, 2) != request.Amount)
        {
            return Invalid("El importe COP debe ser no negativo, con hasta 17 enteros y 2 decimales.");
        }

        var current = await prices.SingleOrDefaultAsync(p => p.ValidToUtc == null, Ct);
        var now = Now();
        var boundary = current?.ValidFromUtc ?? now;
        if (request.ExpectedPriceId != (current is null ? (Guid?)null : key(current))
            || current?.ValidFromUtc >= now || await prices.AnyAsync(p => p.ValidToUtc > boundary, Ct))
        {
            return PriceConflict();
        }

        if (current is not null)
        {
            current.ValidToUtc = now;
            // Release the filtered unique index before inserting the successor in this transaction.
            await db.SaveChangesAsync(Ct);
        }

        next.BranchId = BranchId;
        next.ProductId = productId;
        next.Amount = request.Amount;
        next.ValidFromUtc = now;
        next.ChangedByUserId = tenant.UserId;
        Add(next);
        Audit(action, typeof(T).Name, key(next), new
        {
            BranchId, productId, target, request.ExpectedPriceId, previousAmount = current?.Amount, next.Amount, now
        });
        return Results.Ok(new { PriceId = key(next), next.Amount, next.ValidFromUtc });
    }

    private async Task<IResult?> CloseBasePricesAsync(Guid productId)
    {
        var prices = await Entries<BranchPrice>().Where(p =>
            p.ProductId == productId && p.ProductVariantId == null && p.ValidToUtc == null).ToListAsync(Ct);
        var now = Now();
        foreach (var price in prices)
        {
            if (price.ValidFromUtc >= now) return PriceConflict();
            price.ValidToUtc = now;
            Audit("price.base-closed", nameof(BranchPrice), price.BranchPriceId,
                new { price.BranchId, productId, price.ValidToUtc });
        }

        return null;
    }
}
