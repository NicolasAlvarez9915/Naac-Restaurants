using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class OrderMigrationTests
{
    private static readonly string[] OrderTables =
    [
        "Customer", "CustomerConsent", "BranchOrderCounter", "Order", "OrderLine",
        "OrderLineModifier", "OrderStatusHistory", "OrderLineStatusHistory", "OrderDeliveryCorrection",
        "OrderDiscount", "OrderDiscountHistory"
    ];

    [Fact]
    public async Task OrderMigrationRoundTripsSchemaAndTenantPolicy()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        var predicates = await CatalogMigrationTests.PredicatesAsync(db);
        Assert.Equal(176, predicates.Length);

        var modelTables = db.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .Where(entity => OrderTables.Contains(entity.GetTableName()))
            .ToArray();
        Assert.Equal(OrderTables.Length, modelTables.Length);
        foreach (var entity in modelTables)
        {
            var table = entity.GetTableName()!;
            var foreignKeys = await db.Database.SqlQuery<string>($"""
                SELECT name AS Value FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID({table})
                    AND delete_referential_action = 0 AND is_disabled = 0 AND is_not_trusted = 0
                """).ToListAsync();
            Assert.Equal(entity.GetForeignKeys().Select(key => key.GetConstraintName()).Order(), foreignKeys.Order());
            var checks = await db.Database.SqlQuery<string>($"""
                SELECT name AS Value FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID({table})
                    AND is_disabled = 0 AND is_not_trusted = 0
                """).ToListAsync();
            Assert.Equal(entity.GetCheckConstraints().Select(check => check.Name).Order(), checks.Order());
            var indexes = await db.Database.SqlQuery<string>($"""
                SELECT CONCAT(name, ':', is_unique, ':', has_filter) AS Value FROM sys.indexes
                WHERE object_id = OBJECT_ID({table}) AND is_disabled = 0 AND index_id > 0
                """).ToListAsync();
            var expected = entity.GetKeys().Select(key => $"{key.GetName()}:1:0").Concat(
                entity.GetIndexes().Select(index =>
                    $"{index.GetDatabaseName()}:{(index.IsUnique ? 1 : 0)}:{(index.GetFilter() == null ? 0 : 1)}"));
            Assert.Equal(expected.Order(), indexes.Order());
        }

        Assert.Equal(2, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.InventoryMovement')
                AND name IN (N'OrderDeliveryCorrectionId', N'CorrectionMovementPurpose')
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.foreign_keys
            WHERE name = N'FK_InventoryMovement_OrderDeliveryCorrection_OrganizationId_OrderDeliveryCorrectionId'
                AND is_disabled = 0 AND is_not_trusted = 0
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.check_constraints
            WHERE parent_object_id = OBJECT_ID(N'dbo.InventoryMovement')
                AND name = N'CK_InventoryMovement_Correction'
                AND is_disabled = 0 AND is_not_trusted = 0
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.indexes
            WHERE object_id = OBJECT_ID(N'dbo.InventoryMovement')
                AND name = N'IX_InventoryMovement_OrganizationId_OrderDeliveryCorrectionId'
                AND has_filter = 1 AND is_disabled = 0
            """).SingleAsync());

        var allPredicatesByTable = await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT(OBJECT_NAME(p.target_object_id), ':', COUNT(*)) AS Value
            FROM sys.security_predicates p
            JOIN sys.security_policies s ON s.object_id = p.object_id
            WHERE s.object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
            GROUP BY p.target_object_id
            """).ToArrayAsync();
        var predicatesByTable = allPredicatesByTable
            .Where(row => OrderTables.Contains(row.Split(':')[0]))
            .ToArray();
        Assert.Equal(OrderTables.Order(), predicatesByTable.Select(row => row.Split(':')[0]).Order());
        Assert.All(predicatesByTable, row => Assert.EndsWith(":3", row));

        await migrator.MigrateAsync("NAAC030A_InventoryRowLevelSecurity");
        var previousPredicates = await CatalogMigrationTests.PredicatesAsync(db);
        Assert.Equal(83, previousPredicates.Length);
        var tableNames = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables").ToArrayAsync();
        Assert.Empty(tableNames.Intersect(OrderTables));
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.InventoryMovement')
                AND name IN (N'OrderDeliveryCorrectionId', N'CorrectionMovementPurpose')
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.check_constraints
            WHERE name = N'CK_OrderDeliveryCorrection_DistinctLines'
            """).SingleAsync());
        await migrator.MigrateAsync();
        Assert.Equal(predicates, await CatalogMigrationTests.PredicatesAsync(db));
        tableNames = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables").ToArrayAsync();
        Assert.All(OrderTables, table => Assert.Contains(table, tableNames));
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.check_constraints
            WHERE parent_object_id = OBJECT_ID(N'dbo.OrderDeliveryCorrection')
                AND name = N'CK_OrderDeliveryCorrection_DistinctLines'
                AND is_disabled = 0 AND is_not_trusted = 0
            """).SingleAsync());
    }
}
