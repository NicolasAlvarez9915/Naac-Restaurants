using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class CatalogPersistenceModelTests
{
    private readonly IModel _model;

    public CatalogPersistenceModelTests()
    {
        using var db = new NaacDbContextFactory().CreateDbContext([]);
        _model = db.GetService<IDesignTimeModel>().Model;
    }

    [Theory]
    [InlineData(typeof(Category), 120, 300, "RestaurantId")]
    [InlineData(typeof(Product), 160, 1000, null)]
    [InlineData(typeof(ProductVariant), 100, 0, "ProductId")]
    [InlineData(typeof(ModifierGroup), 120, 300, "RestaurantId")]
    [InlineData(typeof(ModifierOption), 120, 0, "ModifierGroupId")]
    public void NamedEntriesMatchPhysicalSchema(Type type, int length, int descriptionLength, string? uniqueParent)
    {
        var entity = _model.FindEntityType(type)!;
        Column(entity, "Name", $"nvarchar({length})");
        if (descriptionLength == 0)
        {
            Assert.Null(entity.FindProperty("Description"));
        }
        else
        {
            Column(entity, "Description", $"nvarchar({descriptionLength})", nullable: true);
        }

        Assert.Equal(0, Column(entity, "DisplayOrder", "int").GetDefaultValue());
        var status = Column(entity, "Status", "tinyint");
        if (type == typeof(ProductVariant))
        {
            Assert.False(status.TryGetDefaultValue(out _));
        }
        else
        {
            Assert.Equal(CatalogStatus.Active, status.GetDefaultValue());
        }

        Check(entity, "Status", "[Status] IN (1, 2)");
        var hasUtcDefault = type == typeof(Category) || type == typeof(Product) || type == typeof(ProductVariant);
        if (hasUtcDefault)
        {
            Check(entity, "DisplayOrder", "[DisplayOrder] >= 0");
        }

        foreach (var name in new[] { "CreatedAtUtc", "UpdatedAtUtc" })
        {
            Assert.Equal(hasUtcDefault ? "SYSUTCDATETIME()" : null,
                Column(entity, name, "datetime2(3)").GetDefaultValueSql());
        }

        var index = Assert.Single(entity.GetIndexes());
        Assert.Equal(uniqueParent is not null, index.IsUnique);
        Assert.Equal(uniqueParent is null
                ? ["OrganizationId", "RestaurantId", "CategoryId", "Status", "DisplayOrder"]
                : new[] { uniqueParent, "Name" },
            index.Properties.Select(p => p.Name));
    }

    [Theory]
    [InlineData(typeof(Category), "OrganizationId,RestaurantId,CategoryId", "Restaurant")]
    [InlineData(typeof(Product), "OrganizationId,RestaurantId,ProductId", "Category")]
    [InlineData(typeof(ProductVariant), "OrganizationId,RestaurantId,ProductId,ProductVariantId", "Product")]
    [InlineData(typeof(ModifierGroup), "OrganizationId,RestaurantId,ModifierGroupId", "Restaurant")]
    [InlineData(typeof(ModifierOption), "OrganizationId,RestaurantId,ModifierGroupId,ModifierOptionId", "ModifierGroup")]
    [InlineData(typeof(ProductModifierGroup), "OrganizationId,RestaurantId,ProductId,ModifierGroupId", "Product,ModifierGroup")]
    [InlineData(typeof(BranchProduct), "OrganizationId,RestaurantId,BranchId,ProductId", "Branch,Product")]
    [InlineData(typeof(BranchPrice), null, "BranchProduct,ProductVariant,AspNetUsers")]
    [InlineData(typeof(BranchModifierOptionPrice), null, "BranchProduct,ProductModifierGroup,ModifierOption,AspNetUsers")]
    public void TenantKeysAndRelationshipsAreExact(Type type, string? alternate, string parents)
    {
        var entity = _model.FindEntityType(type)!;
        Assert.Equal(type.Name, entity.GetTableName());
        var pk = entity.FindPrimaryKey()!;
        Assert.Equal($"PK_{type.Name}", pk.GetName());
        if (type == typeof(ProductModifierGroup))
        {
            Assert.Equal(["ProductId", "ModifierGroupId"], pk.Properties.Select(p => p.Name));
        }
        else
        {
            Assert.Equal(type.Name + "Id", Assert.Single(pk.Properties).Name);
            Assert.Equal("NEWSEQUENTIALID()", pk.Properties[0].GetDefaultValueSql());
        }

        var alternateKeys = entity.GetKeys().Where(k => !k.IsPrimaryKey());
        if (alternate is null)
        {
            Assert.Empty(alternateKeys);
        }
        else
        {
            var key = Assert.Single(alternateKeys);
            Assert.Equal(alternate.Split(','), key.Properties.Select(p => p.Name));
            Assert.StartsWith($"UQ_{type.Name}_", key.GetName());
        }

        foreach (var property in entity.GetProperties().Where(p => p.Name.EndsWith("Id")))
        {
            var optional = property.Name == "ChangedByUserId"
                || (type == typeof(BranchPrice) && property.Name == "ProductVariantId");
            Column(entity, property.Name, "uniqueidentifier", optional);
        }

        var relations = entity.GetForeignKeys().ToArray();
        Assert.Equal(parents.Split(',').Order(), relations.Select(f => f.PrincipalEntityType.GetTableName()).Order());
        foreach (var fk in relations)
        {
            var parent = fk.PrincipalEntityType.GetTableName();
            Assert.Equal(DeleteBehavior.NoAction, fk.DeleteBehavior);
            if (parent == "AspNetUsers")
            {
                Assert.Equal($"FK_{type.Name}_AspNetUsers_ChangedByUserId", fk.GetConstraintName());
                Assert.Equal("ChangedByUserId", Assert.Single(fk.Properties).Name);
                Assert.Equal("Id", Assert.Single(fk.PrincipalKey.Properties).Name);
                Assert.False(fk.IsRequired);
                continue;
            }

            Assert.Equal($"FK_{type.Name}_{parent}", fk.GetConstraintName());
            Assert.Equal(fk.Properties.Select(p => p.Name), fk.PrincipalKey.Properties.Select(p => p.Name));
            Assert.Equal(["OrganizationId", "RestaurantId"], fk.Properties.Take(2).Select(p => p.Name));
            Assert.Equal(parent != "ProductVariant", fk.IsRequired);
            if (parent == "Branch")
            {
                Assert.Equal("UQ_Branch_Organization_Restaurant_Branch", fk.PrincipalKey.GetName());
                Assert.Equal(["OrganizationId", "RestaurantId", "BranchId"], fk.Properties.Select(p => p.Name));
            }
        }
    }

    [Fact]
    public void SelectionAndPublicationDefaultsAndChecksMatchSchema()
    {
        var link = _model.FindEntityType(typeof(ProductModifierGroup))!;
        Assert.Equal((short)0, Column(link, "MinimumSelections", "smallint").GetDefaultValue());
        Assert.Equal((short)1, Column(link, "MaximumSelections", "smallint").GetDefaultValue());
        Assert.Equal(0, Column(link, "DisplayOrder", "int").GetDefaultValue());
        Check(link, "MinimumSelections", "[MinimumSelections] >= 0");
        Check(link, "MaximumSelections", "[MaximumSelections] BETWEEN 1 AND 100");
        Check(link, "SelectionRange", "[MinimumSelections] <= [MaximumSelections]");
        Assert.Empty(link.GetIndexes());
        var publication = _model.FindEntityType(typeof(BranchProduct))!;
        Assert.Equal(false, Column(publication, "IsEnabled", "bit").GetDefaultValue());
        Assert.Equal(AvailabilityStatus.Available, Column(publication, "AvailabilityStatus", "tinyint").GetDefaultValue());
        Assert.Null(Column(publication, "UpdatedAtUtc", "datetime2(3)").GetDefaultValueSql());
        Check(publication, "AvailabilityStatus", "[AvailabilityStatus] IN (1, 2)");
        var unique = Assert.Single(publication.GetIndexes());
        Assert.True(unique.IsUnique);
        Assert.Equal(["BranchId", "ProductId"], unique.Properties.Select(p => p.Name));
    }

    [Theory]
    [InlineData(typeof(BranchPrice))]
    [InlineData(typeof(BranchModifierOptionPrice))]
    public void PriceHistoryHasSeparateCurrentAndHistoricalIndexes(Type type)
    {
        var entity = _model.FindEntityType(type)!;
        Column(entity, "Amount", "decimal(19,2)");
        Column(entity, "ValidFromUtc", "datetime2(3)");
        Column(entity, "ValidToUtc", "datetime2(3)", nullable: true);
        Assert.Equal("SYSUTCDATETIME()", Column(entity, "CreatedAtUtc", "datetime2(3)").GetDefaultValueSql());
        Check(entity, "Amount", "[Amount] >= 0");
        Check(entity, "ValidToUtc", "[ValidToUtc] IS NULL OR [ValidToUtc] > [ValidFromUtc]");
        var indexes = entity.GetIndexes().ToDictionary(i => i.GetDatabaseName()!);
        var history = indexes[$"IX_{type.Name}_History"];
        Assert.False(history.IsUnique);
        Assert.Null(history.GetFilter());
        if (type == typeof(BranchPrice))
        {
            Assert.Equal(3, indexes.Count);
            Assert.Equal(["BranchId", "ProductId", "ValidFromUtc"], history.Properties.Select(p => p.Name));
            Current(indexes["UQ_BranchPrice_CurrentBase"], ["BranchId", "ProductId"],
                "[ProductVariantId] IS NULL AND [ValidToUtc] IS NULL");
            Current(indexes["UQ_BranchPrice_CurrentVariant"], ["BranchId", "ProductId", "ProductVariantId"],
                "[ProductVariantId] IS NOT NULL AND [ValidToUtc] IS NULL");
        }
        else
        {
            Assert.Equal(2, indexes.Count);
            Assert.Equal(["BranchId", "ProductId", "ModifierOptionId", "ValidFromUtc"], history.Properties.Select(p => p.Name));
            Current(indexes["UQ_BranchModifierOptionPrice_Current"], ["BranchId", "ProductId", "ModifierOptionId"],
                "[ValidToUtc] IS NULL");
        }
    }

    private static void Current(IIndex index, string[] columns, string filter)
    {
        Assert.True(index.IsUnique);
        Assert.Equal(columns, index.Properties.Select(p => p.Name));
        Assert.Equal(filter, index.GetFilter());
    }

    private static IProperty Column(IEntityType entity, string name, string sql, bool nullable = false)
    {
        var property = entity.FindProperty(name)!;
        Assert.Equal(nullable, property.IsNullable);
        Assert.Equal(sql, property.GetColumnType());
        return property;
    }

    private static void Check(IEntityType entity, string name, string sql) =>
        Assert.Contains(entity.GetCheckConstraints(), check =>
            check.Name == $"CK_{entity.GetTableName()}_{name}" && check.Sql == sql);
}
