using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class InventoryPersistenceModelTests
{
    private readonly IModel _model;

    public InventoryPersistenceModelTests()
    {
        using var db = new NaacDbContextFactory().CreateDbContext([]);
        _model = db.GetService<IDesignTimeModel>().Model;
    }

    [Theory]
    [InlineData(typeof(UnitOfMeasure), "UnitOfMeasureId", 0, 4, 1)]
    [InlineData(typeof(InventoryItem), "OrganizationId,InventoryItemId", 4, 3, 1)]
    [InlineData(typeof(InventoryItemUnit), "OrganizationId,InventoryItemId,UnitOfMeasureId", 2, 1, 0)]
    [InlineData(typeof(ProductInventoryTracking), "OrganizationId,RestaurantId,ProductId", 3, 1, 0)]
    [InlineData(typeof(InventoryRecipe), "OrganizationId,RestaurantId,InventoryRecipeId", 4, 3, 2)]
    [InlineData(typeof(InventoryRecipeLine), "OrganizationId,InventoryRecipeId,InventoryRecipeLineId", 3, 2, 1)]
    [InlineData(typeof(InventoryBalance), "OrganizationId,BranchId,InventoryItemId", 2, 2, 0)]
    [InlineData(typeof(InventoryMovement), "OrganizationId,InventoryMovementId", 7, 5, 4)]
    [InlineData(typeof(InventoryTransfer), "OrganizationId,InventoryTransferId", 7, 6, 2)]
    [InlineData(typeof(InventoryTransferLine), "OrganizationId,InventoryTransferId,InventoryTransferLineId", 2, 4, 1)]
    [InlineData(typeof(InventoryTransferStatusHistory), "OrganizationId,InventoryTransferStatusHistoryId", 3, 1, 1)]
    public void PhysicalContract(Type type, string key, int references, int checks, int indexes)
    {
        var entity = _model.FindEntityType(type)!;
        Assert.Equal(type.Name, entity.GetTableName());
        Assert.Equal(key.Split(','), entity.FindPrimaryKey()!.Properties.Select(p => p.Name));
        Assert.Equal(checks, entity.GetCheckConstraints().Count());
        Assert.Equal(indexes, entity.GetIndexes().Count());
        Assert.Equal(references, entity.GetForeignKeys().Count());
        foreach (var fk in entity.GetForeignKeys())
        {
            Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
            if (fk.PrincipalEntityType.FindProperty("OrganizationId") is not null)
            {
                Assert.Equal("OrganizationId", fk.Properties[0].Name);
                Assert.Equal("OrganizationId", fk.PrincipalKey.Properties[0].Name);
            }
        }

        foreach (var p in entity.GetProperties())
        {
            var clr = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;
            if (clr == typeof(DateTime)) Assert.Equal("datetime2(3)", p.GetColumnType());
            if (clr == typeof(decimal))
            {
                Assert.Equal(p.Name == "BaseQuantityPerUnit" ? "decimal(19,9)" : "decimal(19,6)", p.GetColumnType());
                Assert.Equal(p.Name is "ReceivedBaseQuantity" or "DispatchedBaseQuantity", p.IsNullable);
            }
            if (clr.IsEnum)
            {
                Assert.Equal("tinyint", p.GetColumnType());
                var values = Enum.GetValuesAsUnderlyingType(clr);
                Assert.Equal(Enumerable.Range(1, values.Length), values.Cast<byte>().Select(x => (int)x));
            }
        }
    }

    [Fact]
    public void ConcurrencyDefaultsAndOptionalReferencesMatchTheContract()
    {
        foreach (var type in new[] { typeof(InventoryItem), typeof(ProductInventoryTracking),
                     typeof(InventoryRecipe), typeof(InventoryBalance), typeof(InventoryTransfer) })
        {
            var version = _model.FindEntityType(type)!.FindProperty("Version")!;
            Assert.True(version.IsConcurrencyToken);
            Assert.Equal("rowversion", version.GetColumnType());
            Assert.Equal(ValueGenerated.OnAddOrUpdate, version.ValueGenerated);
        }
        Assert.Equal(true, _model.FindEntityType(typeof(InventoryItemUnit))!.FindProperty("IsActive")!.GetDefaultValue());
        Assert.Equal(0m, _model.FindEntityType(typeof(InventoryBalance))!.FindProperty("OnHandBaseQuantity")!.GetDefaultValue());
        Assert.Equal(0m, _model.FindEntityType(typeof(InventoryBalance))!
            .FindProperty(nameof(InventoryBalance.ReservedBaseQuantity))!.GetDefaultValue());
        Assert.True(_model.FindEntityType(typeof(ProductInventoryTracking))!.FindProperty("DirectInventoryItemId")!.IsNullable);
        var movement = _model.FindEntityType(typeof(InventoryMovement))!;
        Assert.True(movement.FindProperty("InventoryTransferLineId")!.IsNullable);
        Assert.True(movement.FindProperty(nameof(InventoryMovement.OrderDeliveryCorrectionId))!.IsNullable);
        Assert.True(movement.FindProperty(nameof(InventoryMovement.CorrectionMovementPurpose))!.IsNullable);
        Assert.Equal("tinyint",
            movement.FindProperty(nameof(InventoryMovement.CorrectionMovementPurpose))!.GetColumnType());
        Assert.False(movement.FindProperty("IdempotencyKey")!.IsNullable);
        Assert.Equal("varchar(40)", movement.FindProperty("ReasonCode")!.GetColumnType());
        Assert.Equal("nvarchar(500)", movement.FindProperty("ReasonText")!.GetColumnType());
        var correctionIndex = Assert.Single(movement.GetIndexes(), index =>
            index.Properties.Select(property => property.Name)
                .SequenceEqual(new[] { "OrganizationId", "OrderDeliveryCorrectionId" }));
        Assert.Equal("[OrderDeliveryCorrectionId] IS NOT NULL", correctionIndex.GetFilter());
        Assert.False(correctionIndex.IsUnique);
        var correctionForeignKey = Assert.Single(movement.GetForeignKeys(), foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(OrderDeliveryCorrection));
        Assert.Equal(
            new[] { "OrganizationId", "OrderDeliveryCorrectionId" },
            correctionForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(
            new[] { "OrganizationId", "OrderDeliveryCorrectionId" },
            correctionForeignKey.PrincipalKey.Properties.Select(property => property.Name));
        var correctionCheck = Assert.Single(movement.GetCheckConstraints(), check =>
            check.Name == "CK_InventoryMovement_Correction");
        Assert.Contains("[OrderDeliveryCorrectionId] IS NULL", correctionCheck.Sql);
        Assert.Contains("[CorrectionMovementPurpose] IN (1,2)", correctionCheck.Sql);
        Assert.All(movement.GetIndexes().Where(i => i.Properties.Last().Name == "OccurredAtUtc"),
            i => Assert.True(i.IsDescending![^1]));
        var recipe = _model.FindEntityType(typeof(InventoryRecipe))!;
        Assert.Equal("[Status] = 2", Assert.Single(recipe.GetIndexes(), i => i.IsUnique && i.GetFilter() != null).GetFilter());
    }
}
