using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Catalog;

internal sealed partial class CatalogService
{
    private IQueryable<BranchProduct> Publications => Entries<BranchProduct>().Where(b => b.BranchId == BranchId);

    internal async Task<IResult> PublicationsAsync()
    {
        var rows = await (
            from p in Entries<Product>()
            join c in Entries<Category>() on p.CategoryId equals c.CategoryId
            join publication in Publications on p.ProductId equals publication.ProductId into matches
            from b in matches.DefaultIfEmpty()
            orderby c.DisplayOrder, c.Name, c.CategoryId, p.DisplayOrder, p.Name, p.ProductId
            select new
            {
                p.ProductId, p.Name, p.CategoryId, CategoryName = c.Name,
                IsActive = p.Status == CatalogStatus.Active, CategoryActive = c.Status == CatalogStatus.Active,
                BranchProductId = (Guid?)b.BranchProductId, IsEnabled = b != null && b.IsEnabled,
                AvailabilityStatus = b == null ? null : b.AvailabilityStatus.ToString()
            }).ToListAsync(Ct);
        return Results.Ok(rows);
    }

    internal async Task<IResult> ConfigureAsync(Guid productId)
    {
        if (!await HasProductAsync(productId)) return Results.NotFound();
        if (await Publications.AnyAsync(b => b.ProductId == productId, Ct))
        {
            return Conflict("El producto ya está configurado en esta sucursal.");
        }

        var publication = Add(new BranchProduct
        {
            BranchProductId = Guid.NewGuid(), BranchId = BranchId, ProductId = productId, UpdatedAtUtc = Now()
        });
        Audit("publication.created", nameof(BranchProduct), publication.BranchProductId,
            new { BranchId, productId, publication.IsEnabled, publication.AvailabilityStatus });
        return Results.Ok(new { publication.BranchProductId, publication.IsEnabled, AvailabilityStatus = publication.AvailabilityStatus.ToString() });
    }

    internal async Task<IResult> UpdatePublicationAsync(Guid productId, PublicationRequest request)
    {
        var publication = await Publications.SingleOrDefaultAsync(b => b.ProductId == productId, Ct);
        if (publication is null) return Results.NotFound();
        if (request.AvailabilityStatus is not ("Available" or "Unavailable"))
        {
            return Invalid("La disponibilidad debe ser Available o Unavailable.");
        }

        var before = new { publication.IsEnabled, publication.AvailabilityStatus };
        publication.IsEnabled = request.IsEnabled;
        publication.AvailabilityStatus = request.AvailabilityStatus == "Available"
            ? AvailabilityStatus.Available : AvailabilityStatus.Unavailable;
        publication.UpdatedAtUtc = Now();
        Audit("publication.updated", nameof(BranchProduct), publication.BranchProductId,
            new { BranchId, productId, before, request });
        if (request.IsEnabled && !await PublicationsValidAsync([productId], BranchId)) return Incomplete();
        return Results.Ok(new { publication.BranchProductId, request.IsEnabled, request.AvailabilityStatus });
    }

    private static IResult Incomplete() =>
        Conflict("Revisa el estado del producto y la categoría, los precios vigentes y las opciones activas requeridas.");

    // Flush inside the serializable transaction so validation sees the proposed state; a 409 rolls it back.
    private async Task<bool> PublicationsValidAsync(Guid[] productIds, Guid? branch = null)
    {
        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(Ct);
        var enabled = Entries<BranchProduct>().Where(b => b.IsEnabled && productIds.Contains(b.ProductId));
        if (branch.HasValue) enabled = enabled.Where(b => b.BranchId == branch);
        return !await enabled.Except(Complete(enabled, Now())).AnyAsync(Ct);
    }

    private IQueryable<BranchProduct> Complete(IQueryable<BranchProduct> publications, DateTime now)
    {
        var products = Entries<Product>().Where(p => p.Status == CatalogStatus.Active);
        var categories = Entries<Category>().Where(c => c.Status == CatalogStatus.Active);
        var variants = Entries<ProductVariant>().Where(v => v.Status == CatalogStatus.Active);
        var groups = Entries<ModifierGroup>().Where(g => g.Status == CatalogStatus.Active);
        var options = Entries<ModifierOption>().Where(o => o.Status == CatalogStatus.Active);
        var rules = Entries<ProductModifierGroup>().Where(r => groups.Any(g => g.ModifierGroupId == r.ModifierGroupId));
        var prices = Entries<BranchPrice>().Where(p => p.ValidToUtc == null && p.ValidFromUtc <= now);
        var extras = Entries<BranchModifierOptionPrice>().Where(p => p.ValidToUtc == null && p.ValidFromUtc <= now);

        return publications.Where(b =>
            products.Any(p => p.ProductId == b.ProductId && categories.Any(c => c.CategoryId == p.CategoryId))
            && (variants.Any(v => v.ProductId == b.ProductId)
                ? !prices.Any(p => p.BranchId == b.BranchId && p.ProductId == b.ProductId && p.ProductVariantId == null)
                    && !variants.Any(v => v.ProductId == b.ProductId && !prices.Any(p =>
                        p.BranchId == b.BranchId && p.ProductId == b.ProductId && p.ProductVariantId == v.ProductVariantId))
                : prices.Any(p => p.BranchId == b.BranchId && p.ProductId == b.ProductId && p.ProductVariantId == null))
            && !rules.Any(r => r.ProductId == b.ProductId &&
                (options.Count(o => o.ModifierGroupId == r.ModifierGroupId) < r.MinimumSelections
                 || options.Any(o => o.ModifierGroupId == r.ModifierGroupId && !extras.Any(e =>
                     e.BranchId == b.BranchId && e.ProductId == b.ProductId && e.ModifierOptionId == o.ModifierOptionId)))));
    }

