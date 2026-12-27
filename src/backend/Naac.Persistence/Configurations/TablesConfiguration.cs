using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Naac.Persistence.Entities;

namespace Naac.Persistence.Configurations;

internal sealed class TablesConfiguration :
    IEntityTypeConfiguration<DiningTable>,
    IEntityTypeConfiguration<DiningTableStatusHistory>,
    IEntityTypeConfiguration<TableSession>,
    IEntityTypeConfiguration<TableSessionOrder>,
    IEntityTypeConfiguration<TableSessionHistory>,
    IEntityTypeConfiguration<TableBill>,
    IEntityTypeConfiguration<TableBillLine>,
    IEntityTypeConfiguration<TableBillLineHistory>
{
    public void Configure(EntityTypeBuilder<DiningTable> b)
    {
        b.ToTable("DiningTable", t =>
        {
            t.HasCheckConstraint("CK_DiningTable_Code", "TRIM([Code]) <> ''");
            t.HasCheckConstraint("CK_DiningTable_Name", "TRIM([Name]) <> ''");
            t.HasCheckConstraint("CK_DiningTable_Capacity", "[Capacity] BETWEEN 1 AND 999");
            t.HasCheckConstraint("CK_DiningTable_Status", "[Status] IN (1,2,3,4)");
        });
        b.HasKey(x => x.DiningTableId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId
        });
        b.Property(x => x.Code).HasMaxLength(40);
        b.Property(x => x.Name).HasMaxLength(80);
        b.Property(x => x.Capacity).HasColumnType("smallint");
        b.Property(x => x.Status).HasColumnType("tinyint")
            .HasDefaultValue(DiningTableStatus.Available);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<Branch>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.Code })
            .IsUnique().HasDatabaseName("UQ_DiningTable_Organization_Branch_Code");
        b.HasIndex(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.Status, x.Code })
            .HasDatabaseName("IX_DiningTable_Branch_Status_Code");
    }

    public void Configure(EntityTypeBuilder<DiningTableStatusHistory> b)
    {
        b.ToTable("DiningTableStatusHistory", t =>
        {
            t.HasCheckConstraint("CK_DiningTableStatusHistory_PreviousStatus",
                "[PreviousStatus] IN (1,2,3,4)");
            t.HasCheckConstraint("CK_DiningTableStatusHistory_NewStatus",
                "[NewStatus] IN (1,2,3,4)");
        });
        b.HasKey(x => x.DiningTableStatusHistoryId);
        b.Property(x => x.PreviousStatus).HasColumnType("tinyint");
        b.Property(x => x.NewStatus).HasColumnType("tinyint");
        b.Property(x => x.OccurredAtUtc).HasPrecision(3);
        b.HasOne<DiningTable>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TableSession>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany()
            .HasForeignKey(x => x.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.DiningTableId, x.OccurredAtUtc })
            .HasDatabaseName("IX_DiningTableStatusHistory_Table_OccurredAtUtc");
    }

    public void Configure(EntityTypeBuilder<TableSession> b)
    {
        b.ToTable("TableSession", t =>
        {
            t.HasCheckConstraint("CK_TableSession_Status", "[Status] IN (1,2,3)");
            t.HasCheckConstraint("CK_TableSession_ClosedAt",
                "([Status] = 3 AND [ClosedAtUtc] IS NOT NULL AND [ClosedByUserId] IS NOT NULL) OR " +
                "([Status] IN (1,2) AND [ClosedAtUtc] IS NULL AND [ClosedByUserId] IS NULL)");
        });
        b.HasKey(x => x.TableSessionId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId
        });
        b.Property(x => x.Status).HasColumnType("tinyint")
            .HasDefaultValue(TableSessionStatus.Active);
        b.Property(x => x.OpenedAtUtc).HasPrecision(3);
        b.Property(x => x.ClosedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<DiningTable>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany()
            .HasForeignKey(x => x.OpenedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany()
            .HasForeignKey(x => x.ClosedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.DiningTableId })
            .IsUnique()
            .HasFilter("[Status] IN (1,2)")
            .HasDatabaseName("UQ_TableSession_ActiveTable");
        b.HasIndex(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.Status, x.OpenedAtUtc })
            .IsDescending(false, false, false, false, true)
            .HasDatabaseName("IX_TableSession_Branch_Status_OpenedAtUtc");
    }

    public void Configure(EntityTypeBuilder<TableSessionOrder> b)
    {
        b.ToTable("TableSessionOrder");
        b.HasKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.OrderId
        });
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.HasOne<TableSession>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Order>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany()
            .HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.OrderId })
            .IsUnique().HasDatabaseName("UQ_TableSessionOrder_Order");
    }

    public void Configure(EntityTypeBuilder<TableSessionHistory> b)
    {
        b.ToTable("TableSessionHistory", t =>
        {
            t.HasCheckConstraint("CK_TableSessionHistory_EventType", "[EventType] IN (1,2,3,4,5)");
            t.HasCheckConstraint("CK_TableSessionHistory_Status", """
                ([PreviousStatus] IS NULL OR [PreviousStatus] IN (1,2,3))
                AND ([NewStatus] IS NULL OR [NewStatus] IN (1,2,3))
                """);
            t.HasCheckConstraint("CK_TableSessionHistory_MovedTables",
                "[EventType] <> 2 OR ([FromDiningTableId] IS NOT NULL AND [ToDiningTableId] IS NOT NULL)");
        });
        b.HasKey(x => x.TableSessionHistoryId);
        b.Property(x => x.EventType).HasColumnType("tinyint");
        b.Property(x => x.PreviousStatus).HasColumnType("tinyint");
        b.Property(x => x.NewStatus).HasColumnType("tinyint");
        b.Property(x => x.OccurredAtUtc).HasPrecision(3);
        b.HasOne<TableSession>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<DiningTable>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.FromDiningTableId })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<DiningTable>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.ToDiningTableId })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.DiningTableId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany()
            .HasForeignKey(x => x.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.TableSessionId, x.OccurredAtUtc })
            .HasDatabaseName("IX_TableSessionHistory_Session_OccurredAtUtc");
    }

    public void Configure(EntityTypeBuilder<TableBill> b)
    {
        b.ToTable("TableBill", t =>
        {
            t.HasCheckConstraint("CK_TableBill_Number", "[Number] > 0");
            t.HasCheckConstraint("CK_TableBill_Status", "[Status] IN (1,2)");
            t.HasCheckConstraint("CK_TableBill_ClosedAt",
                "([Status] = 1 AND [ClosedAtUtc] IS NULL) OR " +
                "([Status] = 2 AND [ClosedAtUtc] IS NOT NULL)");
        });
        b.HasKey(x => x.TableBillId);
        b.HasAlternateKey(x => new
        {
            x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.TableBillId
        });
        b.Property(x => x.Number).HasColumnType("smallint");
        b.Property(x => x.Status).HasColumnType("tinyint").HasDefaultValue(TableBillStatus.Open);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.ClosedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
        b.HasOne<TableSession>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany()
            .HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.TableSessionId, x.Number })
            .IsUnique().HasDatabaseName("UQ_TableBill_Session_Number");
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.TableSessionId, x.Status })
            .HasDatabaseName("IX_TableBill_Session_Status");
    }

    public void Configure(EntityTypeBuilder<TableBillLine> b)
    {
        b.ToTable("TableBillLine", t =>
            t.HasCheckConstraint("CK_TableBillLine_Quantity", "[Quantity] BETWEEN 1 AND 999"));
        b.HasKey(x => x.TableBillLineId);
        b.Property(x => x.CreatedAtUtc).HasPrecision(3);
        b.Property(x => x.UpdatedAtUtc).HasPrecision(3);
        b.Property(x => x.Version).IsRowVersion();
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
        b.HasOne<TableSessionOrder>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.OrderId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.OrderId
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
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.TableBillId, x.OrderLineId })
            .IsUnique().HasDatabaseName("UQ_TableBillLine_Bill_OrderLine");
    }

    public void Configure(EntityTypeBuilder<TableBillLineHistory> b)
    {
        b.ToTable("TableBillLineHistory", t =>
        {
            t.HasCheckConstraint("CK_TableBillLineHistory_EventType", "[EventType] IN (1,2,3,4)");
            t.HasCheckConstraint("CK_TableBillLineHistory_Quantity", "[Quantity] BETWEEN 1 AND 999");
        });
        b.HasKey(x => x.TableBillLineHistoryId);
        b.Property(x => x.EventType).HasColumnType("tinyint");
        b.Property(x => x.OccurredAtUtc).HasPrecision(3);
        b.HasOne<TableSession>().WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TableSessionOrder>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.OrderId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.OrderId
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
        b.HasOne<TableBill>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.FromTableBillId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.TableBillId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TableBill>().WithMany()
            .HasForeignKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.ToTableBillId
            })
            .HasPrincipalKey(x => new
            {
                x.OrganizationId, x.RestaurantId, x.BranchId, x.TableSessionId, x.TableBillId
            })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NaacUser>().WithMany()
            .HasForeignKey(x => x.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.OrganizationId, x.BranchId, x.TableSessionId, x.OccurredAtUtc })
            .HasDatabaseName("IX_TableBillLineHistory_Session_OccurredAtUtc");
    }
}
