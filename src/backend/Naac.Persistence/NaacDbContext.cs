using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Naac.Persistence.Entities;

namespace Naac.Persistence;

public sealed class NaacDbContext(DbContextOptions<NaacDbContext> options)
    : IdentityUserContext<NaacUser, Guid>(options)
{
    public DbSet<OrganizationMembership> OrganizationMemberships => Set<OrganizationMembership>();
    public DbSet<OrganizationRole> OrganizationRoles => Set<OrganizationRole>();
    public DbSet<OrganizationRolePermission> OrganizationRolePermissions => Set<OrganizationRolePermission>();
    public DbSet<MembershipRoleAssignment> MembershipRoleAssignments => Set<MembershipRoleAssignment>();
    public DbSet<OrganizationAuditEvent> OrganizationAuditEvents => Set<OrganizationAuditEvent>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<PlatformCity> PlatformCities => Set<PlatformCity>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<RoleTemplate> RoleTemplates => Set<RoleTemplate>();
    public DbSet<RoleTemplatePermission> RoleTemplatePermissions => Set<RoleTemplatePermission>();
    public DbSet<UserPlatformRoleTemplateAssignment> UserPlatformRoleTemplateAssignments =>
        Set<UserPlatformRoleTemplateAssignment>();
    public DbSet<Restaurant> Restaurants => Set<Restaurant>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<BranchCityHistory> BranchCityHistory => Set<BranchCityHistory>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Conventions.Replace<ForeignKeyIndexConvention>(services =>
            new NaacForeignKeyIndexConvention(services.GetRequiredService<ProviderConventionSetBuilderDependencies>()));
    }

    private sealed class NaacForeignKeyIndexConvention(ProviderConventionSetBuilderDependencies dependencies)
        : ForeignKeyIndexConvention(dependencies)
    {
        protected override IConventionIndex? CreateIndex(IReadOnlyList<IConventionProperty> properties,
            bool unique, IConventionEntityTypeBuilder entityTypeBuilder)
        {
            // NAAC-020A-FIX-01 adds only the actor constraint to the existing history table.
            if (entityTypeBuilder.Metadata.ClrType == typeof(BranchCityHistory)
                && properties is [{ Name: nameof(Entities.BranchCityHistory.ChangedByUserId) }])
            {
                return null;
            }

            return base.CreateIndex(properties, unique, entityTypeBuilder);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(NaacDbContext).Assembly);
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            modelBuilder.Entity<OrganizationAuditEvent>()
                .Property(auditEvent => auditEvent.DetailsJson)
                .HasColumnType("TEXT");
        }
    }
}
