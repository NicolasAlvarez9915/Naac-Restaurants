using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Naac.Persistence;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class OrderDiscountMigrationTests
{
    private static readonly string[] DiscountTables = ["OrderDiscount", "OrderDiscountHistory"];

    [Fact]
    public async Task OrderDiscountMigrationRoundTripsSchemaAndTenantPolicy()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        var completePredicates = await CatalogMigrationTests.PredicatesAsync(db);
        Assert.Equal(176, completePredicates.Length);

        var model = db.GetService<IDesignTimeModel>().Model;
        var entities = model.GetEntityTypes()
            .Where(entity => DiscountTables.Contains(entity.GetTableName()))
            .ToArray();
        Assert.Equal(DiscountTables.Length, entities.Length);
        foreach (var entity in entities)
        {
            var table = entity.GetTableName()!;
            var foreignKeys = await db.Database.SqlQuery<string>($"""
                SELECT name AS Value FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID({table})
                    AND delete_referential_action = 0 AND is_disabled = 0 AND is_not_trusted = 0
                """).ToArrayAsync();
            Assert.Equal(entity.GetForeignKeys().Select(key => key.GetConstraintName()).Order(), foreignKeys.Order());
            var checks = await db.Database.SqlQuery<string>($"""
                SELECT name AS Value FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID({table})
                    AND is_disabled = 0 AND is_not_trusted = 0
                """).ToArrayAsync();
            Assert.Equal(entity.GetCheckConstraints().Select(check => check.Name).Order(), checks.Order());
            var indexes = await db.Database.SqlQuery<string>($"""
                SELECT CONCAT(name, ':', is_unique, ':', has_filter) AS Value
                FROM sys.indexes WHERE object_id = OBJECT_ID({table}) AND is_disabled = 0 AND index_id > 0
                """).ToArrayAsync();
            var expectedIndexes = entity.GetKeys().Select(key => $"{key.GetName()}:1:0").Concat(
                entity.GetIndexes().Select(index =>
                    $"{index.GetDatabaseName()}:{(index.IsUnique ? 1 : 0)}:{(index.GetFilter() is null ? 0 : 1)}"));
            Assert.Equal(expectedIndexes.Order(), indexes.Order());
        }

        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.[Order]') AND name = N'DiscountAmount'
            """).SingleAsync());
        var policyTables = await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT(OBJECT_NAME(target_object_id), ':', COUNT(*)) AS Value
            FROM sys.security_predicates
            WHERE object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
                AND OBJECT_NAME(target_object_id) IN ('OrderDiscount','OrderDiscountHistory')
            GROUP BY target_object_id
            """).ToArrayAsync();
        Assert.Equal(DiscountTables.Order(), policyTables.Select(row => row.Split(':')[0]).Order());
        Assert.All(policyTables, row => Assert.EndsWith(":3", row));

        await migrator.MigrateAsync("NAAC050A_PaymentsAndCash");
        var previousPredicates = await CatalogMigrationTests.PredicatesAsync(db);
        Assert.Equal(170, previousPredicates.Length);
        var tableNames = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables").ToArrayAsync();
        Assert.DoesNotContain("OrderDiscount", tableNames);
        Assert.DoesNotContain("OrderDiscountHistory", tableNames);
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.[Order]') AND name = N'DiscountAmount'
            """).SingleAsync());

        await migrator.MigrateAsync();
        Assert.Equal(completePredicates, await CatalogMigrationTests.PredicatesAsync(db));
    }
}
