using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Catalog;

internal sealed partial class CatalogService
{
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool SetFields(INamedCatalogEntry entry, string? name, int order, bool active, int limit)
    {
        var trimmed = Clean(name);
        if (trimmed is null || trimmed.Length > limit || order < 0) return false;
        entry.Name = trimmed;
        entry.DisplayOrder = order;
        entry.Status = active ? CatalogStatus.Active : CatalogStatus.Inactive;
        entry.UpdatedAtUtc = Now();
        return true;
    }

    private static IResult InvalidFields() =>
        Invalid("Revisa el nombre, la longitud de la descripción y el orden no negativo.");

    internal async Task<IResult> CategoriesAsync() => Results.Ok(await Entries<Category>()
        .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Name).ThenBy(c => c.CategoryId)
        .Select(c => new { c.CategoryId, c.Name, c.Description, c.DisplayOrder, IsActive = c.Status == CatalogStatus.Active })
        .ToListAsync(Ct));

    internal async Task<IResult> SaveCategoryAsync(Guid? id, DefinitionRequest request)
    {
        var category = id is null ? Add(new Category { CategoryId = Guid.NewGuid() })
            : await Entries<Category>().SingleOrDefaultAsync(c => c.CategoryId == id, Ct);
        if (category is null) return Results.NotFound();
        category.Description = Clean(request.Description);
        if (category.Description?.Length > 300 ||
            !SetFields(category, request.Name, request.DisplayOrder, request.IsActive, 120)) return InvalidFields();
        if (!request.IsActive && await Entries<Product>().AnyAsync(p =>
            p.CategoryId == category.CategoryId && p.Status == CatalogStatus.Active, Ct))
        {
            return Conflict("Desactiva primero los productos activos de la categoría.");
        }

        Audit(id is null ? "category.created" : "category.updated", nameof(Category), category.CategoryId,
            new { category.Name, category.DisplayOrder, request.IsActive });
        return Results.Ok(new { category.CategoryId });
    }

    internal async Task<IResult> ProductsAsync(Guid? categoryId, bool? isActive)
    {
        var products = Entries<Product>();
        if (categoryId.HasValue)
        {
            if (!await Entries<Category>().AnyAsync(c => c.CategoryId == categoryId, Ct)) return Results.NotFound();
            products = products.Where(p => p.CategoryId == categoryId);
        }

        if (isActive.HasValue)
        {
            var status = isActive.Value ? CatalogStatus.Active : CatalogStatus.Inactive;
            products = products.Where(p => p.Status == status);
        }

        return Results.Ok(await products.OrderBy(p => p.DisplayOrder).ThenBy(p => p.Name).ThenBy(p => p.ProductId)
            .Select(p => new { p.ProductId, p.CategoryId, p.Name, p.Description, p.DisplayOrder, IsActive = p.Status == CatalogStatus.Active })
            .ToListAsync(Ct));
    }

    internal async Task<IResult> SaveProductAsync(Guid? id, ProductRequest request)
    {
        var product = id is null ? Add(new Product { ProductId = Guid.NewGuid() })
            : await Entries<Product>().SingleOrDefaultAsync(p => p.ProductId == id, Ct);
        if (product is null) return Results.NotFound();
        var category = await Entries<Category>().SingleOrDefaultAsync(c => c.CategoryId == request.CategoryId, Ct);
        if (category is null) return Results.NotFound();
        if ((id is null || request.IsActive || product.CategoryId != request.CategoryId)
            && category.Status != CatalogStatus.Active) return Conflict("Selecciona una categoría activa.");

        product.CategoryId = category.CategoryId;
        product.Description = Clean(request.Description);
        if (product.Description?.Length > 1000 ||
            !SetFields(product, request.Name, request.DisplayOrder, request.IsActive, 160)) return InvalidFields();
        Audit(id is null ? "product.created" : "product.updated", nameof(Product), product.ProductId,
            new { product.CategoryId, product.Name, product.DisplayOrder, request.IsActive });
        if (id.HasValue && request.IsActive && !await PublicationsValidAsync([product.ProductId]))
        {
            return Incomplete();
        }

        return Results.Ok(new { product.ProductId });
    }

    private Task<bool> HasProductAsync(Guid id) => Entries<Product>().AnyAsync(p => p.ProductId == id, Ct);

    internal async Task<IResult> VariantsAsync(Guid productId)
    {
        if (!await HasProductAsync(productId)) return Results.NotFound();
        return Results.Ok(await Entries<ProductVariant>().Where(v => v.ProductId == productId)
            .OrderBy(v => v.DisplayOrder).ThenBy(v => v.Name).ThenBy(v => v.ProductVariantId)
            .Select(v => new { v.ProductVariantId, v.ProductId, v.Name, v.DisplayOrder, IsActive = v.Status == CatalogStatus.Active })
            .ToListAsync(Ct));
    }

    internal async Task<IResult> SaveVariantAsync(Guid productId, Guid? id, ItemRequest request)
    {
        if (!await HasProductAsync(productId)) return Results.NotFound();
        var variant = id is null ? Add(new ProductVariant { ProductVariantId = Guid.NewGuid(), ProductId = productId })
            : await Entries<ProductVariant>().SingleOrDefaultAsync(v => v.ProductId == productId && v.ProductVariantId == id, Ct);
        if (variant is null) return Results.NotFound();
        var wasActive = variant.Status == CatalogStatus.Active;
        if (!SetFields(variant, request.Name, request.DisplayOrder, request.IsActive, 100)) return InvalidFields();
        if (request.IsActive && !wasActive && !await Entries<ProductVariant>()
            .AnyAsync(v => v.ProductId == productId && v.Status == CatalogStatus.Active, Ct))
        {
            var conflict = await CloseBasePricesAsync(productId);
            if (conflict is not null) return conflict;
        }

        Audit(id is null ? "variant.created" : "variant.updated", nameof(ProductVariant), variant.ProductVariantId,
            new { productId, variant.Name, variant.DisplayOrder, request.IsActive });
        if (wasActive != request.IsActive && !await PublicationsValidAsync([productId])) return Incomplete();
        return Results.Ok(new { variant.ProductVariantId });
    }

    internal async Task<IResult> GroupsAsync() => Results.Ok(await Entries<ModifierGroup>()
        .OrderBy(g => g.DisplayOrder).ThenBy(g => g.Name).ThenBy(g => g.ModifierGroupId)
        .Select(g => new { g.ModifierGroupId, g.Name, g.Description, g.DisplayOrder, IsActive = g.Status == CatalogStatus.Active })
        .ToListAsync(Ct));

    internal async Task<IResult> SaveGroupAsync(Guid? id, DefinitionRequest request)
    {
        var group = id is null ? Add(new ModifierGroup { ModifierGroupId = Guid.NewGuid(), CreatedAtUtc = Now() })
            : await Entries<ModifierGroup>().SingleOrDefaultAsync(g => g.ModifierGroupId == id, Ct);
        if (group is null) return Results.NotFound();
        group.Description = Clean(request.Description);
        if (group.Description?.Length > 300 ||
            !SetFields(group, request.Name, request.DisplayOrder, request.IsActive, 120)) return InvalidFields();
        Audit(id is null ? "group.created" : "group.updated", nameof(ModifierGroup), group.ModifierGroupId,
            new { group.Name, group.DisplayOrder, request.IsActive });
        if (id.HasValue && request.IsActive && !await GroupValidAsync(group.ModifierGroupId)) return Incomplete();
        return Results.Ok(new { group.ModifierGroupId });
    }

    private Task<bool> HasGroupAsync(Guid id) => Entries<ModifierGroup>().AnyAsync(g => g.ModifierGroupId == id, Ct);

    internal async Task<IResult> OptionsAsync(Guid groupId)
    {
        if (!await HasGroupAsync(groupId)) return Results.NotFound();
        return Results.Ok(await Entries<ModifierOption>().Where(o => o.ModifierGroupId == groupId)
            .OrderBy(o => o.DisplayOrder).ThenBy(o => o.Name).ThenBy(o => o.ModifierOptionId)
            .Select(o => new { o.ModifierOptionId, o.ModifierGroupId, o.Name, o.DisplayOrder, IsActive = o.Status == CatalogStatus.Active })
            .ToListAsync(Ct));
    }

    internal async Task<IResult> SaveOptionAsync(Guid groupId, Guid? id, ItemRequest request)
    {
        if (!await HasGroupAsync(groupId)) return Results.NotFound();
        var option = id is null ? Add(new ModifierOption
        {
            ModifierOptionId = Guid.NewGuid(), ModifierGroupId = groupId, CreatedAtUtc = Now()
        }) : await Entries<ModifierOption>().SingleOrDefaultAsync(o =>
            o.ModifierGroupId == groupId && o.ModifierOptionId == id, Ct);
        if (option is null) return Results.NotFound();
        if (!SetFields(option, request.Name, request.DisplayOrder, request.IsActive, 120)) return InvalidFields();
        Audit(id is null ? "option.created" : "option.updated", nameof(ModifierOption), option.ModifierOptionId,
            new { groupId, option.Name, option.DisplayOrder, request.IsActive });
        if (!await GroupValidAsync(groupId)) return Incomplete();
        return Results.Ok(new { option.ModifierOptionId });
    }

    private async Task<bool> GroupValidAsync(Guid groupId)
    {
        await db.SaveChangesAsync(Ct);
        var rules = await Entries<ProductModifierGroup>().Where(r => r.ModifierGroupId == groupId).ToListAsync(Ct);
        if (rules.Count == 0) return true;
        var count = await Entries<ModifierOption>().CountAsync(o =>
            o.ModifierGroupId == groupId && o.Status == CatalogStatus.Active, Ct);
        return rules.All(r => r.MinimumSelections <= count)
            && await PublicationsValidAsync(rules.Select(r => r.ProductId).ToArray());
    }

    internal async Task<IResult> RulesAsync(Guid productId)
    {
        if (!await HasProductAsync(productId)) return Results.NotFound();
        return Results.Ok(await Entries<ProductModifierGroup>().Where(r => r.ProductId == productId)
            .OrderBy(r => r.DisplayOrder).ThenBy(r => r.ModifierGroupId)
            .Select(r => new { r.ProductId, r.ModifierGroupId, r.MinimumSelections, r.MaximumSelections, r.DisplayOrder })
            .ToListAsync(Ct));
    }

    internal async Task<IResult> SaveRuleAsync(Guid productId, Guid groupId, RuleRequest request)
    {
        if (!await HasProductAsync(productId) || !await HasGroupAsync(groupId)) return Results.NotFound();
        if (request.MinimumSelections < 0 || request.MaximumSelections is < 1 or > 100
            || request.MinimumSelections > request.MaximumSelections || request.DisplayOrder < 0)
        {
            return Invalid("Revisa el orden y los límites de selección: mínimo 0, máximo entre 1 y 100.");
        }

        if (await Entries<ModifierOption>().CountAsync(o =>
            o.ModifierGroupId == groupId && o.Status == CatalogStatus.Active, Ct) < request.MinimumSelections)
        {
            return Conflict("No hay suficientes opciones activas para cubrir el mínimo.");
        }

        var rule = await Entries<ProductModifierGroup>().SingleOrDefaultAsync(r =>
            r.ProductId == productId && r.ModifierGroupId == groupId, Ct)
            ?? Add(new ProductModifierGroup { ProductId = productId, ModifierGroupId = groupId });
        rule.MinimumSelections = request.MinimumSelections;
        rule.MaximumSelections = request.MaximumSelections;
        rule.DisplayOrder = request.DisplayOrder;
        Audit("rule.saved", nameof(ProductModifierGroup), productId, new { groupId, request });
        if (!await PublicationsValidAsync([productId])) return Incomplete();
        return Results.Ok(new { rule.ProductId, rule.ModifierGroupId });
    }
}
