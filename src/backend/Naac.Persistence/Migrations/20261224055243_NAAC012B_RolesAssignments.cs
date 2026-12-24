using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Naac.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NAAC012B_RolesAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "UQ_OrganizationMembership_Membership_Organization",
                table: "OrganizationMembership",
                columns: new[] { "MembershipId", "OrganizationId" });

            migrationBuilder.CreateTable(
                name: "OrganizationRole",
                columns: table => new
                {
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(80)", unicode: false, maxLength: 80, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    ClonedFromTemplateId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AllowedScopeMask = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationRole", x => x.RoleId);
                    table.UniqueConstraint("UQ_OrganizationRole_Role_Organization", x => new { x.RoleId, x.OrganizationId });
                    table.CheckConstraint("CK_OrganizationRole_AllowedScopeMask", "[AllowedScopeMask] IN (2, 4, 6, 8, 10, 12, 14)");
                    table.ForeignKey(
                        name: "FK_OrganizationRole_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "OrganizationId");
                    table.ForeignKey(
                        name: "FK_OrganizationRole_RoleTemplate_ClonedFromTemplateId",
                        column: x => x.ClonedFromTemplateId,
                        principalTable: "RoleTemplate",
                        principalColumn: "RoleTemplateId");
                });

            migrationBuilder.CreateTable(
                name: "UserPlatformRoleTemplateAssignment",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleTemplateId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    AssignedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserPlatformRoleTemplateAssignment", x => new { x.UserId, x.RoleTemplateId });
                    table.ForeignKey(
                        name: "FK_UserPlatformRoleTemplateAssignment_AspNetUsers_AssignedByUserId",
                        column: x => x.AssignedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_UserPlatformRoleTemplateAssignment_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_UserPlatformRoleTemplateAssignment_RoleTemplate_RoleTemplateId",
                        column: x => x.RoleTemplateId,
                        principalTable: "RoleTemplate",
                        principalColumn: "RoleTemplateId");
                });

            migrationBuilder.CreateTable(
                name: "MembershipRoleAssignment",
                columns: table => new
                {
                    AssignmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    MembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScopeType = table.Column<byte>(type: "tinyint", nullable: false),
                    RestaurantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AssignedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AssignedAtUtc = table.Column<DateTime>(type: "datetime2(3)", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MembershipRoleAssignment", x => x.AssignmentId);
                    table.CheckConstraint("CK_MembershipRoleAssignment_ScopeShape", "([ScopeType] = 2 AND [RestaurantId] IS NULL AND [BranchId] IS NULL) OR ([ScopeType] = 4 AND [RestaurantId] IS NOT NULL AND [BranchId] IS NULL) OR ([ScopeType] = 8 AND [RestaurantId] IS NULL AND [BranchId] IS NOT NULL)");
                    table.CheckConstraint("CK_MembershipRoleAssignment_ScopeType", "[ScopeType] IN (2, 4, 8)");
                    table.ForeignKey(
                        name: "FK_MembershipRoleAssignment_AspNetUsers_AssignedByUserId",
                        column: x => x.AssignedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MembershipRoleAssignment_Branch_Organization_Branch",
                        columns: x => new { x.OrganizationId, x.BranchId },
                        principalTable: "Branch",
                        principalColumns: new[] { "OrganizationId", "BranchId" });
                    table.ForeignKey(
                        name: "FK_MembershipRoleAssignment_OrganizationMembership_Membership_Organization",
                        columns: x => new { x.MembershipId, x.OrganizationId },
                        principalTable: "OrganizationMembership",
                        principalColumns: new[] { "MembershipId", "OrganizationId" });
                    table.ForeignKey(
                        name: "FK_MembershipRoleAssignment_OrganizationRole_Role_Organization",
                        columns: x => new { x.RoleId, x.OrganizationId },
                        principalTable: "OrganizationRole",
                        principalColumns: new[] { "RoleId", "OrganizationId" });
                    table.ForeignKey(
                        name: "FK_MembershipRoleAssignment_Restaurant_Organization_Restaurant",
                        columns: x => new { x.OrganizationId, x.RestaurantId },
                        principalTable: "Restaurant",
                        principalColumns: new[] { "OrganizationId", "RestaurantId" });
                });

            migrationBuilder.CreateTable(
                name: "OrganizationRolePermission",
                columns: table => new
                {
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PermissionKey = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationRolePermission", x => new { x.RoleId, x.PermissionKey });
                    table.ForeignKey(
                        name: "FK_OrganizationRolePermission_OrganizationRole_RoleId",
                        column: x => x.RoleId,
                        principalTable: "OrganizationRole",
                        principalColumn: "RoleId");
                    table.ForeignKey(
                        name: "FK_OrganizationRolePermission_Permission_PermissionKey",
                        column: x => x.PermissionKey,
                        principalTable: "Permission",
                        principalColumn: "PermissionKey");
                });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRoleAssignment_AssignedByUserId",
                table: "MembershipRoleAssignment",
                column: "AssignedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRoleAssignment_Membership_ScopeType",
                table: "MembershipRoleAssignment",
                columns: new[] { "MembershipId", "ScopeType" });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRoleAssignment_MembershipId_OrganizationId",
                table: "MembershipRoleAssignment",
                columns: new[] { "MembershipId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRoleAssignment_Organization_ScopeType",
                table: "MembershipRoleAssignment",
                columns: new[] { "OrganizationId", "ScopeType" });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRoleAssignment_OrganizationId_BranchId",
                table: "MembershipRoleAssignment",
                columns: new[] { "OrganizationId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRoleAssignment_OrganizationId_RestaurantId",
                table: "MembershipRoleAssignment",
                columns: new[] { "OrganizationId", "RestaurantId" });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipRoleAssignment_RoleId_OrganizationId",
                table: "MembershipRoleAssignment",
                columns: new[] { "RoleId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "UQ_MembershipRoleAssignment_BranchScope",
                table: "MembershipRoleAssignment",
                columns: new[] { "MembershipId", "RoleId", "OrganizationId", "BranchId" },
                unique: true,
                filter: "[ScopeType] = 8");

            migrationBuilder.CreateIndex(
                name: "UQ_MembershipRoleAssignment_OrganizationScope",
                table: "MembershipRoleAssignment",
                columns: new[] { "MembershipId", "RoleId", "OrganizationId" },
                unique: true,
                filter: "[ScopeType] = 2");

            migrationBuilder.CreateIndex(
                name: "UQ_MembershipRoleAssignment_RestaurantScope",
                table: "MembershipRoleAssignment",
                columns: new[] { "MembershipId", "RoleId", "OrganizationId", "RestaurantId" },
                unique: true,
                filter: "[ScopeType] = 4");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationRole_ClonedFromTemplateId",
                table: "OrganizationRole",
                column: "ClonedFromTemplateId");

            migrationBuilder.CreateIndex(
                name: "UQ_OrganizationRole_Organization_Code",
                table: "OrganizationRole",
                columns: new[] { "OrganizationId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationRolePermission_PermissionKey",
                table: "OrganizationRolePermission",
                column: "PermissionKey");

            migrationBuilder.CreateIndex(
                name: "IX_UserPlatformRoleTemplateAssignment_AssignedByUserId",
                table: "UserPlatformRoleTemplateAssignment",
                column: "AssignedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserPlatformRoleTemplateAssignment_RoleTemplateId",
                table: "UserPlatformRoleTemplateAssignment",
                column: "RoleTemplateId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MembershipRoleAssignment");

            migrationBuilder.DropTable(
                name: "OrganizationRolePermission");

            migrationBuilder.DropTable(
                name: "UserPlatformRoleTemplateAssignment");

            migrationBuilder.DropTable(
                name: "OrganizationRole");

            migrationBuilder.DropUniqueConstraint(
                name: "UQ_OrganizationMembership_Membership_Organization",
                table: "OrganizationMembership");
        }
    }
}
