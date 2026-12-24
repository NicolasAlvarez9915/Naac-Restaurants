using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC013A_TenantRowLevelSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Execute(migrationBuilder, "CREATE SCHEMA [Security] AUTHORIZATION [dbo]");

            // Missing or malformed values become NULL, which never equals an OrganizationId.
            Execute(migrationBuilder, """
                CREATE FUNCTION [Security].[fn_TenantAccess](@OrganizationId uniqueidentifier)
                RETURNS TABLE
                WITH SCHEMABINDING
                AS
                RETURN SELECT 1 AS [IsAllowed]
                WHERE @OrganizationId = TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N'NaacOrganizationId'))
                """);

            // Without an organization, users can only read their own memberships to choose one.
            // The raw NULL check keeps a malformed organization from enabling that mode.
            Execute(migrationBuilder, """
                CREATE FUNCTION [Security].[fn_MembershipReadAccess](
                    @UserId uniqueidentifier,
                    @OrganizationId uniqueidentifier)
                RETURNS TABLE
                WITH SCHEMABINDING
                AS
                RETURN SELECT 1 AS [IsAllowed]
                WHERE @OrganizationId = TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N'NaacOrganizationId'))
                    OR (SESSION_CONTEXT(N'NaacOrganizationId') IS NULL
                        AND @UserId = TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N'NaacUserId')))
                """);

            // OrganizationRolePermission has no OrganizationId, so its role determines the tenant.
            Execute(migrationBuilder, """
                CREATE FUNCTION [Security].[fn_RolePermissionAccess](@RoleId uniqueidentifier)
                RETURNS TABLE
                WITH SCHEMABINDING
                AS
                RETURN SELECT 1 AS [IsAllowed]
                FROM [dbo].[OrganizationRole] AS [role]
                WHERE [role].[RoleId] = @RoleId
                    AND [role].[OrganizationId]
                        = TRY_CONVERT(uniqueidentifier, SESSION_CONTEXT(N'NaacOrganizationId'))
                """);

            // Membership writes use the strict predicate: the read-only selector mode must not let a
            // user create, change or delete memberships.
            Execute(migrationBuilder, """
                CREATE SECURITY POLICY [Security].[TenantIsolationPolicy]
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Restaurant],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Restaurant] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Restaurant] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Branch],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Branch] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[Branch] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[BranchCityHistory],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[BranchCityHistory] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[BranchCityHistory] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationRole],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationRole] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationRole] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_RolePermissionAccess]([RoleId]) ON [dbo].[OrganizationRolePermission],
                ADD BLOCK PREDICATE [Security].[fn_RolePermissionAccess]([RoleId]) ON [dbo].[OrganizationRolePermission] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_RolePermissionAccess]([RoleId]) ON [dbo].[OrganizationRolePermission] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[MembershipRoleAssignment],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[MembershipRoleAssignment] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[MembershipRoleAssignment] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationAuditEvent],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationAuditEvent] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationAuditEvent] AFTER UPDATE,
                ADD FILTER PREDICATE [Security].[fn_MembershipReadAccess]([UserId], [OrganizationId]) ON [dbo].[OrganizationMembership],
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationMembership] AFTER INSERT,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationMembership] AFTER UPDATE,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationMembership] BEFORE UPDATE,
                ADD BLOCK PREDICATE [Security].[fn_TenantAccess]([OrganizationId]) ON [dbo].[OrganizationMembership] BEFORE DELETE
                WITH (STATE = ON, SCHEMABINDING = ON)
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP SECURITY POLICY [Security].[TenantIsolationPolicy];");
            migrationBuilder.Sql("DROP FUNCTION [Security].[fn_RolePermissionAccess];");
            migrationBuilder.Sql("DROP FUNCTION [Security].[fn_MembershipReadAccess];");
            migrationBuilder.Sql("DROP FUNCTION [Security].[fn_TenantAccess];");
            migrationBuilder.Sql("DROP SCHEMA [Security];");
        }

        // These statements must start their own batch, also inside idempotent migration scripts.
        private static void Execute(MigrationBuilder migrationBuilder, string sql) =>
            migrationBuilder.Sql($"EXEC(N'{sql.Replace("'", "''")}');");
    }
}