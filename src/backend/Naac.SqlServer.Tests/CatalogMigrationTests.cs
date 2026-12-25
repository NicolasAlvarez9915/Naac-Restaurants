using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Naac.Persistence;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class CatalogMigrationTests
{
    [Fact]
    public async Task DownRemovesOnlyCatalogAndReapplyingRestoresAllPredicates()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("NAAC021A_CatalogRowLevelSecurity");
        var complete = await PredicatesAsync(db);
        Assert.Equal(53, complete.Length);
        Assert.Equal(10, await CatalogObjectsAsync(db));

        await migrator.MigrateAsync("NAAC020AFix01_BranchCityHistoryActor");
        var previous = await PredicatesAsync(db);
        Assert.Equal(26, previous.Length);
        Assert.Empty(previous.Except(complete));
        Assert.Equal(0, await CatalogObjectsAsync(db));
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sys.foreign_keys WHERE name = 'FK_BranchCityHistory_AspNetUsers_ChangedByUserId'")
            .SingleAsync());

        await migrator.MigrateAsync("NAAC021A_CatalogRowLevelSecurity");
        Assert.Equal(10, await CatalogObjectsAsync(db));
        Assert.Equal(53, (await PredicatesAsync(db)).Length);
    }

    private static Task<int> CatalogObjectsAsync(NaacDbContext db) =>
        db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS Value FROM sys.objects
            WHERE schema_id = SCHEMA_ID('dbo') AND
                ((type = 'U' AND name IN ('Category','Product','ProductVariant','ModifierGroup','ModifierOption',
                    'ProductModifierGroup','BranchProduct','BranchPrice','BranchModifierOptionPrice'))
                 OR (type = 'UQ' AND name = 'UQ_Branch_Organization_Restaurant_Branch'))
            """).SingleAsync();

    internal static Task<string[]> PredicatesAsync(NaacDbContext db) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT(s.object_id, ':', OBJECT_NAME(p.target_object_id), ':', p.predicate_type,
                ':', p.operation, ':', p.predicate_definition COLLATE DATABASE_DEFAULT) AS Value
            FROM sys.security_predicates p
            JOIN sys.security_policies s ON s.object_id = p.object_id
            WHERE s.is_enabled = 1 AND s.object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
            ORDER BY Value
            """).ToArrayAsync();
}