    internal async Task<IResult> SaleAsync()
    {
        var now = Now();
        var visible = Complete(Publications.Where(b =>
            b.IsEnabled && b.AvailabilityStatus == AvailabilityStatus.Available), now);
        var products = await (
            from b in visible
            join p in Entries<Product>() on b.ProductId equals p.ProductId
            join c in Entries<Category>() on p.CategoryId equals c.CategoryId
            orderby c.DisplayOrder, c.Name, c.CategoryId, p.DisplayOrder, p.Name, p.ProductId
            select new
            {
                p.CategoryId, CategoryName = c.Name, CategoryDescription = c.Description, CategoryOrder = c.DisplayOrder,
                p.ProductId, p.Name, p.Description, p.DisplayOrder
            }).ToListAsync(Ct);
        var ids = products.Select(p => p.ProductId).ToArray();
        var prices = await Entries<BranchPrice>().Where(p => p.BranchId == BranchId && ids.Contains(p.ProductId)
                && p.ValidToUtc == null && p.ValidFromUtc <= now)
            .Select(p => new { p.ProductId, p.ProductVariantId, p.Amount })
            .ToDictionaryAsync(p => (p.ProductId, p.ProductVariantId), p => p.Amount, Ct);
        var variants = await Entries<ProductVariant>().Where(v => ids.Contains(v.ProductId) && v.Status == CatalogStatus.Active)
            .OrderBy(v => v.DisplayOrder).ThenBy(v => v.Name).ThenBy(v => v.ProductVariantId)
            .Select(v => new { v.ProductId, v.ProductVariantId, v.Name, v.DisplayOrder }).ToListAsync(Ct);
        var rules = await (
            from r in Entries<ProductModifierGroup>()
            join g in Entries<ModifierGroup>() on r.ModifierGroupId equals g.ModifierGroupId
            where ids.Contains(r.ProductId) && g.Status == CatalogStatus.Active
            orderby r.DisplayOrder, g.Name, g.ModifierGroupId
            select new { r.ProductId, r.ModifierGroupId, g.Name, g.Description, r.DisplayOrder, r.MinimumSelections, r.MaximumSelections }
        ).ToListAsync(Ct);
        var options = await (
            from price in Entries<BranchModifierOptionPrice>()
            join o in Entries<ModifierOption>() on price.ModifierOptionId equals o.ModifierOptionId
            where price.BranchId == BranchId && ids.Contains(price.ProductId) && price.ValidToUtc == null
                && price.ValidFromUtc <= now && o.Status == CatalogStatus.Active
            orderby o.DisplayOrder, o.Name, o.ModifierOptionId
            select new { price.ProductId, o.ModifierGroupId, o.ModifierOptionId, o.Name, o.DisplayOrder, price.Amount }
        ).ToListAsync(Ct);

        var byProduct = variants.ToLookup(v => v.ProductId);
        var groups = rules.ToLookup(r => r.ProductId);
        var byGroup = options.ToLookup(o => (o.ProductId, o.ModifierGroupId));
        var categories = products.GroupBy(p => new { p.CategoryId, p.CategoryName, p.CategoryDescription, p.CategoryOrder })
            .Select(c => new
            {
                c.Key.CategoryId, Name = c.Key.CategoryName, Description = c.Key.CategoryDescription, DisplayOrder = c.Key.CategoryOrder,
                Products = c.Select(p => new
                {
                    p.ProductId, p.Name, p.Description, p.DisplayOrder,
                    BaseAmount = prices.TryGetValue((p.ProductId, null), out var amount) ? amount : (decimal?)null,
                    Variants = byProduct[p.ProductId].Select(v => new
                    {
                        v.ProductVariantId, v.Name, v.DisplayOrder, Amount = prices[(p.ProductId, v.ProductVariantId)]
                    }),
                    ModifierGroups = groups[p.ProductId].Select(g => new
                    {
                        g.ModifierGroupId, g.Name, g.Description, g.DisplayOrder, g.MinimumSelections, g.MaximumSelections,
                        Options = byGroup[(p.ProductId, g.ModifierGroupId)].Select(o =>
                            new { o.ModifierOptionId, o.Name, o.DisplayOrder, o.Amount })
                    })
                })
            });
        return Results.Ok(new { BranchId, Currency = "COP", Categories = categories });
    }
}
