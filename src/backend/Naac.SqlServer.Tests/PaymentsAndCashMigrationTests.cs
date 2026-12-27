using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class PaymentsAndCashMigrationTests
{
    internal static readonly string[] TenantTables =
    [
        "CashRegister", "CashSession", "CashMovement", "Payment", "PaymentAllocation",
        "PaymentRefund", "PaymentRefundAllocation"
    ];

    [Fact]
    public async Task PaymentsAndCashMigrationRoundTripsSchemaRlsAndConstraints()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        var model = db.GetService<IDesignTimeModel>().Model;

        await AssertSchemaAsync(db, model);
        var protectedTables = await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT(OBJECT_NAME(p.target_object_id), ':', COUNT(*)) AS Value
            FROM sys.security_predicates p
            JOIN sys.security_policies s ON s.object_id = p.object_id
            WHERE s.object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
                AND OBJECT_NAME(p.target_object_id) IN
                    ('CashRegister','CashSession','CashMovement','Payment','PaymentAllocation',
                     'PaymentRefund','PaymentRefundAllocation')
            GROUP BY p.target_object_id
            """).ToArrayAsync();
        Assert.Equal(TenantTables.Order(), protectedTables.Select(row => row.Split(':')[0]).Order());
        Assert.All(protectedTables, row => Assert.EndsWith(":3", row));

        var predicateOperations = await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT(OBJECT_NAME(target_object_id), ':', predicate_type_desc, ':', operation_desc) AS Value
            FROM sys.security_predicates
            WHERE object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
                AND OBJECT_NAME(target_object_id) IN
                    ('CashRegister','CashSession','CashMovement','Payment','PaymentAllocation',
                     'PaymentRefund','PaymentRefundAllocation')
            """).ToArrayAsync();
        Assert.Equal(TenantTables.SelectMany(table => new[]
        {
            $"{table}:FILTER:", $"{table}:BLOCK:AFTER INSERT", $"{table}:BLOCK:AFTER UPDATE"
        }).Order(), predicateOperations.Order());

        await migrator.MigrateAsync("NAAC045A_TablesAndSplitBills");
        var tables = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables")
            .ToArrayAsync();
        Assert.Empty(tables.Intersect(TenantTables));
        Assert.Equal(155, (await CatalogMigrationTests.PredicatesAsync(db)).Length);

        await migrator.MigrateAsync();
        await AssertSchemaAsync(db, model);
        await AssertConstraintsAndTenantIsolationAsync(db);
    }

    private static async Task AssertSchemaAsync(NaacDbContext db, IModel model)
    {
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
                """).ToArrayAsync();
            var expectedForeignKeys = entity.GetForeignKeys().Select(key =>
                $"{key.GetConstraintName()}:{key.PrincipalEntityType.GetTableName()}:" +
                $"{string.Join(",", key.Properties.Select(property => property.Name))}");
            Assert.Equal(expectedForeignKeys.Order(), foreignKeys.Order());

            var checks = await db.Database.SqlQuery<string>($"""
                SELECT name AS Value FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID({table})
                    AND is_disabled = 0 AND is_not_trusted = 0
                """).ToArrayAsync();
            Assert.Equal(entity.GetCheckConstraints().Select(check => check.Name).Order(), checks.Order());

            var indexes = await db.Database.SqlQuery<string>($"""
                SELECT CONCAT(name, ':', is_unique, ':', has_filter) AS Value FROM sys.indexes
                WHERE object_id = OBJECT_ID({table}) AND is_disabled = 0 AND index_id > 0
                """).ToArrayAsync();
            var expectedIndexes = entity.GetKeys().Select(key => $"{key.GetName()}:1:0").Concat(
                entity.GetIndexes().Select(index =>
                    $"{index.GetDatabaseName()}:{(index.IsUnique ? 1 : 0)}:{(index.GetFilter() == null ? 0 : 1)}"));
            Assert.Equal(expectedIndexes.Order(), indexes.Order());
        }
    }

    private static async Task AssertConstraintsAndTenantIsolationAsync(NaacDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            var organizationId = Guid.NewGuid();
            var otherOrganizationId = Guid.NewGuid();
            var restaurantId = Guid.NewGuid();
            var branchId = Guid.NewGuid();
            var registerId = Guid.NewGuid();
            await SetTenantAsync(db, organizationId);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @sql nvarchar(max) = N'';
                SELECT @sql += N'ALTER TABLE ' + QUOTENAME(OBJECT_SCHEMA_NAME(parent_object_id))
                    + N'.' + QUOTENAME(OBJECT_NAME(parent_object_id))
                    + N' NOCHECK CONSTRAINT ' + QUOTENAME(name) + N';'
                FROM sys.foreign_keys
                WHERE parent_object_id IN
                    (OBJECT_ID(N'dbo.CashRegister'), OBJECT_ID(N'dbo.CashSession'),
                     OBJECT_ID(N'dbo.Payment'), OBJECT_ID(N'dbo.PaymentAllocation'),
                     OBJECT_ID(N'dbo.CashMovement'), OBJECT_ID(N'dbo.PaymentRefund'),
                     OBJECT_ID(N'dbo.PaymentRefundAllocation'));
                EXEC sys.sp_executesql @sql;
                """);

            await InsertCashRegisterAsync(db, registerId, organizationId, restaurantId, branchId);
            Assert.Equal(1, await db.CashRegisters.CountAsync(register => register.CashRegisterId == registerId));
            await SetTenantAsync(db, otherOrganizationId);
            Assert.Equal(0, await db.CashRegisters.CountAsync(register => register.CashRegisterId == registerId));
            Assert.Equal(otherOrganizationId,
                Guid.Parse(await db.Database.SqlQueryRaw<string>(
                    "SELECT CONVERT(nvarchar(36), SESSION_CONTEXT(N'NaacOrganizationId')) AS Value")
                    .SingleAsync()));
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
                SELECT CONVERT(int, is_enabled) AS Value FROM sys.security_policies
                WHERE object_id = OBJECT_ID(N'Security.TenantIsolationPolicy')
                """).SingleAsync());
            await SetTenantAsync(db, organizationId);

            var rejectedRegister = db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.CashRegister
                    (CashRegisterId, OrganizationId, RestaurantId, BranchId, Code, Name, CreatedAtUtc, UpdatedAtUtc)
                VALUES
                    ({Guid.NewGuid()}, {otherOrganizationId}, {restaurantId}, {branchId},
                     N'RLS-REJECT', N'Rejected', SYSUTCDATETIME(), SYSUTCDATETIME())
                """);
            await Assert.ThrowsAsync<SqlException>(() => rejectedRegister);

            await SetTenantAsync(db, organizationId);
            var cashSessionId = Guid.NewGuid();
            var openedAtUtc = DateTime.UtcNow;
            await InsertOpenSessionAsync(db, cashSessionId, organizationId, restaurantId, branchId,
                registerId, openedAtUtc);
            var duplicateOpenSession = InsertOpenSessionAsync(db, Guid.NewGuid(), organizationId,
                restaurantId, branchId, registerId, openedAtUtc);
            await Assert.ThrowsAsync<SqlException>(() => duplicateOpenSession);

            var orderId = Guid.NewGuid();
            var tableSessionId = Guid.NewGuid();
            var tableBillId = Guid.NewGuid();
            await AssertCheckConstraintAsync(db, $"""
                INSERT dbo.Payment
                    (PaymentId, OrganizationId, RestaurantId, BranchId, OrderId, TableSessionId, TableBillId,
                     Method, Amount, IdempotencyKey, RecordedAtUtc, RecordedByUserId)
                VALUES
                    ({Guid.NewGuid()}, {organizationId}, {restaurantId}, {branchId}, {orderId},
                     {tableSessionId}, {tableBillId}, 2, 10, {Guid.NewGuid()}, SYSUTCDATETIME(), {Guid.NewGuid()})
                """, "CK_Payment_Destination");

            await AssertCheckConstraintAsync(db, $"""
                INSERT dbo.Payment
                    (PaymentId, OrganizationId, RestaurantId, BranchId, OrderId, Method, Amount,
                     IdempotencyKey, RecordedAtUtc, RecordedByUserId)
                VALUES
                    ({Guid.NewGuid()}, {organizationId}, {restaurantId}, {branchId}, {orderId},
                     1, 10, {Guid.NewGuid()}, SYSUTCDATETIME(), {Guid.NewGuid()})
                """, "CK_Payment_CashSession");

            foreach (var invalidAmount in new[] { 0m, -1m })
            {
                await AssertCheckConstraintAsync(db, $"""
                    INSERT dbo.Payment
                        (PaymentId, OrganizationId, RestaurantId, BranchId, OrderId, Method, Amount,
                         IdempotencyKey, RecordedAtUtc, RecordedByUserId)
                    VALUES
                        ({Guid.NewGuid()}, {organizationId}, {restaurantId}, {branchId}, {orderId},
                         2, {invalidAmount}, {Guid.NewGuid()}, SYSUTCDATETIME(), {Guid.NewGuid()})
                    """, "CK_Payment_Amount");
            }
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "EXEC sys.sp_set_session_context @key=N'NaacOrganizationId', @value=NULL;");
            await db.Database.CloseConnectionAsync();
        }
    }

    private static Task SetTenantAsync(NaacDbContext db, Guid organizationId) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"EXEC sys.sp_set_session_context @key=N'NaacOrganizationId', @value={organizationId};");

    private static Task InsertCashRegisterAsync(
        NaacDbContext db, Guid registerId, Guid organizationId, Guid restaurantId, Guid branchId) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CashRegister
                (CashRegisterId, OrganizationId, RestaurantId, BranchId, Code, Name, CreatedAtUtc, UpdatedAtUtc)
            VALUES
                ({registerId}, {organizationId}, {restaurantId}, {branchId}, N'MAIN', N'Main',
                 SYSUTCDATETIME(), SYSUTCDATETIME())
            """);

    private static Task InsertOpenSessionAsync(
        NaacDbContext db, Guid sessionId, Guid organizationId, Guid restaurantId, Guid branchId,
        Guid registerId, DateTime openedAtUtc) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CashSession
                (CashSessionId, OrganizationId, RestaurantId, BranchId, CashRegisterId,
                 OpeningAmount, OpenedAtUtc, OpenedByUserId)
            VALUES
                ({sessionId}, {organizationId}, {restaurantId}, {branchId}, {registerId},
                 0, {openedAtUtc}, {Guid.NewGuid()})
            """);

    private static async Task AssertCheckConstraintAsync(
        NaacDbContext db, FormattableString command, string constraintName)
    {
        var exception = await Assert.ThrowsAsync<SqlException>(
            () => db.Database.ExecuteSqlInterpolatedAsync(command));
        Assert.Contains(constraintName, exception.Message, StringComparison.OrdinalIgnoreCase);
    }
}
