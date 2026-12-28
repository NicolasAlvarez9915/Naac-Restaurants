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
    public DbSet<PlatformAuditEvent> PlatformAuditEvents => Set<PlatformAuditEvent>();
    public DbSet<PlatformAdminInvitation> PlatformAdminInvitations => Set<PlatformAdminInvitation>();
    public DbSet<OrganizationAdminInvitation> OrganizationAdminInvitations =>
        Set<OrganizationAdminInvitation>();
    public DbSet<OrganizationAdminInvitationTokenLookup> OrganizationAdminInvitationTokenLookups =>
        Set<OrganizationAdminInvitationTokenLookup>();
    public DbSet<OrganizationStaffInvitation> OrganizationStaffInvitations =>
        Set<OrganizationStaffInvitation>();
    public DbSet<OrganizationStaffInvitationTokenLookup> OrganizationStaffInvitationTokenLookups =>
        Set<OrganizationStaffInvitationTokenLookup>();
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
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<ModifierGroup> ModifierGroups => Set<ModifierGroup>();
    public DbSet<ModifierOption> ModifierOptions => Set<ModifierOption>();
    public DbSet<ProductModifierGroup> ProductModifierGroups => Set<ProductModifierGroup>();
    public DbSet<BranchProduct> BranchProducts => Set<BranchProduct>();
    public DbSet<BranchPrice> BranchPrices => Set<BranchPrice>();
    public DbSet<BranchModifierOptionPrice> BranchModifierOptionPrices => Set<BranchModifierOptionPrice>();
    public DbSet<UnitOfMeasure> UnitsOfMeasure => Set<UnitOfMeasure>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<InventoryItemUnit> InventoryItemUnits => Set<InventoryItemUnit>();
    public DbSet<ProductInventoryTracking> ProductInventoryTrackings => Set<ProductInventoryTracking>();
    public DbSet<InventoryRecipe> InventoryRecipes => Set<InventoryRecipe>();
    public DbSet<InventoryRecipeLine> InventoryRecipeLines => Set<InventoryRecipeLine>();
    public DbSet<InventoryBalance> InventoryBalances => Set<InventoryBalance>();
    public DbSet<InventoryMovement> InventoryMovements => Set<InventoryMovement>();
    public DbSet<InventoryTransfer> InventoryTransfers => Set<InventoryTransfer>();
    public DbSet<InventoryTransferLine> InventoryTransferLines => Set<InventoryTransferLine>();
    public DbSet<InventoryTransferStatusHistory> InventoryTransferStatusHistory => Set<InventoryTransferStatusHistory>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerConsent> CustomerConsents => Set<CustomerConsent>();
    public DbSet<BranchOrderCounter> BranchOrderCounters => Set<BranchOrderCounter>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<OrderLineModifier> OrderLineModifiers => Set<OrderLineModifier>();
    public DbSet<OrderStatusHistory> OrderStatusHistory => Set<OrderStatusHistory>();
    public DbSet<OrderLineStatusHistory> OrderLineStatusHistory => Set<OrderLineStatusHistory>();
    public DbSet<OrderDeliveryCorrection> OrderDeliveryCorrections => Set<OrderDeliveryCorrection>();
    public DbSet<OrderDiscount> OrderDiscounts => Set<OrderDiscount>();
    public DbSet<OrderDiscountHistory> OrderDiscountHistory => Set<OrderDiscountHistory>();
    public DbSet<KitchenStation> KitchenStations => Set<KitchenStation>();
    public DbSet<KitchenRoute> KitchenRoutes => Set<KitchenRoute>();
    public DbSet<KitchenRound> KitchenRounds => Set<KitchenRound>();
    public DbSet<KitchenTicket> KitchenTickets => Set<KitchenTicket>();
    public DbSet<KitchenTicketLine> KitchenTicketLines => Set<KitchenTicketLine>();
    public DbSet<OrderLineInventoryReservation> OrderLineInventoryReservations =>
        Set<OrderLineInventoryReservation>();
    public DbSet<OrderLineInventoryReservationHistory> OrderLineInventoryReservationHistory =>
        Set<OrderLineInventoryReservationHistory>();
    public DbSet<DiningTable> DiningTables => Set<DiningTable>();
    public DbSet<DiningTableStatusHistory> DiningTableStatusHistory => Set<DiningTableStatusHistory>();
    public DbSet<TableSession> TableSessions => Set<TableSession>();
    public DbSet<TableSessionOrder> TableSessionOrders => Set<TableSessionOrder>();
    public DbSet<TableSessionHistory> TableSessionHistory => Set<TableSessionHistory>();
    public DbSet<TableBill> TableBills => Set<TableBill>();
    public DbSet<TableBillLine> TableBillLines => Set<TableBillLine>();
    public DbSet<TableBillLineHistory> TableBillLineHistory => Set<TableBillLineHistory>();
    public DbSet<CashRegister> CashRegisters => Set<CashRegister>();
    public DbSet<CashSession> CashSessions => Set<CashSession>();
    public DbSet<CashMovement> CashMovements => Set<CashMovement>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<PaymentRefund> PaymentRefunds => Set<PaymentRefund>();
    public DbSet<PaymentRefundAllocation> PaymentRefundAllocations => Set<PaymentRefundAllocation>();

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
            // Catalog, inventory, order, kitchen, table, and financial entries define indexes explicitly.
            if (typeof(ICatalogEntry).IsAssignableFrom(entityTypeBuilder.Metadata.ClrType)
                || typeof(IInventoryEntry).IsAssignableFrom(entityTypeBuilder.Metadata.ClrType)
                || typeof(IOrderEntry).IsAssignableFrom(entityTypeBuilder.Metadata.ClrType)
                || typeof(IKitchenEntry).IsAssignableFrom(entityTypeBuilder.Metadata.ClrType)
                || typeof(ITableEntry).IsAssignableFrom(entityTypeBuilder.Metadata.ClrType)
                || typeof(IFinancialEntry).IsAssignableFrom(entityTypeBuilder.Metadata.ClrType))
            {
                return null;
            }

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
            modelBuilder.Entity<PlatformAuditEvent>()
                .Property(auditEvent => auditEvent.DetailsJson)
                .HasColumnType("TEXT");
        }
    }
}
