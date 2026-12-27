using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class OrderDeliveryCorrectionConfiguration :
    IEntityTypeConfiguration<OrderDeliveryCorrection>
{
    public void Configure(EntityTypeBuilder<OrderDeliveryCorrection> builder)
    {
        builder.ToTable("OrderDeliveryCorrection", table =>
        {
            table.HasCheckConstraint(
                "CK_OrderDeliveryCorrection_Quantity",
                "[Quantity] BETWEEN 1 AND 999");
            table.HasCheckConstraint(
                "CK_OrderDeliveryCorrection_DistinctLines",
                "[OriginalOrderLineId] <> [ReplacementOrderLineId]");
            table.HasCheckConstraint(
                "CK_OrderDeliveryCorrection_ReasonCode",
                "[ReasonCode] COLLATE Latin1_General_100_BIN2 = 'RESTAURANT_DELIVERY_ERROR'");
        });
        builder.HasKey(correction => correction.OrderDeliveryCorrectionId);
        builder.HasAlternateKey(correction => new
            {
                correction.OrganizationId,
                correction.OrderDeliveryCorrectionId
            });
        builder.Property(correction => correction.ActualDeliveredProductNameSnapshot)
            .HasMaxLength(160);
        builder.Property(correction => correction.ActualDeliveredVariantNameSnapshot)
            .HasMaxLength(160);
        builder.Property(correction => correction.ReasonCode)
            .IsUnicode(false)
            .HasMaxLength(40);
        builder.Property(correction => correction.ReasonText)
            .HasMaxLength(500);
        builder.Property(correction => correction.RequestHash)
            .HasColumnType("binary(32)");
        builder.Property(correction => correction.CreatedAtUtc)
            .HasPrecision(3);
        builder.Property(correction => correction.Version)
            .IsRowVersion();
        builder.HasOne<Order>().WithMany()
            .HasForeignKey(correction => new
            {
                correction.OrganizationId,
                correction.RestaurantId,
                correction.BranchId,
                correction.OrderId
            })
            .HasPrincipalKey(order => new
            {
                order.OrganizationId,
                order.RestaurantId,
                order.BranchId,
                order.OrderId
            })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OrderLine>().WithMany()
            .HasForeignKey(correction => new
            {
                correction.OrganizationId,
                correction.RestaurantId,
                correction.OrderId,
                correction.OriginalOrderLineId
            })
            .HasPrincipalKey(line => new
            {
                line.OrganizationId,
                line.RestaurantId,
                line.OrderId,
                OrderLineId = line.OrderLineId
            })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OrderLine>().WithMany()
            .HasForeignKey(correction => new
            {
                correction.OrganizationId,
                correction.RestaurantId,
                correction.OrderId,
                correction.ReplacementOrderLineId
            })
            .HasPrincipalKey(line => new
            {
                line.OrganizationId,
                line.RestaurantId,
                line.OrderId,
                OrderLineId = line.OrderLineId
            })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>().WithMany()
            .HasForeignKey(correction => new
            {
                correction.OrganizationId,
                correction.RestaurantId,
                ProductId = correction.ActualDeliveredProductId
            })
            .HasPrincipalKey(product => new
            {
                product.OrganizationId,
                product.RestaurantId,
                product.ProductId
            })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProductVariant>().WithMany()
            .HasForeignKey(correction => new
            {
                correction.OrganizationId,
                correction.RestaurantId,
                ProductId = correction.ActualDeliveredProductId,
                ProductVariantId = correction.ActualDeliveredProductVariantId
            })
            .HasPrincipalKey(variant => new
            {
                variant.OrganizationId,
                variant.RestaurantId,
                variant.ProductId,
                variant.ProductVariantId
            })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<NaacUser>().WithMany()
            .HasForeignKey(correction => correction.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(correction => new
            {
                correction.OrganizationId,
                correction.IdempotencyKey
            })
            .IsUnique();
        builder.HasIndex(correction => new
            {
                correction.OrganizationId,
                correction.ReplacementOrderLineId
            })
            .IsUnique();
        builder.HasIndex(correction => new
        {
            correction.OrganizationId,
            correction.OrderId,
            correction.CreatedAtUtc
        });
    }
}
