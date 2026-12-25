using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class InventoryTransferConfiguration :
    IEntityTypeConfiguration<InventoryTransfer>,
    IEntityTypeConfiguration<InventoryTransferLine>,
    IEntityTypeConfiguration<InventoryTransferStatusHistory>
{
    public void Configure(EntityTypeBuilder<InventoryTransfer> b)
    {
        b.ToTable("InventoryTransfer", t =>
        {
            t.HasCheckConstraint("CK_InventoryTransfer_Branches", "[SourceBranchId] <> [DestinationBranchId]");
            t.HasCheckConstraint("CK_InventoryTransfer_Reason", """
                [ReasonCode] COLLATE Latin1_General_100_BIN2 IN ('RESTOCK','REBALANCE','PREPARATION','OTHER')
                AND ([ReasonCode] <> 'OTHER' OR TRIM(COALESCE([ReasonText],'')) <> '')
                """);
            t.HasCheckConstraint("CK_InventoryTransfer_Status", "[Status] IN (1,2,3,4)");
            t.HasCheckConstraint("CK_InventoryTransfer_Dispatch", """
                ([Status] IN (2,3) AND [DispatchedAtUtc] IS NOT NULL AND [DispatchedByUserId] IS NOT NULL)
                OR ([Status] IN (1,4) AND [DispatchedAtUtc] IS NULL AND [DispatchedByUserId] IS NULL)
                """);
            t.HasCheckConstraint("CK_InventoryTransfer_Receipt", """
                ([Status] = 3 AND [ReceivedAtUtc] IS NOT NULL AND [ReceivedByUserId] IS NOT NULL)
                OR ([Status] <> 3 AND [ReceivedAtUtc] IS NULL AND [ReceivedByUserId] IS NULL)
                """);
            t.HasCheckConstraint("CK_InventoryTransfer_Cancellation", """
                ([Status] = 4 AND [CancelledAtUtc] IS NOT NULL AND [CancelledByUserId] IS NOT NULL)
                OR ([Status] <> 4 AND [CancelledAtUtc] IS NULL AND [CancelledByUserId] IS NULL)
                """);
        });
        b.HasKey(x => new { x.OrganizationId, x.InventoryTransferId });
        b.Property(x => x.ReasonCode).IsUnicode(false).HasMaxLength(40);
        b.Property(x => x.ReasonText).HasMaxLength(500);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.DispatchedAtUtc).HasPrecision(3);
        b.Property(x => x.ReceivedAtUtc).HasPrecision(3);
        b.Property(x => x.CancelledAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.SourceBranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.BranchId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.DestinationBranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.BranchId }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.DispatchedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ReceivedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.SourceBranchId, x.Status });
        b.HasIndex(x => new { x.OrganizationId, x.DestinationBranchId, x.Status });
    }

    public void Configure(EntityTypeBuilder<InventoryTransferLine> b)
    {
        b.ToTable("InventoryTransferLine", t =>
        {
            t.HasCheckConstraint("CK_InventoryTransferLine_Requested", "[RequestedBaseQuantity] > 0");
            t.HasCheckConstraint("CK_InventoryTransferLine_Dispatched",
                "[DispatchedBaseQuantity] IS NULL OR [DispatchedBaseQuantity] > 0");
            t.HasCheckConstraint("CK_InventoryTransferLine_Received", """
                [ReceivedBaseQuantity] IS NULL OR
                ([DispatchedBaseQuantity] IS NOT NULL AND [ReceivedBaseQuantity] >= 0
                 AND ([ReceivedBaseQuantity] = [DispatchedBaseQuantity] OR [DiscrepancyCode] IS NOT NULL))
                """);
            t.HasCheckConstraint("CK_InventoryTransferLine_Discrepancy", """
                [DiscrepancyCode] IS NULL OR
                ([DiscrepancyCode] COLLATE Latin1_General_100_BIN2 IN ('SHORTAGE','DAMAGE','EXCESS','OTHER')
                 AND ([DiscrepancyCode] <> 'OTHER' OR TRIM(COALESCE([DiscrepancyText],'')) <> ''))
                """);
        });
        b.HasKey(x => new { x.OrganizationId, x.InventoryTransferId, x.InventoryTransferLineId });
        b.HasAlternateKey(x => new { x.OrganizationId, x.InventoryTransferLineId });
        b.Property(x => x.RequestedBaseQuantity).HasPrecision(19, 6);
        b.Property(x => x.DispatchedBaseQuantity).HasPrecision(19, 6);
        b.Property(x => x.ReceivedBaseQuantity).HasPrecision(19, 6);
        b.Property(x => x.DiscrepancyCode).IsUnicode(false).HasMaxLength(40);
        b.Property(x => x.DiscrepancyText).HasMaxLength(500);
        b.HasOne<InventoryTransfer>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryTransferId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryItem>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryItemId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.InventoryTransferId, x.InventoryItemId }).IsUnique();
    }

    public void Configure(EntityTypeBuilder<InventoryTransferStatusHistory> b)
    {
        b.ToTable("InventoryTransferStatusHistory", t =>
            t.HasCheckConstraint("CK_InventoryTransferStatusHistory_Transition", """
                ([FromStatus] IS NULL AND [ToStatus] = 1)
                OR ([FromStatus] IS NOT NULL AND
                    (([FromStatus] = 1 AND [ToStatus] IN (2,4)) OR ([FromStatus] = 2 AND [ToStatus] = 3)))
                """));
        b.HasKey(x => new { x.OrganizationId, x.InventoryTransferStatusHistoryId });
        b.Property(x => x.ChangedAtUtc).HasPrecision(3);
        b.Property(x => x.ReasonCode).IsUnicode(false).HasMaxLength(40);
        b.Property(x => x.ReasonText).HasMaxLength(500);
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryTransfer>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.InventoryTransferId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany().HasForeignKey(x => x.ChangedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.InventoryTransferId, x.ChangedAtUtc });
    }
}
