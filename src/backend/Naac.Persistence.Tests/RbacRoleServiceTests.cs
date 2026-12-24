using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class RbacRoleServiceTests
{
    private static readonly Guid OrganizationAdminTemplateId =
        Guid.Parse("012A0000-0000-5000-8000-000000000002");
    private static readonly Guid RestaurantAdminTemplateId =
        Guid.Parse("012A0000-0000-5000-8000-000000000003");
    private static readonly Guid BranchAdminTemplateId =
        Guid.Parse("012A0000-0000-5000-8000-000000000004");
    private static readonly Guid PlatformAdminTemplateId =
        Guid.Parse("012A0000-0000-5000-8000-000000000001");
    private static readonly Guid AuditorTemplateId =
        Guid.Parse("012A0000-0000-5000-8000-000000000010");

    [Fact]
    public async Task CloneCopiesTemplateFieldsAndGrantsWithoutSharingMutableData()
    {
        await using var database = await TestDatabase.CreateAsync();
        var actor = NewUser();
        var organizationA = NewOrganization("Organization A");
        var organizationB = NewOrganization("Organization B");
        database.Context.Users.Add(actor);
        database.Context.Organizations.AddRange(organizationA, organizationB);
        await database.Context.SaveChangesAsync();

        var service = new RbacRoleService(database.Context);
        var firstClone = await service.CloneRoleTemplateAsync(
            OrganizationAdminTemplateId,
            organizationA.OrganizationId,
            actor.Id);
        var secondClone = await service.CloneRoleTemplateAsync(
            OrganizationAdminTemplateId,
            organizationB.OrganizationId,
            actor.Id);

        Assert.Equal("organization-admin", firstClone.Code);
        Assert.Equal("Administrador de organización", firstClone.Name);
        Assert.Null(firstClone.Description);
        Assert.Equal((byte)2, firstClone.AllowedScopeMask);
        Assert.Equal(OrganizationAdminTemplateId, firstClone.ClonedFromTemplateId);
        Assert.Equal(9, firstClone.Permissions.Count);
        var expectedGrantKeys = await database.Context.RoleTemplatePermissions
            .Where(grant => grant.RoleTemplateId == OrganizationAdminTemplateId)
            .Select(grant => grant.PermissionKey)
            .OrderBy(key => key)
            .ToArrayAsync();
        Assert.Equal(
            expectedGrantKeys,
            firstClone.Permissions.Select(grant => grant.PermissionKey).OrderBy(key => key));

        firstClone.Name = "Customized name";
        database.Context.OrganizationRolePermissions.Remove(firstClone.Permissions.First());
        await database.Context.SaveChangesAsync();

        var template = await database.Context.RoleTemplates
            .Include(item => item.RoleTemplatePermissions)
            .SingleAsync(item => item.RoleTemplateId == OrganizationAdminTemplateId);
        var unchangedClone = await database.Context.OrganizationRoles
            .Include(role => role.Permissions)
            .SingleAsync(role => role.RoleId == secondClone.RoleId);
        var customizedClone = await database.Context.OrganizationRoles
            .Include(role => role.Permissions)
            .SingleAsync(role => role.RoleId == firstClone.RoleId);

        Assert.Equal("organization-admin", template.Code);
        Assert.Equal("Administrador de organización", template.Name);
        Assert.Equal(9, template.RoleTemplatePermissions.Count);
        Assert.Equal("organization-admin", unchangedClone.Code);
        Assert.Equal("Administrador de organización", unchangedClone.Name);
        Assert.Equal(9, unchangedClone.Permissions.Count);
        Assert.Equal("Customized name", customizedClone.Name);
        Assert.Equal(8, customizedClone.Permissions.Count);
        Assert.Equal(2, await database.Context.OrganizationAuditEvents.CountAsync());
    }

    [Fact]
    public async Task MembershipAssignmentsRejectInvalidScopesForeignResourcesDuplicatesAndOverlaps()
    {
        await using var database = await TestDatabase.CreateAsync();
        var now = DateTime.UtcNow;
        var user = NewUser();
        var organization = NewOrganization("Organization A");
        var foreignOrganization = NewOrganization("Organization B");
        var city = new PlatformCity
        {
            CityId = Guid.NewGuid(),
            DepartmentName = "La Guajira",
            Name = "Fonseca",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var restaurantA = NewRestaurant(organization.OrganizationId, "Restaurant A");
        var restaurantB = NewRestaurant(organization.OrganizationId, "Restaurant B");
        var foreignRestaurant = NewRestaurant(foreignOrganization.OrganizationId, "Foreign Restaurant");
        var branchA = NewBranch(organization.OrganizationId, restaurantA.RestaurantId, city.CityId);
        var branchB = NewBranch(organization.OrganizationId, restaurantB.RestaurantId, city.CityId);
        var foreignBranch = NewBranch(
            foreignOrganization.OrganizationId,
            foreignRestaurant.RestaurantId,
            city.CityId);
        var suspendedUser = NewUser();
        var membership = new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = user.Id,
            OrganizationId = organization.OrganizationId,
            Status = OrganizationMembershipStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var suspendedMembership = new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = suspendedUser.Id,
            OrganizationId = organization.OrganizationId,
            Status = OrganizationMembershipStatus.Suspended,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        database.Context.AddRange(
            user,
            suspendedUser,
            organization,
            foreignOrganization,
            city,
            restaurantA,
            restaurantB,
            foreignRestaurant,
            branchA,
            branchB,
            foreignBranch,
            membership,
            suspendedMembership);
        await database.Context.SaveChangesAsync();

        var service = new RbacRoleService(database.Context);
        var branchRole = await service.CloneRoleTemplateAsync(
            BranchAdminTemplateId,
            organization.OrganizationId,
            user.Id);
        var restaurantRole = await service.CloneRoleTemplateAsync(
            RestaurantAdminTemplateId,
            organization.OrganizationId,
            user.Id);
        var foreignBranchRole = await service.CloneRoleTemplateAsync(
            BranchAdminTemplateId,
            foreignOrganization.OrganizationId,
            user.Id);
        var auditorRole = await service.CloneRoleTemplateAsync(
            AuditorTemplateId,
            organization.OrganizationId,
            user.Id);

        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignMembershipRoleAsync(
                membership.MembershipId,
                branchRole.RoleId,
                MembershipRoleScopeType.Organization,
                user.Id,
                null,
                null));
        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignMembershipRoleAsync(
                suspendedMembership.MembershipId,
                branchRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: branchB.BranchId,
                actorUserId: user.Id));
        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignMembershipRoleAsync(
                membership.MembershipId,
                restaurantRole.RoleId,
                MembershipRoleScopeType.Restaurant,
                restaurantId: foreignRestaurant.RestaurantId,
                actorUserId: user.Id));
        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignMembershipRoleAsync(
                membership.MembershipId,
                branchRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: foreignBranch.BranchId,
                actorUserId: user.Id));
        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignMembershipRoleAsync(
                membership.MembershipId,
                foreignBranchRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: branchB.BranchId,
                actorUserId: user.Id));

        await service.AssignMembershipRoleAsync(
            membership.MembershipId,
            auditorRole.RoleId,
            MembershipRoleScopeType.Restaurant,
            restaurantId: restaurantA.RestaurantId,
            actorUserId: user.Id);
        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignMembershipRoleAsync(
                membership.MembershipId,
                branchRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: branchA.BranchId,
                actorUserId: user.Id));

        await service.AssignMembershipRoleAsync(
            membership.MembershipId,
            branchRole.RoleId,
            MembershipRoleScopeType.Branch,
            branchId: branchB.BranchId,
            actorUserId: user.Id);
        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignMembershipRoleAsync(
                membership.MembershipId,
                branchRole.RoleId,
                MembershipRoleScopeType.Branch,
                branchId: branchB.BranchId,
                actorUserId: user.Id));

        Assert.Equal(2, await database.Context.MembershipRoleAssignments.CountAsync());
        Assert.Equal(2, await database.Context.OrganizationAuditEvents
            .CountAsync(auditEvent => auditEvent.ActionCode == "rbac.assignment.granted"));
    }

    [Fact]
    public async Task PlatformAssignmentRequiresPlatformTemplateAndDoesNotCreateMembership()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = NewUser();
        var organization = NewOrganization("Organization A");
        database.Context.Users.Add(user);
        database.Context.Organizations.Add(organization);
        await database.Context.SaveChangesAsync();
        var service = new RbacRoleService(database.Context);

        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.CloneRoleTemplateAsync(PlatformAdminTemplateId, organization.OrganizationId, user.Id));
        await service.AssignPlatformRoleTemplateAsync(user.Id, PlatformAdminTemplateId);

        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignPlatformRoleTemplateAsync(user.Id, OrganizationAdminTemplateId));
        await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignPlatformRoleTemplateAsync(user.Id, PlatformAdminTemplateId));

        Assert.Equal(1, await database.Context.UserPlatformRoleTemplateAssignments.CountAsync());
        Assert.Equal(0, await database.Context.OrganizationMemberships.CountAsync());
        Assert.Equal(0, await database.Context.OrganizationRoles.CountAsync());
    }

    [Fact]
    public async Task RoleAndAssignmentChangesPersistMatchingAuditEvents()
    {
        await using var database = await TestDatabase.CreateAsync();
        var actor = NewUser();
        var member = NewUser();
        var organization = NewOrganization("Organization A");
        var membership = NewMembership(member.Id, organization.OrganizationId);
        database.Context.AddRange(actor, member, organization, membership);
        await database.Context.SaveChangesAsync();

        var permissionKeys = await database.Context.Permissions
            .Where(permission => permission.ModuleCode != "platform")
            .OrderBy(permission => permission.PermissionKey)
            .Select(permission => permission.PermissionKey)
            .Take(2)
            .ToArrayAsync();
        Assert.Equal(2, permissionKeys.Length);

        var service = new RbacRoleService(database.Context);
        var role = await service.CreateRoleAsync(
            organization.OrganizationId,
            new OrganizationRoleDefinition(
                "custom-role",
                "Custom role",
                null,
                (byte)MembershipRoleScopeType.Organization,
                [permissionKeys[0]]),
            actor.Id);
        role = await service.UpdateRoleAsync(
            organization.OrganizationId,
            role.RoleId,
            new OrganizationRoleDefinition(
                "custom-role",
                "Updated custom role",
                null,
                (byte)(MembershipRoleScopeType.Organization | MembershipRoleScopeType.Restaurant),
                [permissionKeys[1]]),
            actor.Id);
        var assignment = await service.AssignMembershipRoleAsync(
            membership.MembershipId,
            role.RoleId,
            MembershipRoleScopeType.Organization,
            actor.Id);
        await service.RevokeMembershipRoleAsync(
            organization.OrganizationId,
            membership.MembershipId,
            assignment.AssignmentId,
            actor.Id);

        var auditEvents = await database.Context.OrganizationAuditEvents
            .OrderBy(item => item.ActionCode)
            .ToListAsync();
        Assert.Equal(
            new[]
            {
                "rbac.assignment.granted",
                "rbac.assignment.revoked",
                "rbac.role.created",
                "rbac.role.updated"
            },
            auditEvents.Select(item => item.ActionCode));
        Assert.All(auditEvents, auditEvent =>
        {
            Assert.Equal(organization.OrganizationId, auditEvent.OrganizationId);
            Assert.Equal(actor.Id, auditEvent.ActorUserId);
            Assert.NotNull(auditEvent.DetailsJson);
            Assert.DoesNotContain(actor.Email!, auditEvent.DetailsJson!, StringComparison.Ordinal);
        });
        Assert.Equal(0, await database.Context.MembershipRoleAssignments.CountAsync());
        Assert.Equal(4, auditEvents.Count);

        using var updateDetails = JsonDocument.Parse(
            auditEvents.Single(item => item.ActionCode == "rbac.role.updated").DetailsJson!);
        Assert.Contains(
            updateDetails.RootElement.GetProperty("previousPermissionKeys").EnumerateArray(),
            item => item.GetString() == permissionKeys[0]);
        Assert.Contains(
            updateDetails.RootElement.GetProperty("newPermissionKeys").EnumerateArray(),
            item => item.GetString() == permissionKeys[1]);
    }

    [Fact]
    public async Task FailedAuditInsertRollsBackRoleAssignment()
    {
        await using var database = await TestDatabase.CreateAsync();
        var actor = NewUser();
        var member = NewUser();
        var organization = NewOrganization("Organization A");
        var membership = NewMembership(member.Id, organization.OrganizationId);
        var role = NewRole(
            organization.OrganizationId,
            "existing-role",
            (byte)MembershipRoleScopeType.Organization);
        database.Context.AddRange(actor, member, organization, membership, role);
        await database.Context.SaveChangesAsync();
        await RejectAuditInsertsAsync(database.Context);

        var service = new RbacRoleService(database.Context);
        await Assert.ThrowsAsync<DbUpdateException>(() =>
            service.AssignMembershipRoleAsync(
                membership.MembershipId,
                role.RoleId,
                MembershipRoleScopeType.Organization,
                actor.Id));

        Assert.Equal(0, await database.Context.MembershipRoleAssignments.CountAsync());
        Assert.Equal(0, await database.Context.OrganizationAuditEvents.CountAsync());
    }

    [Fact]
    public async Task OrganizationAdminBootstrapIsAtomicAndUsesNullAuditActor()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = NewUser();
        var organization = NewOrganization("Organization A");
        var membership = NewMembership(user.Id, organization.OrganizationId);
        database.Context.AddRange(user, organization, membership);
        await database.Context.SaveChangesAsync();

        var service = new RbacRoleService(database.Context);
        var role = await service.BootstrapOrganizationAdminAsync(
            organization.OrganizationId,
            user.Id);

        var assignment = await database.Context.MembershipRoleAssignments.SingleAsync();
        var auditEvent = await database.Context.OrganizationAuditEvents.SingleAsync();
        Assert.Equal("organization-admin", role.Code);
        Assert.Equal(MembershipRoleScopeType.Organization, assignment.ScopeType);
        Assert.Equal(role.RoleId, assignment.RoleId);
        Assert.Equal("rbac.bootstrap.organization_admin", auditEvent.ActionCode);
        Assert.Null(auditEvent.ActorUserId);
        Assert.Equal(assignment.AssignmentId, auditEvent.SubjectId);
    }

    [Fact]
    public async Task FailedBootstrapAuditLeavesNoRoleOrAssignment()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = NewUser();
        var organization = NewOrganization("Organization A");
        var membership = NewMembership(user.Id, organization.OrganizationId);
        database.Context.AddRange(user, organization, membership);
        await database.Context.SaveChangesAsync();
        await RejectAuditInsertsAsync(database.Context);

        var service = new RbacRoleService(database.Context);
        await Assert.ThrowsAsync<DbUpdateException>(() =>
            service.BootstrapOrganizationAdminAsync(organization.OrganizationId, user.Id));

        Assert.Equal(0, await database.Context.OrganizationRoles.CountAsync());
        Assert.Equal(0, await database.Context.MembershipRoleAssignments.CountAsync());
        Assert.Equal(0, await database.Context.OrganizationAuditEvents.CountAsync());
    }

    [Theory]
    [InlineData("reports.sales.read", "reports.cash.read", "orders.create")]
    [InlineData("orders.create", "orders.create", null)]
    public async Task RoleUpdateIsRejectedWhenItWouldMixAuditAndWriteInOverlappingScopes(
        string editedRoleKey,
        string otherRoleKey,
        string? addedKey)
    {
        await using var database = await TestDatabase.CreateAsync();
        var scenario = await SeedTwoRoleMembershipAsync(
            database.Context,
            editedRoleKey,
            otherRoleKey,
            overlapping: true);
        var service = new RbacRoleService(database.Context);
        string[] proposedKeys = addedKey is null
            ? ["reports.sales.read"]
            : [editedRoleKey, addedKey];

        var exception = await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.UpdateRoleAsync(
                scenario.OrganizationId,
                scenario.EditedRoleId,
                new OrganizationRoleDefinition(
                    "edited-role",
                    "Changed name",
                    null,
                    (byte)(MembershipRoleScopeType.Organization | MembershipRoleScopeType.Restaurant),
                    proposedKeys),
                scenario.ActorId));

        Assert.Equal(RbacDomainFailure.Conflict, exception.Failure);

        // A later save on the same context must not flush any part of the rejected update.
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var role = await database.Context.OrganizationRoles
            .Include(item => item.Permissions)
            .SingleAsync(item => item.RoleId == scenario.EditedRoleId);
        Assert.Equal("edited-role", role.Name);
        Assert.Equal((byte)MembershipRoleScopeType.Restaurant, role.AllowedScopeMask);
        Assert.Equal(new[] { editedRoleKey }, role.Permissions.Select(grant => grant.PermissionKey));
        Assert.Equal(0, await database.Context.OrganizationAuditEvents.CountAsync());
    }

    [Fact]
    public async Task RoleUpdateIsAllowedWhenAuditAndWriteScopesAreDisjoint()
    {
        await using var database = await TestDatabase.CreateAsync();
        var scenario = await SeedTwoRoleMembershipAsync(
            database.Context,
            "reports.sales.read",
            "reports.cash.read",
            overlapping: false);
        var service = new RbacRoleService(database.Context);

        await service.UpdateRoleAsync(
            scenario.OrganizationId,
            scenario.EditedRoleId,
            new OrganizationRoleDefinition(
                "edited-role",
                "Changed name",
                null,
                (byte)MembershipRoleScopeType.Restaurant,
                ["reports.sales.read", "orders.create"]),
            scenario.ActorId);

        database.Context.ChangeTracker.Clear();
        var role = await database.Context.OrganizationRoles
            .Include(item => item.Permissions)
            .SingleAsync(item => item.RoleId == scenario.EditedRoleId);
        Assert.Equal("Changed name", role.Name);
        Assert.Equal(
            new[] { "orders.create", "reports.sales.read" },
            role.Permissions.Select(grant => grant.PermissionKey).OrderBy(key => key));
        var auditEvent = await database.Context.OrganizationAuditEvents.SingleAsync();
        Assert.Equal("rbac.role.updated", auditEvent.ActionCode);
    }

    [Fact]
    public async Task AssignmentRejectsRoleContainingPlatformPermissions()
    {
        await using var database = await TestDatabase.CreateAsync();
        var actor = NewUser();
        var member = NewUser();
        var organization = NewOrganization("Organization A");
        var membership = NewMembership(member.Id, organization.OrganizationId);
        var role = NewRole(
            organization.OrganizationId,
            "tampered-role",
            (byte)MembershipRoleScopeType.Organization);
        role.Permissions.Add(NewGrant(role.RoleId, "platform.audit.read"));
        database.Context.AddRange(actor, member, organization, membership, role);
        await database.Context.SaveChangesAsync();
        var service = new RbacRoleService(database.Context);

        var exception = await Assert.ThrowsAsync<RbacDomainException>(() =>
            service.AssignMembershipRoleAsync(
                membership.MembershipId,
                role.RoleId,
                MembershipRoleScopeType.Organization,
                actor.Id));

        Assert.Equal(RbacDomainFailure.Conflict, exception.Failure);
        Assert.Equal(0, await database.Context.MembershipRoleAssignments.CountAsync());
        Assert.Equal(0, await database.Context.OrganizationAuditEvents.CountAsync());
    }

    /// <summary>
    /// The edited role is assigned to restaurant A; the other role is assigned to a branch of
    /// restaurant A (overlapping by inheritance) or of restaurant B (disjoint).
    /// </summary>
    private static async Task<(Guid OrganizationId, Guid ActorId, Guid EditedRoleId)> SeedTwoRoleMembershipAsync(
        NaacDbContext context,
        string editedRoleKey,
        string otherRoleKey,
        bool overlapping)
    {
        var now = DateTime.UtcNow;
        var actor = NewUser();
        var member = NewUser();
        var organization = NewOrganization("Organization A");
        var membership = NewMembership(member.Id, organization.OrganizationId);
        var city = new PlatformCity
        {
            CityId = Guid.NewGuid(),
            DepartmentName = "La Guajira",
            Name = "Fonseca",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var restaurantA = NewRestaurant(organization.OrganizationId, "Restaurant A");
        var restaurantB = NewRestaurant(organization.OrganizationId, "Restaurant B");
        var otherBranch = NewBranch(
            organization.OrganizationId,
            overlapping ? restaurantA.RestaurantId : restaurantB.RestaurantId,
            city.CityId);
        var editedRole = NewRole(
            organization.OrganizationId,
            "edited-role",
            (byte)MembershipRoleScopeType.Restaurant);
        editedRole.Permissions.Add(NewGrant(editedRole.RoleId, editedRoleKey));
        var otherRole = NewRole(
            organization.OrganizationId,
            "other-role",
            (byte)MembershipRoleScopeType.Branch);
        otherRole.Permissions.Add(NewGrant(otherRole.RoleId, otherRoleKey));

        context.AddRange(
            actor,
            member,
            organization,
            membership,
            city,
            restaurantA,
            restaurantB,
            otherBranch,
            editedRole,
            otherRole,
            new MembershipRoleAssignment
            {
                AssignmentId = Guid.NewGuid(),
                MembershipId = membership.MembershipId,
                OrganizationId = organization.OrganizationId,
                RoleId = editedRole.RoleId,
                ScopeType = MembershipRoleScopeType.Restaurant,
                RestaurantId = restaurantA.RestaurantId,
                AssignedAtUtc = now
            },
            new MembershipRoleAssignment
            {
                AssignmentId = Guid.NewGuid(),
                MembershipId = membership.MembershipId,
                OrganizationId = organization.OrganizationId,
                RoleId = otherRole.RoleId,
                ScopeType = MembershipRoleScopeType.Branch,
                BranchId = otherBranch.BranchId,
                AssignedAtUtc = now
            });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return (organization.OrganizationId, actor.Id, editedRole.RoleId);
    }

    public enum OtherAdministrator
    {
        None,
        Effective,
        RestaurantScope,
        BranchScope,
        SuspendedMembership,
        SuspendedUser,
        RoleWithoutOrganizationScope,
        RoleWithoutPermission
    }

    [Theory]
    [InlineData(OtherAdministrator.None)]
    [InlineData(OtherAdministrator.RestaurantScope)]
    [InlineData(OtherAdministrator.BranchScope)]
    [InlineData(OtherAdministrator.SuspendedMembership)]
    [InlineData(OtherAdministrator.SuspendedUser)]
    [InlineData(OtherAdministrator.RoleWithoutOrganizationScope)]
    [InlineData(OtherAdministrator.RoleWithoutPermission)]
    public async Task LastOrganizationAdministratorCannotBeRevokedOrDowngraded(OtherAdministrator other)
    {
        await using var database = await TestDatabase.CreateAsync();
        var scenario = await SeedAdministratorsAsync(database.Context, other);
        var service = new RbacRoleService(database.Context);

        foreach (var attempt in new[]
        {
            () => RevokeAdministratorAsync(service, scenario),
            () => UpdateAdministratorRoleAsync(service, scenario, 14, "orders.create"),
            () => UpdateAdministratorRoleAsync(service, scenario, 12, "roles.manage")
        })
        {
            var exception = await Assert.ThrowsAsync<RbacDomainException>(attempt);
            Assert.Equal(RbacDomainFailure.Conflict, exception.Failure);
        }

        // A later save on the same context must not flush any part of the rejected changes.
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var assignment = await database.Context.MembershipRoleAssignments
            .Include(item => item.Role)
                .ThenInclude(role => role.Permissions)
            .SingleAsync(item => item.AssignmentId == scenario.AssignmentId);
        Assert.Equal("admin-role", assignment.Role.Name);
        Assert.Equal((byte)14, assignment.Role.AllowedScopeMask);
        Assert.Equal("roles.manage", Assert.Single(assignment.Role.Permissions).PermissionKey);
        Assert.Equal(0, await database.Context.OrganizationAuditEvents.CountAsync());
    }

    [Theory]
    [InlineData("revoke", "rbac.assignment.revoked")]
    [InlineData("remove-permission", "rbac.role.updated")]
    [InlineData("remove-scope", "rbac.role.updated")]
    public async Task AdministratorCanBeRemovedWhileAnotherEffectiveOneRemains(
        string change,
        string expectedAction)
    {
        await using var database = await TestDatabase.CreateAsync();
        var scenario = await SeedAdministratorsAsync(database.Context, OtherAdministrator.Effective);
        var service = new RbacRoleService(database.Context);

        await (change switch
        {
            "revoke" => RevokeAdministratorAsync(service, scenario),
            "remove-permission" => UpdateAdministratorRoleAsync(service, scenario, 14, "orders.create"),
            _ => UpdateAdministratorRoleAsync(service, scenario, 12, "roles.manage")
        });

        var auditEvent = await database.Context.OrganizationAuditEvents.SingleAsync();
        Assert.Equal(expectedAction, auditEvent.ActionCode);
    }

    [Fact]
    public async Task SharedAdministratorRoleCanLoseOneHolderButNotItsPermission()
    {
        await using var database = await TestDatabase.CreateAsync();
        var scenario = await SeedAdministratorsAsync(database.Context, OtherAdministrator.None);
        var member = NewUser();
        var membership = NewMembership(member.Id, scenario.OrganizationId);
        database.Context.AddRange(member, membership);
        await database.Context.SaveChangesAsync();
        var service = new RbacRoleService(database.Context);
        await service.AssignMembershipRoleAsync(
            membership.MembershipId,
            scenario.RoleId,
            MembershipRoleScopeType.Organization,
            scenario.ActorId);

        await Assert.ThrowsAsync<RbacDomainException>(() =>
            UpdateAdministratorRoleAsync(service, scenario, 14, "orders.create"));
        await RevokeAdministratorAsync(service, scenario);

        var remaining = await database.Context.MembershipRoleAssignments.SingleAsync();
        Assert.Equal(membership.MembershipId, remaining.MembershipId);
    }

    [Fact]
    public async Task ChangesThatDoNotRemoveAnAdministratorAreNotBlocked()
    {
        await using var database = await TestDatabase.CreateAsync();
        var scenario = await SeedAdministratorsAsync(
            database.Context,
            OtherAdministrator.RoleWithoutPermission);
        var service = new RbacRoleService(database.Context);
        await UpdateAdministratorRoleAsync(service, scenario, 2, "roles.manage", "orders.create");

        // Without any effective administrator, unrelated revocations must still be possible.
        var administrator = await database.Context.Users.SingleAsync(user => user.Id == scenario.UserId);
        administrator.Status = NaacUserStatus.Suspended;
        await database.Context.SaveChangesAsync();
        var unrelated = await database.Context.MembershipRoleAssignments
            .SingleAsync(item => item.AssignmentId != scenario.AssignmentId);
        await service.RevokeMembershipRoleAsync(
            scenario.OrganizationId,
            unrelated.MembershipId,
            unrelated.AssignmentId,
            scenario.ActorId);

        Assert.Equal(1, await database.Context.MembershipRoleAssignments.CountAsync());
    }

    [Fact]
    public async Task ConcurrentRevocationsKeepOneAdministrator()
    {
        var path = Path.Combine(Path.GetTempPath(), $"naac-rbac-{Guid.NewGuid():N}.db");
        try
        {
            var connectionString = $"Data Source={path};Pooling=False";
            await using (var first = await TestDatabase.CreateAsync(connectionString))
            await using (var second = await TestDatabase.CreateAsync(connectionString))
            {
                var scenario = await SeedAdministratorsAsync(first.Context, OtherAdministrator.Effective);
                var other = await second.Context.MembershipRoleAssignments
                    .AsNoTracking()
                    .SingleAsync(item => item.AssignmentId != scenario.AssignmentId);

                var failures = await Task.WhenAll(
                    Task.Run(() => Record.ExceptionAsync(() =>
                        RevokeAdministratorAsync(new RbacRoleService(first.Context), scenario))),
                    Task.Run(() => Record.ExceptionAsync(() =>
                        new RbacRoleService(second.Context).RevokeMembershipRoleAsync(
                            scenario.OrganizationId,
                            other.MembershipId,
                            other.AssignmentId,
                            scenario.ActorId))));

                var failure = Assert.Single(failures, item => item is not null);
                Assert.Equal(
                    RbacDomainFailure.Conflict,
                    Assert.IsType<RbacDomainException>(failure).Failure);
                Assert.Equal(1, await first.Context.MembershipRoleAssignments.AsNoTracking().CountAsync());
                Assert.Equal(1, await first.Context.OrganizationAuditEvents.CountAsync());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Task RevokeAdministratorAsync(RbacRoleService service, AdministratorScenario scenario) =>
        service.RevokeMembershipRoleAsync(
            scenario.OrganizationId,
            scenario.MembershipId,
            scenario.AssignmentId,
            scenario.ActorId);

    private static Task UpdateAdministratorRoleAsync(
        RbacRoleService service,
        AdministratorScenario scenario,
        byte allowedScopeMask,
        params string[] permissionKeys) =>
        service.UpdateRoleAsync(
            scenario.OrganizationId,
            scenario.RoleId,
            new OrganizationRoleDefinition(
                "admin-role",
                "Changed name",
                null,
                allowedScopeMask,
                permissionKeys),
            scenario.ActorId);

    private static async Task<AdministratorScenario> SeedAdministratorsAsync(
        NaacDbContext context,
        OtherAdministrator other)
    {
        var now = DateTime.UtcNow;
        var actor = NewUser();
        var user = NewUser();
        var organization = NewOrganization("Organization A");
        var membership = NewMembership(user.Id, organization.OrganizationId);
        var role = NewRole(organization.OrganizationId, "admin-role", 14);
        role.Permissions.Add(NewGrant(role.RoleId, "roles.manage"));
        var assignment = new MembershipRoleAssignment
        {
            AssignmentId = Guid.NewGuid(),
            MembershipId = membership.MembershipId,
            OrganizationId = organization.OrganizationId,
            RoleId = role.RoleId,
            ScopeType = MembershipRoleScopeType.Organization,
            AssignedAtUtc = now
        };
        context.AddRange(actor, user, organization, membership, role, assignment);

        if (other != OtherAdministrator.None)
        {
            var otherUser = NewUser();
            var otherMembership = NewMembership(otherUser.Id, organization.OrganizationId);
            var otherRole = NewRole(
                organization.OrganizationId,
                "other-role",
                (byte)(other == OtherAdministrator.RoleWithoutOrganizationScope ? 12 : 14));
            otherRole.Permissions.Add(NewGrant(
                otherRole.RoleId,
                other == OtherAdministrator.RoleWithoutPermission ? "memberships.manage" : "roles.manage"));
            var otherAssignment = new MembershipRoleAssignment
            {
                AssignmentId = Guid.NewGuid(),
                MembershipId = otherMembership.MembershipId,
                OrganizationId = organization.OrganizationId,
                RoleId = otherRole.RoleId,
                ScopeType = MembershipRoleScopeType.Organization,
                AssignedAtUtc = now
            };
            if (other == OtherAdministrator.SuspendedMembership)
            {
                otherMembership.Status = OrganizationMembershipStatus.Suspended;
            }
            else if (other == OtherAdministrator.SuspendedUser)
            {
                otherUser.Status = NaacUserStatus.Suspended;
            }
            else if (other is OtherAdministrator.RestaurantScope or OtherAdministrator.BranchScope)
            {
                var city = new PlatformCity
                {
                    CityId = Guid.NewGuid(),
                    DepartmentName = "La Guajira",
                    Name = "Fonseca",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                var restaurant = NewRestaurant(organization.OrganizationId, "Restaurant A");
                var branch = NewBranch(organization.OrganizationId, restaurant.RestaurantId, city.CityId);
                context.AddRange(city, restaurant, branch);
                if (other == OtherAdministrator.RestaurantScope)
                {
                    otherAssignment.ScopeType = MembershipRoleScopeType.Restaurant;
                    otherAssignment.RestaurantId = restaurant.RestaurantId;
                }
                else
                {
                    otherAssignment.ScopeType = MembershipRoleScopeType.Branch;
                    otherAssignment.BranchId = branch.BranchId;
                }
            }

            context.AddRange(otherUser, otherMembership, otherRole, otherAssignment);
        }

        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return new AdministratorScenario(
            organization.OrganizationId,
            actor.Id,
            user.Id,
            membership.MembershipId,
            role.RoleId,
            assignment.AssignmentId);
    }

    private sealed record AdministratorScenario(
        Guid OrganizationId,
        Guid ActorId,
        Guid UserId,
        Guid MembershipId,
        Guid RoleId,
        Guid AssignmentId);

    private static OrganizationRolePermission NewGrant(Guid roleId, string permissionKey) => new()
    {
        RoleId = roleId,
        PermissionKey = permissionKey
    };

    private static async Task RejectAuditInsertsAsync(NaacDbContext context) =>
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER RejectOrganizationAuditInsert "
            + "BEFORE INSERT ON OrganizationAuditEvent "
            + "BEGIN SELECT RAISE(ABORT, 'audit insert rejected'); END;");

    private static Organization NewOrganization(string legalName)
    {
        var now = DateTime.UtcNow;
        return new Organization
        {
            OrganizationId = Guid.NewGuid(),
            LegalName = legalName,
            Status = OrganizationStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static OrganizationMembership NewMembership(Guid userId, Guid organizationId)
    {
        var now = DateTime.UtcNow;
        return new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organizationId,
            Status = OrganizationMembershipStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static OrganizationRole NewRole(Guid organizationId, string code, byte allowedScopeMask)
    {
        var now = DateTime.UtcNow;
        return new OrganizationRole
        {
            RoleId = Guid.NewGuid(),
            OrganizationId = organizationId,
            Code = code,
            Name = code,
            AllowedScopeMask = allowedScopeMask,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static NaacUser NewUser()
    {
        var userId = Guid.NewGuid();
        var email = $"{userId:N}@example.test";
        var now = DateTime.UtcNow;
        return new NaacUser
        {
            Id = userId,
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            DisplayName = "RBAC Test User",
            Status = NaacUserStatus.Active,
            LockoutEnabled = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static Restaurant NewRestaurant(Guid organizationId, string name)
    {
        var now = DateTime.UtcNow;
        return new Restaurant
        {
            RestaurantId = Guid.NewGuid(),
            OrganizationId = organizationId,
            Name = name,
            Status = RestaurantStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private static Branch NewBranch(Guid organizationId, Guid restaurantId, Guid cityId)
    {
        var now = DateTime.UtcNow;
        return new Branch
        {
            BranchId = Guid.NewGuid(),
            OrganizationId = organizationId,
            RestaurantId = restaurantId,
            CityId = cityId,
            Name = $"Branch {Guid.NewGuid():N}",
            Address = "Test address",
            Status = BranchStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private TestDatabase(SqliteConnection connection, NaacDbContext context)
        {
            _connection = connection;
            Context = context;
        }

        internal NaacDbContext Context { get; }

        internal static async Task<TestDatabase> CreateAsync(
            string connectionString = "Data Source=:memory:")
        {
            var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            connection.CreateFunction("NEWSEQUENTIALID", () => Guid.NewGuid().ToString("D"));
            connection.CreateFunction<string?, long>(
                "ISJSON",
                json =>
                {
                    if (json is null)
                    {
                        return 0;
                    }

                    try
                    {
                        using var document = JsonDocument.Parse(json);
                        return 1;
                    }
                    catch (JsonException)
                    {
                        return 0;
                    }
                });
            var options = new DbContextOptionsBuilder<NaacDbContext>()
                .UseSqlite(connection)
                .Options;
            var context = new NaacDbContext(options);
            await context.Database.EnsureCreatedAsync();
            return new TestDatabase(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
