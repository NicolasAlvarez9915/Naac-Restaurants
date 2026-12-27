using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class KitchenMigrationTests
{
    internal static readonly string[] TenantTables =
    [
        "KitchenStation", "KitchenRoute", "KitchenRound", "KitchenTicket", "KitchenTicketLine",
        "OrderLineInventoryReservation", "OrderLineInventoryReservationHistory"
    ];

    [Fact]
    public async Task KitchenMigrationRoundTripsSchemaInventoryReservationAndTenantPolicy()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        var predicates = await CatalogMigrationTests.PredicatesAsync(db);
        Assert.Equal(176, predicates.Length);

        var entities = db.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .Where(entity => TenantTables.Contains(entity.GetTableName()))
            .ToArray();
        Assert.Equal(TenantTables.Length, entities.Length);
        foreach (var entity in entities)
        {
            var table = entity.GetTableName()!;
            var foreignKeys = await db.Database.SqlQuery<string>($"""
                SELECT CONCAT(fk.name, ':', OBJECT_NAME(fk.referenced_object_id), ':',
                    STRING_AGG(parentColumn.name, ',') WITHIN GROUP (ORDER BY fkc.constraint_column_id)) AS Value
                FROM sys.foreign_keys fk
                JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
                JOIN sys.columns parentColumn
                    ON parentColumn.object_id = fkc.parent_object_id
                    AND parentColumn.column_id = fkc.parent_column_id
                WHERE fk.parent_object_id = OBJECT_ID({table})
                    AND fk.delete_referential_action = 0 AND fk.is_disabled = 0 AND fk.is_not_trusted = 0
                GROUP BY fk.name, fk.referenced_object_id
                """).ToListAsync();
            var expectedForeignKeys = entity.GetForeignKeys().Select(key =>
                $"{key.GetConstraintName()}:{key.PrincipalEntityType.GetTableName()}:" +
                $"{string.Join(",", key.Properties.Select(property => property.Name))}");
            Assert.Equal(expectedForeignKeys.Order(), foreignKeys.Order());
            var checks = await db.Database.SqlQuery<string>($"""
                SELECT name AS Value FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID({table})
                    AND is_disabled = 0 AND is_not_trusted = 0
                """).ToListAsync();
            Assert.Equal(entity.GetCheckConstraints().Select(check => check.Name).Order(), checks.Order());
            var indexes = await db.Database.SqlQuery<string>($"""
                SELECT CONCAT(name, ':', is_unique, ':', has_filter) AS Value FROM sys.indexes
                WHERE object_id = OBJECT_ID({table}) AND is_disabled = 0 AND index_id > 0
                """).ToListAsync();
            var expectedIndexes = entity.GetKeys().Select(key => $"{key.GetName()}:1:0").Concat(
                entity.GetIndexes().Select(index =>
                    $"{index.GetDatabaseName()}:{(index.IsUnique ? 1 : 0)}:{(index.GetFilter() == null ? 0 : 1)}"));
            Assert.Equal(expectedIndexes.Order(), indexes.Order());
        }

        var protectedKitchenTables = await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT(OBJECT_NAME(p.target_object_id), ':', COUNT(*)) AS Value
            FROM sys.security_predicates p
            JOIN sys.security_policies s ON s.object_id = p.object_id
            WHERE s.object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
                AND OBJECT_NAME(p.target_object_id) IN
                    ('KitchenStation','KitchenRoute','KitchenRound','KitchenTicket','KitchenTicketLine',
                     'OrderLineInventoryReservation','OrderLineInventoryReservationHistory')
            GROUP BY p.target_object_id
            """).ToArrayAsync();
        Assert.Equal(TenantTables.Order(),
            protectedKitchenTables.Select(row => row.Split(':')[0]).Order());
        Assert.All(protectedKitchenTables, row => Assert.EndsWith(":3", row));

        var balance = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(InventoryBalance))!;
        Assert.Equal("decimal(19,6)",
            balance.FindProperty(nameof(InventoryBalance.ReservedBaseQuantity))!.GetColumnType());
        Assert.Equal(0m, balance.FindProperty(nameof(InventoryBalance.ReservedBaseQuantity))!.GetDefaultValue());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.InventoryBalance') AND name = N'ReservedBaseQuantity'
                AND precision = 19 AND scale = 6 AND is_nullable = 0
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.check_constraints
            WHERE parent_object_id = OBJECT_ID(N'dbo.InventoryBalance')
                AND name = N'CK_InventoryBalance_ReservedBaseQuantity' AND is_disabled = 0 AND is_not_trusted = 0
            """).SingleAsync());

        var order = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Order))!;
        var expectedOrderKeys = order.GetKeys().Where(key => !key.IsPrimaryKey())
            .Select(key => key.GetName()).Order();
        var databaseOrderKeys = await db.Database.SqlQueryRaw<string>("""
            SELECT name AS Value FROM sys.key_constraints
            WHERE parent_object_id = OBJECT_ID(N'dbo.[Order]') AND type = 'UQ'
            """).ToArrayAsync();
        Assert.Equal(expectedOrderKeys, databaseOrderKeys.Order());

        await migrator.MigrateAsync("NAAC040A_OrderPersistence");
        Assert.Equal(107, (await CatalogMigrationTests.PredicatesAsync(db)).Length);
        var tables = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables").ToArrayAsync();
        Assert.Empty(tables.Intersect(TenantTables));
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            "SELECT COALESCE(COL_LENGTH(N'dbo.InventoryBalance', N'ReservedBaseQuantity'), 0) AS Value")
            .SingleAsync());
        await migrator.MigrateAsync();
        Assert.Equal(predicates, await CatalogMigrationTests.PredicatesAsync(db));
    }
}
