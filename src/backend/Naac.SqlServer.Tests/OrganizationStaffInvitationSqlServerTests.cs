using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

public sealed class OrganizationStaffInvitationMigrationTests
{
    [Fact]
    public async Task StaffInvitationMigrationRoundTripsWithoutChangingOtherInvitationPolicy()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var db = database.CreateMigrationContext();
        var migrator = db.GetService<IMigrator>();
        const string previousMigration =
            "20261227230917_NAAC080C3_RemoveSelfRegistrationVerification";

        Assert.Equal(2, await StaffInvitationTableCountAsync(db));
        Assert.Equal(3, await PredicateCountAsync(db, "OrganizationStaffInvitation"));
        Assert.Equal(0, await PredicateCountAsync(db, "OrganizationStaffInvitationTokenLookup"));
        Assert.Equal(3, await PredicateCountAsync(db, "OrganizationAdminInvitation"));
        Assert.Equal(2, await StaffLookupForeignKeyColumnCountAsync(db));

        await migrator.MigrateAsync(previousMigration);

        Assert.Equal(0, await StaffInvitationTableCountAsync(db));
        Assert.Equal(0, await PredicateCountAsync(db, "OrganizationStaffInvitation"));
        Assert.Equal(0, await PredicateCountAsync(db, "OrganizationStaffInvitationTokenLookup"));
        Assert.Equal(3, await PredicateCountAsync(db, "OrganizationAdminInvitation"));

        await migrator.MigrateAsync();

        Assert.Equal(2, await StaffInvitationTableCountAsync(db));
        Assert.Equal(3, await PredicateCountAsync(db, "OrganizationStaffInvitation"));
        Assert.Equal(0, await PredicateCountAsync(db, "OrganizationStaffInvitationTokenLookup"));
        Assert.Equal(3, await PredicateCountAsync(db, "OrganizationAdminInvitation"));
        Assert.Equal(2, await StaffLookupForeignKeyColumnCountAsync(db));
    }

    private static Task<int> StaffInvitationTableCountAsync(NaacDbContext db) =>
        db.Database.SqlQueryRaw<int>(
            """
            SELECT COUNT(*) AS Value
            FROM sys.tables
            WHERE name IN (N'OrganizationStaffInvitation', N'OrganizationStaffInvitationTokenLookup')
            """).SingleAsync();

    private static Task<int> PredicateCountAsync(NaacDbContext db, string tableName) =>
        db.Database.SqlQueryRaw<int>(
            """
            SELECT COUNT(*) AS Value
            FROM sys.security_predicates AS predicate
            JOIN sys.security_policies AS policy ON policy.object_id = predicate.object_id
            WHERE policy.is_enabled = 1
                AND predicate.target_object_id = OBJECT_ID(QUOTENAME(N'dbo') + N'.' + QUOTENAME({0}))
                AND (predicate.predicate_type_desc = 'FILTER'
                    OR predicate.operation_desc IN ('AFTER INSERT', 'AFTER UPDATE'))
            """,
            tableName).SingleAsync();

    private static Task<int> StaffLookupForeignKeyColumnCountAsync(NaacDbContext db) =>
        db.Database.SqlQueryRaw<int>(
            """
            SELECT COUNT(*) AS Value
            FROM sys.foreign_key_columns AS foreignKeyColumn
            JOIN sys.foreign_keys AS foreignKey
                ON foreignKey.object_id = foreignKeyColumn.constraint_object_id
            WHERE foreignKey.name =
                N'FK_OrganizationStaffInvitationTokenLookup_OrganizationStaffInvitation'
            """).SingleAsync();
}

