using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Xunit;

namespace Naac.Persistence.Tests;

public sealed class RbacAssignmentsPersistenceModelTests
{
    private readonly IModel _model;

    public RbacAssignmentsPersistenceModelTests()
    {
        var options = new DbContextOptionsBuilder<NaacDbContext>()
            .UseSqlServer("Server=localhost;Database=NaacRbacAssignmentsModelTests;Trusted_Connection=True")
            .Options;

        using var context = new NaacDbContext(options);
        _model = context.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void OrganizationRoleMapsSpecifiedKeysFieldsAndConstraints()
    {
        var role = _model.FindEntityType(typeof(OrganizationRole))!;

        Assert.Equal("OrganizationRole", role.GetTableName());
        Assert.Equal(nameof(OrganizationRole.RoleId), Assert.Single(role.FindPrimaryKey()!.Properties).Name);
        Assert.Contains(role.GetKeys(), key => key.Properties.Select(property => property.Name)
            .SequenceEqual(new[] { nameof(OrganizationRole.RoleId), nameof(OrganizationRole.OrganizationId) }));
        AssertColumn(role, nameof(OrganizationRole.Code), "varchar(80)", 80);
        AssertColumn(role, nameof(OrganizationRole.Name), "nvarchar(120)", 120);
        AssertColumn(role, nameof(OrganizationRole.Description), "nvarchar(300)", 300, nullable: true);
        Assert.Equal("tinyint", role.FindProperty(nameof(OrganizationRole.AllowedScopeMask))!.GetColumnType());
        Assert.Equal(
            "NEWSEQUENTIALID()",
            role.FindProperty(nameof(OrganizationRole.RoleId))!.GetDefaultValueSql());
        AssertDateColumn(role, nameof(OrganizationRole.CreatedAtUtc));
        AssertDateColumn(role, nameof(OrganizationRole.UpdatedAtUtc));

        var codeIndex = Assert.Single(role.GetIndexes(), index =>
            index.GetDatabaseName() == "UQ_OrganizationRole_Organization_Code");
        Assert.True(codeIndex.IsUnique);
        Assert.Equal(
            new[] { nameof(OrganizationRole.OrganizationId), nameof(OrganizationRole.Code) },
            codeIndex.Properties.Select(property => property.Name));
        Assert.Contains(role.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_OrganizationRole_AllowedScopeMask"
            && constraint.Sql == "[AllowedScopeMask] IN (2, 4, 6, 8, 10, 12, 14)");
        AssertForeignKey(
            role,
            typeof(Organization),
            "FK_OrganizationRole_Organization_OrganizationId",
            new[] { nameof(OrganizationRole.OrganizationId) });
        AssertForeignKey(
            role,
            typeof(RoleTemplate),
            "FK_OrganizationRole_RoleTemplate_ClonedFromTemplateId",
            new[] { nameof(OrganizationRole.ClonedFromTemplateId) });
    }

    [Fact]
    public void OrganizationRolePermissionUsesCompositeKeyAndNoActionForeignKeys()
    {
        var grant = _model.FindEntityType(typeof(OrganizationRolePermission))!;

        Assert.Equal("OrganizationRolePermission", grant.GetTableName());
        Assert.Equal(
            new[] { nameof(OrganizationRolePermission.RoleId), nameof(OrganizationRolePermission.PermissionKey) },
            grant.FindPrimaryKey()!.Properties.Select(property => property.Name));
        AssertColumn(grant, nameof(OrganizationRolePermission.PermissionKey), "varchar(100)", 100);
        AssertForeignKey(
            grant,
            typeof(OrganizationRole),
            "FK_OrganizationRolePermission_OrganizationRole_RoleId",
            new[] { nameof(OrganizationRolePermission.RoleId) });
        AssertForeignKey(
            grant,
            typeof(Permission),
            "FK_OrganizationRolePermission_Permission_PermissionKey",
            new[] { nameof(OrganizationRolePermission.PermissionKey) });
    }

    [Fact]
    public void MembershipRoleAssignmentHasTenantCompositeForeignKeysChecksAndFilteredIndexes()
    {
        var membership = _model.FindEntityType(typeof(OrganizationMembership))!;
        Assert.Contains(membership.GetKeys(), key =>
            key.GetName() == "UQ_OrganizationMembership_Membership_Organization"
            && key.Properties.Select(property => property.Name)
                .SequenceEqual(new[]
                {
                    nameof(OrganizationMembership.MembershipId),
                    nameof(OrganizationMembership.OrganizationId)
                }));
        Assert.Contains(membership.GetIndexes(), index =>
            index.GetDatabaseName() == "UQ_OrganizationMembership_User_Organization"
            && index.IsUnique
            && index.Properties.Select(property => property.Name)
                .SequenceEqual(new[]
                {
                    nameof(OrganizationMembership.UserId),
                    nameof(OrganizationMembership.OrganizationId)
                }));

        var assignment = _model.FindEntityType(typeof(MembershipRoleAssignment))!;
        Assert.Equal("MembershipRoleAssignment", assignment.GetTableName());
        Assert.Equal(
            nameof(MembershipRoleAssignment.AssignmentId),
            Assert.Single(assignment.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(
            "NEWSEQUENTIALID()",
            assignment.FindProperty(nameof(MembershipRoleAssignment.AssignmentId))!.GetDefaultValueSql());
        AssertDateColumn(assignment, nameof(MembershipRoleAssignment.AssignedAtUtc));
        Assert.Contains(assignment.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_MembershipRoleAssignment_ScopeType"
            && constraint.Sql == "[ScopeType] IN (2, 4, 8)");
        Assert.Contains(assignment.GetCheckConstraints(), constraint =>
            constraint.Name == "CK_MembershipRoleAssignment_ScopeShape"
            && constraint.Sql
                == "([ScopeType] = 2 AND [RestaurantId] IS NULL AND [BranchId] IS NULL) OR "
                + "([ScopeType] = 4 AND [RestaurantId] IS NOT NULL AND [BranchId] IS NULL) OR "
                + "([ScopeType] = 8 AND [RestaurantId] IS NULL AND [BranchId] IS NOT NULL)");

        AssertForeignKey(
            assignment,
            typeof(OrganizationMembership),
            "FK_MembershipRoleAssignment_OrganizationMembership_Membership_Organization",
            new[]
            {
                nameof(MembershipRoleAssignment.MembershipId),
                nameof(MembershipRoleAssignment.OrganizationId)
            },
            new[]
            {
                nameof(OrganizationMembership.MembershipId),
                nameof(OrganizationMembership.OrganizationId)
            });
        AssertForeignKey(
            assignment,
            typeof(OrganizationRole),
            "FK_MembershipRoleAssignment_OrganizationRole_Role_Organization",
            new[]
            {
                nameof(MembershipRoleAssignment.RoleId),
                nameof(MembershipRoleAssignment.OrganizationId)
            },
            new[] { nameof(OrganizationRole.RoleId), nameof(OrganizationRole.OrganizationId) });
        AssertForeignKey(
            assignment,
            typeof(Restaurant),
            "FK_MembershipRoleAssignment_Restaurant_Organization_Restaurant",
            new[]
            {
                nameof(MembershipRoleAssignment.OrganizationId),
                nameof(MembershipRoleAssignment.RestaurantId)
            },
            new[] { nameof(Restaurant.OrganizationId), nameof(Restaurant.RestaurantId) });
        AssertForeignKey(
            assignment,
            typeof(Branch),
            "FK_MembershipRoleAssignment_Branch_Organization_Branch",
            new[]
            {
                nameof(MembershipRoleAssignment.OrganizationId),
                nameof(MembershipRoleAssignment.BranchId)
            },
            new[] { nameof(Branch.OrganizationId), nameof(Branch.BranchId) });

        AssertFilteredIndex(
            assignment,
            "UQ_MembershipRoleAssignment_OrganizationScope",
            "[ScopeType] = 2",
            nameof(MembershipRoleAssignment.MembershipId),
            nameof(MembershipRoleAssignment.RoleId),
            nameof(MembershipRoleAssignment.OrganizationId));
        AssertFilteredIndex(
            assignment,
            "UQ_MembershipRoleAssignment_RestaurantScope",
            "[ScopeType] = 4",
            nameof(MembershipRoleAssignment.MembershipId),
            nameof(MembershipRoleAssignment.RoleId),
            nameof(MembershipRoleAssignment.OrganizationId),
            nameof(MembershipRoleAssignment.RestaurantId));
        AssertFilteredIndex(
            assignment,
            "UQ_MembershipRoleAssignment_BranchScope",
            "[ScopeType] = 8",
            nameof(MembershipRoleAssignment.MembershipId),
            nameof(MembershipRoleAssignment.RoleId),
            nameof(MembershipRoleAssignment.OrganizationId),
            nameof(MembershipRoleAssignment.BranchId));
        Assert.Contains(assignment.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_MembershipRoleAssignment_Organization_ScopeType"
            && !index.IsUnique);
        Assert.Contains(assignment.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_MembershipRoleAssignment_Membership_ScopeType"
            && !index.IsUnique);
    }

    [Fact]
    public void PlatformRoleTemplateAssignmentIsSeparateAndUsesCompositePrimaryKey()
    {
        var assignment = _model.FindEntityType(typeof(UserPlatformRoleTemplateAssignment))!;

        Assert.Equal("UserPlatformRoleTemplateAssignment", assignment.GetTableName());
        Assert.Equal(
            new[]
            {
                nameof(UserPlatformRoleTemplateAssignment.UserId),
                nameof(UserPlatformRoleTemplateAssignment.RoleTemplateId)
            },
            assignment.FindPrimaryKey()!.Properties.Select(property => property.Name));
        AssertDateColumn(assignment, nameof(UserPlatformRoleTemplateAssignment.AssignedAtUtc));
        AssertForeignKey(
            assignment,
            typeof(NaacUser),
            "FK_UserPlatformRoleTemplateAssignment_AspNetUsers_UserId",
            new[] { nameof(UserPlatformRoleTemplateAssignment.UserId) });
        AssertForeignKey(
            assignment,
            typeof(RoleTemplate),
            "FK_UserPlatformRoleTemplateAssignment_RoleTemplate_RoleTemplateId",
            new[] { nameof(UserPlatformRoleTemplateAssignment.RoleTemplateId) });
        AssertForeignKey(
            assignment,
            typeof(NaacUser),
            "FK_UserPlatformRoleTemplateAssignment_AspNetUsers_AssignedByUserId",
            new[] { nameof(UserPlatformRoleTemplateAssignment.AssignedByUserId) });
        Assert.DoesNotContain(_model.GetEntityTypes(), entity =>
            entity.GetTableName() is "AspNetRoles" or "AspNetUserRoles");
    }

    private static void AssertColumn(
        IEntityType entity,
        string propertyName,
        string columnType,
        int maxLength,
        bool nullable = false)
    {
        var property = entity.FindProperty(propertyName)!;
        Assert.Equal(columnType, property.GetColumnType());
        Assert.Equal(maxLength, property.GetMaxLength());
        Assert.Equal(nullable, property.IsNullable);
    }

    private static void AssertDateColumn(IEntityType entity, string propertyName)
    {
        var property = entity.FindProperty(propertyName)!;
        Assert.Equal("datetime2(3)", property.GetColumnType());
        Assert.Equal("SYSUTCDATETIME()", property.GetDefaultValueSql());
    }

    private static void AssertForeignKey(
        IEntityType entity,
        Type principalType,
        string name,
        string[] foreignKeyProperties,
        string[]? principalKeyProperties = null)
    {
        var foreignKey = Assert.Single(entity.GetForeignKeys(), item =>
            item.PrincipalEntityType.ClrType == principalType
            && item.GetConstraintName() == name);
        Assert.Equal(foreignKeyProperties, foreignKey.Properties.Select(property => property.Name));
        if (principalKeyProperties is not null)
        {
            Assert.Equal(
                principalKeyProperties,
                foreignKey.PrincipalKey.Properties.Select(property => property.Name));
        }
        Assert.Equal(DeleteBehavior.NoAction, foreignKey.DeleteBehavior);
    }

    private static void AssertFilteredIndex(
        IEntityType entity,
        string name,
        string filter,
        params string[] properties)
    {
        var index = Assert.Single(entity.GetIndexes(), item => item.GetDatabaseName() == name);
        Assert.True(index.IsUnique);
        Assert.Equal(filter, index.GetFilter());
        Assert.Equal(properties, index.Properties.Select(property => property.Name));
    }
}
