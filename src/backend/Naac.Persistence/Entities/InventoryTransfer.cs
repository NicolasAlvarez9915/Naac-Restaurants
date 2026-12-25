namespace Naac.Persistence.Entities;

public enum InventoryTransferStatus : byte { Draft = 1, InTransit = 2, Received = 3, Cancelled = 4 }

public sealed class InventoryTransfer : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid InventoryTransferId { get; set; }
    public Guid SourceBranchId { get; set; }
    public Guid DestinationBranchId { get; set; }
    public InventoryTransferStatus Status { get; set; }
    public string ReasonCode { get; set; } = null!;
    public string? ReasonText { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
    public DateTime? ReceivedAtUtc { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid? DispatchedByUserId { get; set; }
    public Guid? ReceivedByUserId { get; set; }
    public Guid? CancelledByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class InventoryTransferLine : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid InventoryTransferId { get; set; }
    public Guid InventoryTransferLineId { get; set; }
    public Guid InventoryItemId { get; set; }
    public decimal RequestedBaseQuantity { get; set; }
    public decimal? DispatchedBaseQuantity { get; set; }
    public decimal? ReceivedBaseQuantity { get; set; }
    public string? DiscrepancyCode { get; set; }
    public string? DiscrepancyText { get; set; }
}

public sealed class InventoryTransferStatusHistory : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid InventoryTransferStatusHistoryId { get; set; }
    public Guid InventoryTransferId { get; set; }
    public InventoryTransferStatus? FromStatus { get; set; }
    public InventoryTransferStatus ToStatus { get; set; }
    public DateTime ChangedAtUtc { get; set; }
    public Guid ChangedByUserId { get; set; }
    public string? ReasonCode { get; set; }
    public string? ReasonText { get; set; }
}
