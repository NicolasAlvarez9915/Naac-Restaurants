using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class InventoryMigrationTests
{
    [Fact]
    public async Task InventoryObjectsAndPolicyRoundTripWithoutChangingCatalog()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        var complete = await CatalogMigrationTests.PredicatesAsync(db);
        Assert.Equal(107, complete.Length);
        var names = InventorySqlTests.TenantTables.Append("UnitOfMeasure").ToArray();
        var entities = db.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .Where(e => names.Contains(e.GetTableName())).ToArray();
        Assert.Equal(11, entities.Length);
        foreach (var entity in entities)
        {
            var table = entity.GetTableName()!;
            var foreignKeys = await db.Database.SqlQuery<string>($"""
                SELECT name AS Value FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID({table})
                    AND delete_referential_action = 0 AND is_disabled = 0 AND is_not_trusted = 0
                """).ToListAsync();
            Assert.Equal(entity.GetForeignKeys().Select(k => k.GetConstraintName()).Order(), foreignKeys.Order());
            var checks = await db.Database.SqlQuery<string>($"""
                SELECT name AS Value FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID({table})
                    AND is_disabled = 0 AND is_not_trusted = 0
                """).ToListAsync();
            Assert.Equal(entity.GetCheckConstraints().Select(c => c.Name).Order(), checks.Order());
            var indexes = await db.Database.SqlQuery<string>($"""
                SELECT CONCAT(name, ':', is_unique, ':', has_filter) AS Value FROM sys.indexes
                WHERE object_id = OBJECT_ID({table}) AND is_disabled = 0 AND index_id > 0
                """).ToListAsync();
            var expected = entity.GetKeys().Select(k => $"{k.GetName()}:1:0").Concat(entity.GetIndexes()
                .Select(i => $"{i.GetDatabaseName()}:{(i.IsUnique ? 1 : 0)}:{(i.GetFilter() == null ? 0 : 1)}"));
            Assert.Equal(expected.Order(), indexes.Order());
        }

        var units = await db.UnitsOfMeasure.AsNoTracking().OrderBy(u => u.Code).ToArrayAsync();
        Assert.Equal(["EA", "G", "KG", "L", "ML"], units.Select(u => u.Code));
        Assert.Equal([UnitDimension.Count, UnitDimension.Mass, UnitDimension.Mass, UnitDimension.Volume, UnitDimension.Volume],
            units.Select(u => u.Dimension));
        Assert.All(units, u => Assert.Equal(InventoryStatus.Active, u.Status));

        await migrator.MigrateAsync("NAAC021A_CatalogRowLevelSecurity");
        var previous = await CatalogMigrationTests.PredicatesAsync(db);
        Assert.Equal(53, previous.Length);
        Assert.Empty(previous.Except(complete));
        var tables = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables").ToListAsync();
        Assert.Empty(tables.Intersect(names));
        Assert.Contains("Product", tables);
        await migrator.MigrateAsync();
        Assert.Equal(complete, await CatalogMigrationTests.PredicatesAsync(db));
        Assert.Equal(units.Select(u => u.UnitOfMeasureId), await db.UnitsOfMeasure.OrderBy(u => u.Code)
            .Select(u => u.UnitOfMeasureId).ToArrayAsync());
    }
}
