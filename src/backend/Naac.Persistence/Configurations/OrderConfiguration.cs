using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrderConfiguration :
    IEntityTypeConfiguration<Customer>,
    IEntityTypeConfiguration<CustomerConsent>,
    IEntityTypeConfiguration<BranchOrderCounter>,
    IEntityTypeConfiguration<Order>,
    IEntityTypeConfiguration<OrderLine>,
    IEntityTypeConfiguration<OrderLineModifier>,
    IEntityTypeConfiguration<OrderStatusHistory>,
    IEntityTypeConfiguration<OrderLineStatusHistory>,
    IEntityTypeConfiguration<OrderDiscount>,
    IEntityTypeConfiguration<OrderDiscountHistory>
{
    public void Configure(EntityTypeBuilder<Customer> b)
    {
        b.ToTable("Customer", t =>
        {
            t.HasCheckConstraint("CK_Customer_DisplayName", "TRIM([DisplayName]) <> ''");
            t.HasCheckConstraint("CK_Customer_Status", "[Status] IN (1,2)");
        });
        b.HasKey(x => x.CustomerId);
        b.HasAlternateKey(x => new { x.OrganizationId, x.CustomerId });
        b.Property(x => x.DisplayName).HasMaxLength(160);
        b.Property(x => x.Email).HasMaxLength(254);
        b.Property(x => x.PhoneE164).IsUnicode(false).HasMaxLength(16);
        b.Property(x => x.Status).HasDefaultValue(CustomerStatus.Active);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.Status, x.DisplayName, x.CustomerId });
    }

    public void Configure(EntityTypeBuilder<CustomerConsent> b)
    {
        b.ToTable("CustomerConsent", t =>
        {
            t.HasCheckConstraint("CK_CustomerConsent_Purpose", "[Purpose] IN (1,2)");
            t.HasCheckConstraint("CK_CustomerConsent_Action", "[Action] IN (1,2)");
            t.HasCheckConstraint("CK_CustomerConsent_Channel", "[Channel] IN (1,2,3)");
            t.HasCheckConstraint("CK_CustomerConsent_PolicyVersion", "TRIM([PolicyVersion]) <> ''");
        });
        b.HasKey(x => x.CustomerConsentId);
        b.Property(x => x.PolicyVersion).HasMaxLength(40);
        b.Property(x => x.RecordedAtUtc).HasPrecision(3);
        b.HasOne<Customer>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.CustomerId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.CustomerId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.CustomerId, x.Purpose, x.RecordedAtUtc })
            .IsDescending(false, false, false, true);
    }

    public void Configure(EntityTypeBuilder<BranchOrderCounter> b)
    {
        b.ToTable("BranchOrderCounter", t =>
            t.HasCheckConstraint("CK_BranchOrderCounter_NextOrderNumber", "[NextOrderNumber] > 0"));
        b.HasKey(x => new { x.OrganizationId, x.BranchId });
        b.Property(x => x.NextOrderNumber).HasDefaultValue(1L);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.BranchId })
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<Order> b)
    {
        b.ToTable("Order", t =>
        {
            t.HasCheckConstraint("CK_Order_Channel", "[Channel] IN (1,2)");
            t.HasCheckConstraint("CK_Order_Status", "[Status] IN (1,2,3,4)");
            t.HasCheckConstraint("CK_Order_PaymentStatus", "[PaymentStatus] IN (1,2,3)");
            t.HasCheckConstraint("CK_Order_CurrencyCode", "[CurrencyCode] = 'COP'");
            t.HasCheckConstraint("CK_Order_Amounts",
                "[SubtotalAmount] >= 0 AND [DiscountAmount] >= 0 AND [TotalAmount] >= 0 "
                + "AND [TotalAmount] + [DiscountAmount] = [SubtotalAmount]");
        });
        b.HasKey(x => x.OrderId);
        b.HasAlternateKey(x => new { x.OrganizationId, x.OrderId });
        b.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.OrderId });
        b.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId });
        b.Property(x => x.Channel).HasColumnType("tinyint");
        b.Property(x => x.Status).HasDefaultValue(OrderStatus.Open);
        b.Property(x => x.PaymentStatus).HasDefaultValue(OrderPaymentStatus.Unpaid);
        b.Property(x => x.CurrencyCode).HasColumnType("char(3)").HasDefaultValue("COP");
        b.Property(x => x.SubtotalAmount).HasPrecision(19, 2).HasDefaultValue(0m);
        b.Property(x => x.DiscountAmount).HasPrecision(19, 2).HasDefaultValue(0m);
        b.Property(x => x.TotalAmount).HasPrecision(19, 2).HasDefaultValue(0m);
        b.Property(x => x.Note).HasMaxLength(500);
        b.Property(x => x.RequestHash).HasColumnType("binary(32)");
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Branch>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Customer>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.CustomerId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.CustomerId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.OrderNumber }).IsUnique();
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.CreatedByUserId, x.IdempotencyKey })
            .IsUnique();
    }

    public void Configure(EntityTypeBuilder<OrderLine> b)
    {
        b.ToTable("OrderLine", t =>
        {
            t.HasCheckConstraint("CK_OrderLine_Quantity", "[Quantity] BETWEEN 1 AND 999");
            t.HasCheckConstraint("CK_OrderLine_Amounts",
                "[UnitAmount] >= 0 AND [LineTotalAmount] >= 0");
            t.HasCheckConstraint("CK_OrderLine_Status", "[Status] IN (1,2,3,4,5,6)");
        });
        b.HasKey(x => x.OrderLineId);
        b.HasAlternateKey(x => new { x.OrganizationId, x.OrderId, x.OrderLineId });
        b.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId });
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId
        });
        b.Property(x => x.ProductNameSnapshot).HasMaxLength(160);
        b.Property(x => x.VariantNameSnapshot).HasMaxLength(160);
        b.Property(x => x.UnitAmount).HasPrecision(19, 2);
        b.Property(x => x.LineTotalAmount).HasPrecision(19, 2);
        b.Property(x => x.Note).HasMaxLength(500);
        b.Property(x => x.Status).HasDefaultValue(OrderLineStatus.Open);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.HasOne<Order>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ProductVariant>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ProductVariantId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ProductVariantId })
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<OrderLineModifier> b)
    {
        b.ToTable("OrderLineModifier", t =>
            t.HasCheckConstraint("CK_OrderLineModifier_UnitAmount", "[UnitAmount] >= 0"));
        b.HasKey(x => x.OrderLineModifierId);
        b.Property(x => x.GroupNameSnapshot).HasMaxLength(120);
        b.Property(x => x.OptionNameSnapshot).HasMaxLength(120);
        b.Property(x => x.UnitAmount).HasPrecision(19, 2);
        b.HasOne<OrderLine>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ProductModifierGroup>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ModifierGroupId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ProductId, x.ModifierGroupId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ModifierOption>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId, x.ModifierOptionId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.ModifierGroupId, x.ModifierOptionId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new
            {
                x.OrganizationId, x.RestaurantId, x.OrderId, x.OrderLineId, x.ModifierGroupId,
                x.ModifierOptionId
            })
            .IsUnique();
    }

    public void Configure(EntityTypeBuilder<OrderStatusHistory> b)
    {
        b.ToTable("OrderStatusHistory", t =>
        {
            t.HasCheckConstraint("CK_OrderStatusHistory_Status", """
                (([FromStatus] IS NULL AND [ToStatus] = 1)
                 OR ([FromStatus] IS NOT NULL AND [FromStatus] IN (1,2,3,4)))
                AND [ToStatus] IN (1,2,3,4)
                """);
            t.HasCheckConstraint("CK_OrderStatusHistory_CancellationReason", """
                ([ToStatus] <> 4 OR
                 ([ReasonCode] IS NOT NULL AND [ReasonCode] COLLATE Latin1_General_100_BIN2 IN
                    ('CUSTOMER_REQUEST','DUPLICATE_ORDER','ITEM_UNAVAILABLE','ORDER_ENTRY_ERROR',
                     'PAYMENT_ISSUE','OPERATIONAL_ISSUE','RESTAURANT_DELIVERY_ERROR','SAFETY_OR_FRAUD','OTHER')
                  AND ([ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> '')))
                """);
        });
        b.HasKey(x => x.OrderStatusHistoryId);
        ConfigureHistory(b.Property(x => x.ReasonCode), b.Property(x => x.ReasonText), b.Property(x => x.ChangedAtUtc));
        b.HasOne<Order>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.OrderId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ChangedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.OrderId, x.ChangedAtUtc });
    }

    public void Configure(EntityTypeBuilder<OrderLineStatusHistory> b)
    {
        b.ToTable("OrderLineStatusHistory", t =>
        {
            t.HasCheckConstraint("CK_OrderLineStatusHistory_Status", """
                (([FromStatus] IS NULL AND [ToStatus] = 1)
                 OR ([FromStatus] IS NOT NULL AND [FromStatus] IN (1,2,3,4,5,6)))
                AND [ToStatus] IN (1,2,3,4,5,6)
                """);
            t.HasCheckConstraint("CK_OrderLineStatusHistory_CancellationReason", """
                ([ToStatus] <> 6 OR
                 ([ReasonCode] IS NOT NULL AND [ReasonCode] COLLATE Latin1_General_100_BIN2 IN
                    ('CUSTOMER_REQUEST','DUPLICATE_ORDER','ITEM_UNAVAILABLE','ORDER_ENTRY_ERROR',
                     'PAYMENT_ISSUE','OPERATIONAL_ISSUE','RESTAURANT_DELIVERY_ERROR','SAFETY_OR_FRAUD','OTHER')
                  AND ([ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> '')))
                """);
        });
        b.HasKey(x => x.OrderLineStatusHistoryId);
        ConfigureHistory(b.Property(x => x.ReasonCode), b.Property(x => x.ReasonText), b.Property(x => x.ChangedAtUtc));
        b.HasOne<OrderLine>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.OrderId, x.OrderLineId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.OrderId, x.OrderLineId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ChangedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.OrderId, x.OrderLineId, x.ChangedAtUtc });
    }

    public void Configure(EntityTypeBuilder<OrderDiscount> b)
    {
        b.ToTable("OrderDiscount", t =>
        {
            t.HasCheckConstraint("CK_OrderDiscount_Percentage", "[Percentage] > 0 AND [Percentage] <= 100");
        });
        b.HasKey(x => x.OrderDiscountId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderDiscountId
        });
        b.Property(x => x.Percentage).HasPrecision(7, 4);
        b.Property(x => x.IsActive).HasDefaultValue(true);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Order>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OrderLine>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .IsUnique()
            .HasFilter("[IsActive] = 1 AND [OrderLineId] IS NULL");
        b.HasIndex(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId
            })
            .IsUnique()
            .HasFilter("[IsActive] = 1 AND [OrderLineId] IS NOT NULL");
    }

    public void Configure(EntityTypeBuilder<OrderDiscountHistory> b)
    {
        b.ToTable("OrderDiscountHistory", t =>
        {
            t.HasCheckConstraint("CK_OrderDiscountHistory_Event", """
                ([EventType] = 1 AND [PreviousPercentage] IS NULL
                    AND [NewPercentage] > 0 AND [NewPercentage] <= 100)
                OR ([EventType] = 2 AND [PreviousPercentage] > 0
                    AND [PreviousPercentage] <= 100 AND [NewPercentage] > 0 AND [NewPercentage] <= 100)
                OR ([EventType] = 3 AND [PreviousPercentage] > 0
                    AND [PreviousPercentage] <= 100 AND [NewPercentage] IS NULL)
                """);
        });
        b.HasKey(x => x.OrderDiscountHistoryId);
        b.Property(x => x.EventType).HasColumnType("tinyint");
        b.Property(x => x.PreviousPercentage).HasPrecision(7, 4);
        b.Property(x => x.NewPercentage).HasPrecision(7, 4);
        b.Property(x => x.DiscountAmountDelta).HasPrecision(19, 2);
        b.Property(x => x.OccurredAtUtc).HasPrecision(3);
        b.HasOne<Order>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OrderDiscount>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderDiscountId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderDiscountId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OrderLine>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId, x.OrderLineId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.OrderId, x.OccurredAtUtc });
    }

    private static void ConfigureHistory(
        PropertyBuilder<string?> reasonCode,
        PropertyBuilder<string?> reasonText,
        PropertyBuilder<DateTime> changedAt)
    {
        reasonCode.IsUnicode(false).HasMaxLength(40);
        reasonText.HasMaxLength(500);
        changedAt.HasPrecision(3);
    }
}