[Collection(TenantCollection.Name)]
public sealed class OrganizationStaffInvitationSqlServerTests(TenantFixture fixture)
{
    [Fact]
    public async Task OpaqueLookupIsGlobalWhileInvitationRowsAndWritesAreTenantIsolated()
    {
        var invitation = NewInvitation(fixture.A.OrganizationId, fixture.Administrator.Id);
        var tokenHash = invitation.TokenHash;
        await using (var tenantA = fixture.CreateScope(
                         fixture.Administrator.Id,
                         fixture.A.OrganizationId))
        {
            tenantA.Db.OrganizationStaffInvitations.Add(invitation);
            tenantA.Db.OrganizationStaffInvitationTokenLookups.Add(
                new OrganizationStaffInvitationTokenLookup
                {
                    TokenHash = tokenHash,
                    OrganizationId = fixture.A.OrganizationId,
                    OrganizationStaffInvitationId = invitation.OrganizationStaffInvitationId
                });
            await tenantA.Db.SaveChangesAsync();
        }

        await using (var anonymous = fixture.CreateScope())
        {
            var lookup = await anonymous.Db.OrganizationStaffInvitationTokenLookups
                .SingleAsync(item => item.TokenHash.SequenceEqual(tokenHash));
            Assert.Equal(fixture.A.OrganizationId, lookup.OrganizationId);
            Assert.Null(await anonymous.Db.OrganizationStaffInvitations.SingleOrDefaultAsync(
                item => item.OrganizationId == lookup.OrganizationId
                    && item.OrganizationStaffInvitationId == lookup.OrganizationStaffInvitationId));
        }

        await using (var matchingTenant = fixture.CreateScope(
                         fixture.Administrator.Id,
                         fixture.A.OrganizationId))
        {
            Assert.NotNull(await matchingTenant.Db.OrganizationStaffInvitations.SingleOrDefaultAsync(
                item => item.OrganizationId == fixture.A.OrganizationId
                    && item.OrganizationStaffInvitationId == invitation.OrganizationStaffInvitationId));
        }

        await using (var tenantB = fixture.CreateScope(
                         fixture.Administrator.Id,
                         fixture.B.OrganizationId))
        {
            Assert.Null(await tenantB.Db.OrganizationStaffInvitations.SingleOrDefaultAsync(
                item => item.OrganizationId == fixture.A.OrganizationId
                    && item.OrganizationStaffInvitationId == invitation.OrganizationStaffInvitationId));
            tenantB.Db.OrganizationStaffInvitations.Add(
                NewInvitation(fixture.A.OrganizationId, fixture.Administrator.Id));
            await RlsAssert.BlockedAsync(() => tenantB.Db.SaveChangesAsync());
            tenantB.Db.ChangeTracker.Clear();

            var tenantBInvitation = NewInvitation(
                fixture.B.OrganizationId,
                fixture.Administrator.Id);
            tenantB.Db.OrganizationStaffInvitations.Add(tenantBInvitation);
            await tenantB.Db.SaveChangesAsync();
            await RlsAssert.BlockedAsync(() => tenantB.Db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE dbo.OrganizationStaffInvitation
                SET OrganizationId = {fixture.A.OrganizationId}
                WHERE OrganizationId = {fixture.B.OrganizationId}
                    AND OrganizationStaffInvitationId = {tenantBInvitation.OrganizationStaffInvitationId}
                """));

            Assert.Equal(3, await PredicateCountAsync(tenantB.Db, "OrganizationStaffInvitation"));
            Assert.Equal(0, await PredicateCountAsync(
                tenantB.Db,
                "OrganizationStaffInvitationTokenLookup"));
            Assert.Equal(2, await StaffLookupForeignKeyColumnCountAsync(tenantB.Db));
        }
    }

    private static Task<int> PredicateCountAsync(NaacDbContext db, string tableName) =>
        db.Database.SqlQueryRaw<int>(
            """
            SELECT COUNT(*) AS Value
            FROM sys.security_predicates AS predicate
            JOIN sys.security_policies AS policy ON policy.object_id = predicate.object_id
            WHERE policy.is_enabled = 1
                AND predicate.target_object_id = OBJECT_ID(QUOTENAME(N'dbo') + N'.' + QUOTENAME({0}))
                AND (predicate.predicate_type_desc = 'FILTER'
                    OR predicate.operation_desc IN ('AFTER INSERT', 'AFTER UPDATE'))
            """,
            tableName).SingleAsync();

    private static Task<int> StaffLookupForeignKeyColumnCountAsync(NaacDbContext db) =>
        db.Database.SqlQueryRaw<int>(
            """
            SELECT COUNT(*) AS Value
            FROM sys.foreign_key_columns AS foreignKeyColumn
            JOIN sys.foreign_keys AS foreignKey
                ON foreignKey.object_id = foreignKeyColumn.constraint_object_id
            WHERE foreignKey.name =
                N'FK_OrganizationStaffInvitationTokenLookup_OrganizationStaffInvitation'
            """).SingleAsync();

    private static OrganizationStaffInvitation NewInvitation(
        Guid organizationId,
        Guid createdByUserId)
    {
        var now = DateTime.UtcNow;
        var email = $"staff-{Guid.NewGuid():N}@example.test";
        return new OrganizationStaffInvitation
        {
            OrganizationId = organizationId,
            OrganizationStaffInvitationId = Guid.NewGuid(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            DisplayName = "Test Staff",
            TokenHash = SHA256.HashData(RandomNumberGenerator.GetBytes(32)),
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(48)
        };
    }
}
