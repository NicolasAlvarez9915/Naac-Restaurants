using System.Data;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.SqlServer.Tests;

[Collection(TenantCollection.Name)]
public sealed class PlatformOrganizationRlsTests(TenantFixture fixture)
{
    [Fact]
    public async Task OrganizationAuditUsesTheConfiguredTenantAndBothAuditsCommitAtomically()
    {
        var organizationId = Guid.NewGuid();
        var occurredAtUtc = DateTime.UtcNow;
        await using (var scope = fixture.CreateScope(fixture.Administrator.Id, organizationId))
        {
            scope.TenantContext.SetValidatedOrganization(organizationId);
            await using var transaction = await scope.Db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable);
            scope.Db.Organizations.Add(new Organization
            {
                OrganizationId = organizationId,
                LegalName = "RLS test organization",
                TimeZoneId = "UTC",
                Status = OrganizationStatus.PendingSetup,
                CreatedAtUtc = occurredAtUtc,
                UpdatedAtUtc = occurredAtUtc
            });
            scope.Db.PlatformAuditEvents.Add(new PlatformAuditEvent
            {
                AuditEventId = Guid.NewGuid(),
                ActorUserId = fixture.Administrator.Id,
                ActionCode = "platform.organization.created",
                SubjectType = nameof(Organization),
                SubjectId = organizationId,
                OccurredAtUtc = occurredAtUtc
            });
            scope.Db.OrganizationAuditEvents.Add(new OrganizationAuditEvent
            {
                AuditEventId = Guid.NewGuid(),
                OrganizationId = organizationId,
                ActorUserId = fixture.Administrator.Id,
                ActionCode = "organization.created",
                SubjectType = nameof(Organization),
                SubjectId = organizationId,
                OccurredAtUtc = occurredAtUtc
            });

            await scope.Db.SaveChangesAsync();
            await transaction.CommitAsync();
            Assert.Single(await scope.Db.OrganizationAuditEvents
                .Where(item => item.OrganizationId == organizationId)
                .ToListAsync());
        }

        await using (var otherTenant = fixture.CreateScope(fixture.Administrator.Id, fixture.A.OrganizationId))
        {
            Assert.Empty(await otherTenant.Db.OrganizationAuditEvents
                .Where(item => item.OrganizationId == organizationId)
                .ToListAsync());
        }

        await using (var verify = fixture.CreateScope(fixture.Administrator.Id, organizationId))
        {
            Assert.True(await verify.Db.Organizations.AnyAsync(
                item => item.OrganizationId == organizationId));
            Assert.True(await verify.Db.PlatformAuditEvents.AnyAsync(
                item => item.SubjectId == organizationId
                    && item.ActionCode == "platform.organization.created"));
            Assert.True(await verify.Db.OrganizationAuditEvents.AnyAsync(
                item => item.OrganizationId == organizationId
                    && item.ActionCode == "organization.created"));
        }
    }

    [Fact]
    public async Task OrganizationAndAuditRowsRollbackTogetherWhenTransactionIsNotCommitted()
    {
        var organizationId = Guid.NewGuid();
        await using (var scope = fixture.CreateScope(fixture.Administrator.Id, organizationId))
        {
            scope.TenantContext.SetValidatedOrganization(organizationId);
            await using var transaction = await scope.Db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable);
            scope.Db.Organizations.Add(new Organization
            {
                OrganizationId = organizationId,
                LegalName = "Rolled back organization",
                TimeZoneId = "UTC",
                Status = OrganizationStatus.PendingSetup,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            scope.Db.PlatformAuditEvents.Add(new PlatformAuditEvent
            {
                AuditEventId = Guid.NewGuid(),
                ActorUserId = fixture.Administrator.Id,
                ActionCode = "platform.organization.created",
                SubjectType = nameof(Organization),
                SubjectId = organizationId,
                OccurredAtUtc = DateTime.UtcNow
            });
            scope.Db.OrganizationAuditEvents.Add(new OrganizationAuditEvent
            {
                AuditEventId = Guid.NewGuid(),
                OrganizationId = organizationId,
                ActorUserId = fixture.Administrator.Id,
                ActionCode = "organization.created",
                SubjectType = nameof(Organization),
                SubjectId = organizationId,
                OccurredAtUtc = DateTime.UtcNow
            });
            await scope.Db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        await using var verify = fixture.CreateScope(fixture.Administrator.Id, organizationId);
        Assert.False(await verify.Db.Organizations.AnyAsync(
            item => item.OrganizationId == organizationId));
        Assert.False(await verify.Db.PlatformAuditEvents.AnyAsync(
            item => item.SubjectId == organizationId));
        Assert.False(await verify.Db.OrganizationAuditEvents.AnyAsync(
            item => item.OrganizationId == organizationId));
    }

    [Fact]
    public async Task OrganizationAuditWriteForAnotherTenantIsBlockedByRls()
    {
        var organizationId = fixture.A.OrganizationId;
        await using var scope = fixture.CreateScope(
            fixture.Administrator.Id,
            fixture.B.OrganizationId);
        scope.Db.OrganizationAuditEvents.Add(new OrganizationAuditEvent
        {
            AuditEventId = Guid.NewGuid(),
            OrganizationId = organizationId,
            ActorUserId = fixture.Administrator.Id,
            ActionCode = "organization.cross-tenant-test",
            SubjectType = nameof(Organization),
            SubjectId = organizationId,
            OccurredAtUtc = DateTime.UtcNow
        });

        await RlsAssert.BlockedAsync(() => scope.Db.SaveChangesAsync());
    }
}
