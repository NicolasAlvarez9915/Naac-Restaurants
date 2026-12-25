using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;

namespace Naac.Api.Inventory;

internal sealed partial class InventoryService
{
    internal async Task<IResult> ContextAsync(HttpContext http, Guid organizationId)
    {
        if (tenant.OrganizationId != organizationId || tenant.UserId is null) return Results.Forbid();
        Ct = http.RequestAborted;
        var grants = await resolver.GetEffectivePermissionsAsync(http.User, Org, Ct);
        if (grants is null) return Results.Forbid();

        bool HasOrganizationGrant(string key) => grants.Any(g => g.PermissionKey == key &&
            g.ScopeType == nameof(MembershipRoleScopeType.Organization) && g.ResourceId == Org);

        var canReadItems = HasOrganizationGrant("inventory.read");
        var canManageItems = HasOrganizationGrant("inventory.record_movement");
        var allRestaurants = HasOrganizationGrant("recipes.manage");
        var restaurantIds = grants.Where(g => g.PermissionKey == "recipes.manage" &&
                g.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
            .Select(g => g.ResourceId).ToArray();
        var allReadBranches = HasOrganizationGrant("inventory.read");
        var allRecordBranches = HasOrganizationGrant("inventory.record_movement");
        var readRestaurantIds = grants.Where(g => g.PermissionKey == "inventory.read" &&
                g.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
            .Select(g => g.ResourceId).ToArray();
        var readBranchIds = grants.Where(g => g.PermissionKey == "inventory.read" &&
                g.ScopeType == nameof(MembershipRoleScopeType.Branch))
            .Select(g => g.ResourceId).ToArray();
        var recordRestaurantIds = grants.Where(g => g.PermissionKey == "inventory.record_movement" &&
                g.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
            .Select(g => g.ResourceId).ToArray();
        var recordBranchIds = grants.Where(g => g.PermissionKey == "inventory.record_movement" &&
                g.ScopeType == nameof(MembershipRoleScopeType.Branch))
            .Select(g => g.ResourceId).ToArray();
        var allAdjustCounts = HasOrganizationGrant("inventory.adjust");
        var adjustRestaurantIds = grants.Where(g => g.PermissionKey == "inventory.adjust" &&
                g.ScopeType == nameof(MembershipRoleScopeType.Restaurant))
            .Select(g => g.ResourceId).ToArray();
        var adjustBranchIds = grants.Where(g => g.PermissionKey == "inventory.adjust" &&
                g.ScopeType == nameof(MembershipRoleScopeType.Branch))
            .Select(g => g.ResourceId).ToArray();
        var hasBranchInventoryGrant = allReadBranches || allRecordBranches ||
            readRestaurantIds.Length > 0 || readBranchIds.Length > 0 ||
            recordRestaurantIds.Length > 0 || recordBranchIds.Length > 0;

        var restaurants = allRestaurants || restaurantIds.Length > 0
            ? await db.Restaurants.AsNoTracking()
                .Where(r => r.OrganizationId == Org && r.Status == RestaurantStatus.Active &&
                    (allRestaurants || restaurantIds.Contains(r.RestaurantId)))
                .OrderBy(r => r.Name).ThenBy(r => r.RestaurantId)
                .Select(r => new
                {
                    r.RestaurantId, r.Name, CanManageRecipes = true,
                    Products = db.Products.AsNoTracking()
                        .Where(p => p.OrganizationId == Org && p.RestaurantId == r.RestaurantId)
                        .OrderBy(p => p.Name).ThenBy(p => p.ProductId)
                        .Select(p => new { p.ProductId, p.Name, IsActive = p.Status == CatalogStatus.Active })
                        .ToList()
                }).ToListAsync(Ct)
            : [];
        if (!canReadItems && !canManageItems && !allRestaurants && restaurants.Count == 0 &&
            !hasBranchInventoryGrant)
            return Results.Forbid();

        var recordableItems = hasBranchInventoryGrant &&
            (allRecordBranches || recordRestaurantIds.Length > 0 || recordBranchIds.Length > 0)
                ? await RecordableItemsAsync()
                : [];
        var branchRows = hasBranchInventoryGrant
            ? await (
                from branch in db.Branches.AsNoTracking()
                join restaurant in db.Restaurants.AsNoTracking()
                    on new { branch.OrganizationId, branch.RestaurantId }
                    equals new { restaurant.OrganizationId, restaurant.RestaurantId }
                where branch.OrganizationId == Org && restaurant.OrganizationId == Org &&
                    branch.Status == BranchStatus.Active && restaurant.Status == RestaurantStatus.Active &&
                    (allReadBranches || readRestaurantIds.Contains(branch.RestaurantId) ||
                        readBranchIds.Contains(branch.BranchId) || allRecordBranches ||
                        recordRestaurantIds.Contains(branch.RestaurantId) || recordBranchIds.Contains(branch.BranchId))
                orderby branch.Name, branch.BranchId
                select new
                {
                    BranchId = branch.BranchId, BranchName = branch.Name,
                    RestaurantId = restaurant.RestaurantId, RestaurantName = restaurant.Name,
                    CanReadInventory = allReadBranches || readRestaurantIds.Contains(branch.RestaurantId) ||
                        readBranchIds.Contains(branch.BranchId),
                    CanRecordMovements = allRecordBranches || recordRestaurantIds.Contains(branch.RestaurantId) ||
                        recordBranchIds.Contains(branch.BranchId),
                    CanCorrectCounts = (allRecordBranches || recordRestaurantIds.Contains(branch.RestaurantId) ||
                        recordBranchIds.Contains(branch.BranchId)) &&
                        (allAdjustCounts || adjustRestaurantIds.Contains(branch.RestaurantId) ||
                            adjustBranchIds.Contains(branch.BranchId))
                }).ToListAsync(Ct)
            : [];
        var branches = branchRows.Select(branch => new
        {
            branch.BranchId, branch.BranchName, branch.RestaurantId, branch.RestaurantName,
            branch.CanReadInventory, branch.CanRecordMovements, branch.CanCorrectCounts,
            RecordableItems = branch.CanRecordMovements ? recordableItems : Array.Empty<object>()
        }).ToArray();
        var units = canManageItems
            ? await db.UnitsOfMeasure.AsNoTracking().Where(u => u.Status == InventoryStatus.Active)
                .OrderBy(u => u.Code)
                .Select(u => new { u.UnitOfMeasureId, u.Code, u.Name, u.Symbol, Dimension = u.Dimension.ToString() })
                .ToListAsync(Ct)
            : [];
        var recipeItems = restaurants.Count > 0 ? await RecipeItemsAsync() : [];
        return Results.Ok(new
        {
            canReadItems, canManageItems, Items = canReadItems ? await LoadItemsAsync() : [],
            units,
            branches,
            Restaurants = restaurants.Select(r => new
            {
                r.RestaurantId, r.Name, r.CanManageRecipes, r.Products, recipeItems
            })
        });
    }

    private sealed record RecipeUnit(Guid UnitOfMeasureId, string Code, string Name, string Symbol,
        string Dimension, decimal BaseQuantityPerUnit);

    private async Task<object[]> RecipeItemsAsync()
    {
        var activeUnits = db.UnitsOfMeasure.AsNoTracking().Where(u => u.Status == InventoryStatus.Active);
        var conversions = Entries<InventoryItemUnit>().AsNoTracking().Where(c => c.IsActive);
        var rows = await (
            from item in Entries<InventoryItem>().AsNoTracking()
            join basis in activeUnits on item.BaseUnitOfMeasureId equals basis.UnitOfMeasureId
            where item.Status == InventoryStatus.Active
            orderby item.Name, item.InventoryItemId
            select new
            {
                item.InventoryItemId, item.Name, ItemKind = item.ItemKind.ToString(),
                BaseUnit = new
                {
                    basis.UnitOfMeasureId, basis.Code, basis.Name, basis.Symbol, Dimension = basis.Dimension.ToString()
                },
                CanUseForDirectStock = item.ItemKind == InventoryItemKind.FinishedGood && basis.Dimension == UnitDimension.Count,
                Alternatives = (
                    from conversion in conversions
                    join unit in activeUnits on conversion.UnitOfMeasureId equals unit.UnitOfMeasureId
                    where conversion.InventoryItemId == item.InventoryItemId &&
                        unit.Dimension == basis.Dimension && unit.UnitOfMeasureId != basis.UnitOfMeasureId
                    orderby unit.Code
                    select new RecipeUnit(unit.UnitOfMeasureId, unit.Code, unit.Name, unit.Symbol,
                        unit.Dimension.ToString(), conversion.BaseQuantityPerUnit)
                ).ToList()
            }).ToListAsync(Ct);

        return rows.Select(row => new
        {
            row.InventoryItemId, row.Name, row.ItemKind, row.BaseUnit, row.CanUseForDirectStock,
            Units = row.Alternatives.Prepend(new RecipeUnit(row.BaseUnit.UnitOfMeasureId, row.BaseUnit.Code,
                row.BaseUnit.Name, row.BaseUnit.Symbol, row.BaseUnit.Dimension, 1m)).ToArray()
        }).ToArray();
    }

    private async Task<object[]> RecordableItemsAsync()
    {
        var activeUnits = db.UnitsOfMeasure.AsNoTracking().Where(u => u.Status == InventoryStatus.Active);
        var conversions = Entries<InventoryItemUnit>().AsNoTracking().Where(c => c.IsActive);
        var rows = await (
            from item in Entries<InventoryItem>().AsNoTracking()
            join basis in activeUnits on item.BaseUnitOfMeasureId equals basis.UnitOfMeasureId
            where item.Status == InventoryStatus.Active
            orderby item.Name, item.InventoryItemId
            select new
            {
                item.InventoryItemId, item.Name, ItemKind = item.ItemKind.ToString(),
                BaseUnit = new
                {
                    basis.UnitOfMeasureId, basis.Code, basis.Name, basis.Symbol, Dimension = basis.Dimension.ToString()
                },
                Units = (
                    from conversion in conversions
                    join unit in activeUnits on conversion.UnitOfMeasureId equals unit.UnitOfMeasureId
                    where conversion.InventoryItemId == item.InventoryItemId &&
                        unit.Dimension == basis.Dimension && unit.UnitOfMeasureId != basis.UnitOfMeasureId
                    orderby unit.Code
                    select new RecipeUnit(unit.UnitOfMeasureId, unit.Code, unit.Name, unit.Symbol,
                        unit.Dimension.ToString(), conversion.BaseQuantityPerUnit)
                ).ToList()
            }).ToListAsync(Ct);

        return rows.Select(row => new
        {
            row.InventoryItemId, row.Name, row.ItemKind, row.BaseUnit,
            Units = row.Units.Prepend(new RecipeUnit(row.BaseUnit.UnitOfMeasureId, row.BaseUnit.Code,
                row.BaseUnit.Name, row.BaseUnit.Symbol, row.BaseUnit.Dimension, 1m)).ToArray()
        }).ToArray();
    }
}
