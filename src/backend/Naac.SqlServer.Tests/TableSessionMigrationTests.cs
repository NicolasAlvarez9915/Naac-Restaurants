using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class TableSessionMigrationTests
{
    internal static readonly string[] TenantTables =
    [
        "DiningTable", "DiningTableStatusHistory", "TableSession", "TableSessionOrder",
        "TableSessionHistory", "TableBill", "TableBillLine", "TableBillLineHistory"
    ];

    [Fact]
    public async Task TableAndBillMigrationRoundTripsSchemaLinksAndTenantPolicy()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        var model = db.GetService<IDesignTimeModel>().Model;
        var predicates = await CatalogMigrationTests.PredicatesAsync(db);
        Assert.Equal(176, predicates.Length);

        var entities = model.GetEntityTypes()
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

        var protectedTables = await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT(OBJECT_NAME(p.target_object_id), ':', COUNT(*)) AS Value
            FROM sys.security_predicates p
            JOIN sys.security_policies s ON s.object_id = p.object_id
            WHERE s.object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
                AND OBJECT_NAME(p.target_object_id) IN
                    ('DiningTable','DiningTableStatusHistory','TableSession','TableSessionOrder',
                     'TableSessionHistory','TableBill','TableBillLine','TableBillLineHistory')
            GROUP BY p.target_object_id
            """).ToArrayAsync();
        Assert.Equal(TenantTables.Order(),
            protectedTables.Select(row => row.Split(':')[0]).Order());
        Assert.All(protectedTables, row => Assert.EndsWith(":3", row));

        var activeSessionIndex = model.FindEntityType(typeof(TableSession))!.GetIndexes()
            .Single(index => index.GetDatabaseName() == "UQ_TableSession_ActiveTable");
        Assert.True(activeSessionIndex.IsUnique);
        Assert.Equal("[Status] IN (1,2)", activeSessionIndex.GetFilter());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.indexes
            WHERE object_id = OBJECT_ID(N'dbo.TableSession')
                AND name = N'UQ_TableSession_ActiveTable'
                AND is_unique = 1 AND has_filter = 1 AND filter_definition IS NOT NULL
            """).SingleAsync());

        var line = model.FindEntityType(typeof(OrderLine))!;
        Assert.Contains(line.GetKeys(), key => key.Properties.Select(property => property.Name)
            .SequenceEqual(new[]
            {
                "OrganizationId", "RestaurantId", "BranchId", "OrderId", "OrderLineId"
            }));
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.OrderLine')
                AND name = N'BranchId' AND is_nullable = 0
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.check_constraints
            WHERE parent_object_id = OBJECT_ID(N'dbo.[Order]')
                AND name = N'CK_Order_Channel' AND is_disabled = 0 AND is_not_trusted = 0
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.[Order]') AND name = N'TableSessionId'
            """).SingleAsync());

        await migrator.MigrateAsync("NAAC044A_OrderDeliveryCorrections");
        Assert.Equal(131, (await CatalogMigrationTests.PredicatesAsync(db)).Length);
        var tables = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables").ToArrayAsync();
        Assert.Empty(tables.Intersect(TenantTables));
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.OrderLine') AND name = N'BranchId'
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.[Order]') AND name = N'TableSessionId'
            """).SingleAsync());

        var organizationId = Guid.NewGuid();
        var restaurantId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var orderLineId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            ALTER SECURITY POLICY [Security].[TenantIsolationPolicy] WITH (STATE = OFF);
            DECLARE @disableConstraints nvarchar(max) = N'';
            SELECT @disableConstraints += N'ALTER TABLE '
                + QUOTENAME(OBJECT_SCHEMA_NAME(parent_object_id)) + N'.'
                + QUOTENAME(OBJECT_NAME(parent_object_id))
                + N' NOCHECK CONSTRAINT ' + QUOTENAME(name) + N';'
            FROM sys.foreign_keys
            WHERE parent_object_id IN (OBJECT_ID(N'dbo.[Order]'), OBJECT_ID(N'dbo.OrderLine'));
            EXEC sys.sp_executesql @disableConstraints;

            INSERT INTO dbo.[Order] (
                OrderId, OrganizationId, RestaurantId, BranchId, OrderNumber, Channel,
                CustomerId, IdempotencyKey, RequestHash, CreatedAtUtc, UpdatedAtUtc, CreatedByUserId)
            VALUES (
                {orderId}, {organizationId}, {restaurantId}, {branchId}, 1, 2,
                NULL, {Guid.NewGuid()}, {new byte[32]}, {DateTime.UtcNow}, {DateTime.UtcNow}, {Guid.NewGuid()});
            INSERT INTO dbo.OrderLine (
                OrderLineId, OrganizationId, RestaurantId, OrderId, ProductId, ProductNameSnapshot,
                Quantity, UnitAmount, LineTotalAmount, CreatedAtUtc)
            VALUES (
                {orderLineId}, {organizationId}, {restaurantId}, {orderId}, {Guid.NewGuid()}, N'Backfill test',
                1, 1, 1, {DateTime.UtcNow});
            ALTER SECURITY POLICY [Security].[TenantIsolationPolicy] WITH (STATE = ON);
            """);

        await migrator.MigrateAsync();
        Assert.Equal(predicates.Order(), (await CatalogMigrationTests.PredicatesAsync(db)).Order());
        tables = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables").ToArrayAsync();
        Assert.All(TenantTables, table => Assert.Contains(table, tables));
        await db.Database.ExecuteSqlRawAsync(
            "ALTER SECURITY POLICY [Security].[TenantIsolationPolicy] WITH (STATE = OFF);");
        var backfilledBranchId = await db.Database.SqlQuery<Guid>($"""
            SELECT BranchId AS Value FROM dbo.OrderLine WHERE OrderLineId = {orderLineId}
            """).SingleAsync();
        await db.Database.ExecuteSqlRawAsync(
            "ALTER SECURITY POLICY [Security].[TenantIsolationPolicy] WITH (STATE = ON);");
        Assert.Equal(branchId, backfilledBranchId);
    }
}
