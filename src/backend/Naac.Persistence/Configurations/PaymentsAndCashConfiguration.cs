using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class PaymentsAndCashConfiguration :
    IEntityTypeConfiguration<CashRegister>,
    IEntityTypeConfiguration<CashSession>,
    IEntityTypeConfiguration<CashMovement>,
    IEntityTypeConfiguration<Payment>,
    IEntityTypeConfiguration<PaymentAllocation>,
    IEntityTypeConfiguration<PaymentRefund>,
    IEntityTypeConfiguration<PaymentRefundAllocation>
{
    private const string MovementReasonCodes =
        "'PETTY_CASH_EXPENSE','CASH_IN','CASH_OUT','CHANGE_FUND','CORRECTION','OTHER'," +
        "'SALE_PAYMENT','CASH_REFUND'";
    private const string RefundReasonCodes =
        "'CUSTOMER_REQUEST','DUPLICATE_ORDER','ITEM_UNAVAILABLE','ORDER_ENTRY_ERROR'," +
        "'PAYMENT_ISSUE','OPERATIONAL_ISSUE','RESTAURANT_DELIVERY_ERROR','SAFETY_OR_FRAUD','OTHER'";

    public void Configure(EntityTypeBuilder<CashRegister> b)
    {
        b.ToTable("CashRegister", t =>
        {
            t.HasCheckConstraint("CK_CashRegister_Code", "TRIM([Code]) <> ''");
            t.HasCheckConstraint("CK_CashRegister_Name", "TRIM([Name]) <> ''");
            t.HasCheckConstraint("CK_CashRegister_Status", "[Status] IN (1,2)");
        });
        b.HasKey(x => x.CashRegisterId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.CashRegisterId
        });
        b.Property(x => x.Code).HasMaxLength(40);
        b.Property(x => x.Name).HasMaxLength(80);
        b.Property(x => x.Status).HasColumnType("tinyint").HasDefaultValue(CashRegisterStatus.Active);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Branch>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.Code })
            .IsUnique().HasDatabaseName("UQ_CashRegister_Branch_Code");
    }

    public void Configure(EntityTypeBuilder<CashSession> b)
    {
        b.ToTable("CashSession", t =>
        {
            t.HasCheckConstraint("CK_CashSession_Status", "[Status] IN (1,2)");
            t.HasCheckConstraint("CK_CashSession_OpeningAmount", "[OpeningAmount] >= 0");
            t.HasCheckConstraint("CK_CashSession_ClosingAmounts", """
                ([Status] = 1 AND [ClosingExpectedAmount] IS NULL AND [CountedAmount] IS NULL
                    AND [DifferenceAmount] IS NULL AND [DifferenceReasonCode] IS NULL
                    AND [DifferenceReasonText] IS NULL AND [ClosedAtUtc] IS NULL
                    AND [ClosedByUserId] IS NULL)
                OR
                ([Status] = 2 AND [ClosingExpectedAmount] IS NOT NULL AND [CountedAmount] IS NOT NULL
                    AND [DifferenceAmount] IS NOT NULL AND [ClosedAtUtc] IS NOT NULL
                    AND [ClosedByUserId] IS NOT NULL
                    AND [DifferenceAmount] = [CountedAmount] - [ClosingExpectedAmount]
                    AND (([DifferenceAmount] = 0 AND [DifferenceReasonCode] IS NULL
                            AND [DifferenceReasonText] IS NULL)
                        OR ([DifferenceAmount] <> 0 AND [DifferenceReasonCode] IS NOT NULL
                            AND [DifferenceReasonCode] COLLATE Latin1_General_100_BIN2 IN
                                ('COUNTING_ERROR','CHANGE_GIVEN','UNRECORDED_CASH_IN',
                                 'UNRECORDED_CASH_OUT','CASH_DAMAGE_OR_COUNTERFEIT','OTHER')
                            AND ([DifferenceReasonCode] <> 'OTHER'
                                OR TRIM(COALESCE([DifferenceReasonText],'')) <> ''))))
                """);
        });
        b.HasKey(x => x.CashSessionId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId
        });
        b.Property(x => x.Status).HasColumnType("tinyint").HasDefaultValue(CashSessionStatus.Open);
        b.Property(x => x.OpeningAmount).HasPrecision(19, 2);
        b.Property(x => x.OpenedAtUtc).HasPrecision(3);
        b.Property(x => x.ClosingExpectedAmount).HasPrecision(19, 2);
        b.Property(x => x.CountedAmount).HasPrecision(19, 2);
        b.Property(x => x.DifferenceAmount).HasPrecision(19, 2);
        b.Property(x => x.DifferenceReasonCode).HasMaxLength(40);
        b.Property(x => x.DifferenceReasonText).HasMaxLength(500);
        b.Property(x => x.ClosedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<CashRegister>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashRegisterId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashRegisterId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.OpenedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ClosedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.CashRegisterId })
            .IsUnique().HasFilter("[Status] = 1")
            .HasDatabaseName("UQ_CashSession_OpenRegister");
    }

    public void Configure(EntityTypeBuilder<Payment> b)
    {
        b.ToTable("Payment", t =>
        {
            t.HasCheckConstraint("CK_Payment_Method", "[Method] IN (1,2,3)");
            t.HasCheckConstraint("CK_Payment_Amount", "[Amount] > 0");
            t.HasCheckConstraint("CK_Payment_Destination", """
                ([OrderId] IS NOT NULL AND [TableSessionId] IS NULL AND [TableBillId] IS NULL)
                OR ([OrderId] IS NULL AND [TableSessionId] IS NOT NULL AND [TableBillId] IS NOT NULL)
                """);
            t.HasCheckConstraint("CK_Payment_CashSession", """
                ([Method] = 1 AND [CashSessionId] IS NOT NULL)
                OR ([Method] IN (2,3) AND [CashSessionId] IS NULL)
                """);
        });
        b.HasKey(x => x.PaymentId);
        b.HasAlternateKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId });
        b.Property(x => x.Method).HasColumnType("tinyint");
        b.Property(x => x.Amount).HasPrecision(19, 2);
        b.Property(x => x.ExternalReference).HasMaxLength(100);
        b.Property(x => x.RecordedAtUtc).HasPrecision(3);
        b.HasOne<Order>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TableBill>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.TableBillId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.TableBillId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CashSession>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.RecordedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.RecordedByUserId, x.IdempotencyKey })
            .IsUnique().HasDatabaseName("UQ_Payment_Idempotency");
    }

    public void Configure(EntityTypeBuilder<PaymentAllocation> b)
    {
        b.ToTable("PaymentAllocation", t =>
            t.HasCheckConstraint("CK_PaymentAllocation_Amount", "[Amount] > 0"));
        b.HasKey(x => x.PaymentAllocationId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.BranchId, x.PaymentId, x.OrderId, x.OrderLineId
        }).HasName("UQ_PaymentAllocation_Payment_OrderLine");
        b.Property(x => x.Amount).HasPrecision(19, 2);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.HasOne<Payment>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId })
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
    }

    public void Configure(EntityTypeBuilder<PaymentRefund> b)
    {
        b.ToTable("PaymentRefund", t =>
        {
            t.HasCheckConstraint("CK_PaymentRefund_Amount", "[Amount] > 0");
            t.HasCheckConstraint("CK_PaymentRefund_ReasonCode",
                "[ReasonCode] COLLATE Latin1_General_100_BIN2 IN (" + RefundReasonCodes + ")");
            t.HasCheckConstraint("CK_PaymentRefund_OtherReason",
                "[ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> ''");
        });
        b.HasKey(x => x.PaymentRefundId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentRefundId
        });
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentRefundId, x.PaymentId
        });
        b.Property(x => x.Amount).HasPrecision(19, 2);
        b.Property(x => x.ReasonCode).HasMaxLength(40);
        b.Property(x => x.ReasonText).HasMaxLength(500);
        b.Property(x => x.RefundedAtUtc).HasPrecision(3);
        b.HasOne<Payment>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CashSession>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.RefundedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.RefundedByUserId, x.IdempotencyKey })
            .IsUnique().HasDatabaseName("UQ_PaymentRefund_Idempotency");
    }

    public void Configure(EntityTypeBuilder<PaymentRefundAllocation> b)
    {
        b.ToTable("PaymentRefundAllocation", t =>
            t.HasCheckConstraint("CK_PaymentRefundAllocation_Amount", "[Amount] > 0"));
        b.HasKey(x => x.PaymentRefundAllocationId);
        b.Property(x => x.Amount).HasPrecision(19, 2);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.HasOne<PaymentRefund>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentRefundId, x.PaymentId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentRefundId, x.PaymentId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PaymentAllocation>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.BranchId, x.PaymentId, x.OrderId, x.OrderLineId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.BranchId, x.PaymentId, x.OrderId, x.OrderLineId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new
            {
                x.OrganizationId, x.BranchId, x.PaymentRefundId, x.PaymentId, x.OrderId, x.OrderLineId
            })
            .IsUnique().HasDatabaseName("UQ_PaymentRefundAllocation_Refund_OrderLine");
    }

    public void Configure(EntityTypeBuilder<CashMovement> b)
    {
        b.ToTable("CashMovement", t =>
        {
            t.HasCheckConstraint("CK_CashMovement_Direction", "[Direction] IN (1,2)");
            t.HasCheckConstraint("CK_CashMovement_ReasonCode",
                "[ReasonCode] COLLATE Latin1_General_100_BIN2 IN (" + MovementReasonCodes + ")");
            t.HasCheckConstraint("CK_CashMovement_ReferenceForm", """
                ([ReasonCode] = 'SALE_PAYMENT' AND [PaymentId] IS NOT NULL AND [RefundId] IS NULL)
                OR ([ReasonCode] = 'CASH_REFUND' AND [PaymentId] IS NULL AND [RefundId] IS NOT NULL)
                OR ([ReasonCode] NOT IN ('SALE_PAYMENT','CASH_REFUND')
                    AND [PaymentId] IS NULL AND [RefundId] IS NULL)
                """);
            t.HasCheckConstraint("CK_CashMovement_Amount", "[Amount] > 0");
            t.HasCheckConstraint("CK_CashMovement_OtherReason",
                "[ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> ''");
        });
        b.HasKey(x => x.CashMovementId);
        b.Property(x => x.Direction).HasColumnType("tinyint");
        b.Property(x => x.ReasonCode).HasMaxLength(40);
        b.Property(x => x.Amount).HasPrecision(19, 2);
        b.Property(x => x.ReasonText).HasMaxLength(500);
        b.Property(x => x.OccurredAtUtc).HasPrecision(3);
        b.HasOne<CashSession>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.CashSessionId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Payment>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PaymentRefund>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.RefundId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.PaymentRefundId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.PaymentId })
            .IsUnique().HasFilter("[PaymentId] IS NOT NULL")
            .HasDatabaseName("UQ_CashMovement_Payment");
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.RefundId })
            .IsUnique().HasFilter("[RefundId] IS NOT NULL")
            .HasDatabaseName("UQ_CashMovement_Refund");
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.ActorUserId, x.IdempotencyKey })
            .IsUnique().HasDatabaseName("UQ_CashMovement_Idempotency");
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.CashSessionId, x.OccurredAtUtc })
            .HasDatabaseName("IX_CashMovement_Session_OccurredAtUtc");
    }
}
