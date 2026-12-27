namespace Naac.Persistence.Entities;

public interface ITableEntry
{
    Guid OrganizationId { get; set; }
}

public enum DiningTableStatus : byte
{
    Available = 1,
    Occupied = 2,
    Cleaning = 3,
    OutOfService = 4
}

public enum TableSessionStatus : byte
{
    Active = 1,
    BillRequested = 2,
    Closed = 3
}

public enum TableBillStatus : byte
{
    Open = 1,
    Closed = 2
}

public enum TableSessionHistoryEventType : byte
{
    Opened = 1,
    Moved = 2,
    BillRequested = 3,
    Reactivated = 4,
    Closed = 5
}

public enum TableBillLineHistoryEventType : byte
{
    Assigned = 1,
    Moved = 2,
    Split = 3,
    QuantityReduced = 4
}

public sealed class DiningTable : ITableEntry
{
    public Guid DiningTableId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public short Capacity { get; set; }
    public DiningTableStatus Status { get; set; } = DiningTableStatus.Available;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class DiningTableStatusHistory : ITableEntry
{
    public Guid DiningTableStatusHistoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DiningTableId { get; set; }
    public DiningTableStatus PreviousStatus { get; set; }
    public DiningTableStatus NewStatus { get; set; }
    public Guid? TableSessionId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Guid ActorUserId { get; set; }
}

public sealed class TableSession : ITableEntry
{
    public Guid TableSessionId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DiningTableId { get; set; }
    public TableSessionStatus Status { get; set; } = TableSessionStatus.Active;
    public DateTime OpenedAtUtc { get; set; }
    public Guid OpenedByUserId { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public Guid? ClosedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class TableSessionOrder : ITableEntry
{
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid TableSessionId { get; set; }
    public Guid OrderId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
}

public sealed class TableSessionHistory : ITableEntry
{
    public Guid TableSessionHistoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid TableSessionId { get; set; }
    public TableSessionHistoryEventType EventType { get; set; }
    public Guid? FromDiningTableId { get; set; }
    public Guid? ToDiningTableId { get; set; }
    public TableSessionStatus? PreviousStatus { get; set; }
    public TableSessionStatus? NewStatus { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Guid ActorUserId { get; set; }
}

public sealed class TableBill : ITableEntry
{
    public Guid TableBillId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid TableSessionId { get; set; }
    public short Number { get; set; }
    public TableBillStatus Status { get; set; } = TableBillStatus.Open;
    public DateTime CreatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class TableBillLine : ITableEntry
{
    public Guid TableBillLineId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid TableSessionId { get; set; }
    public Guid TableBillId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public int Quantity { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class TableBillLineHistory : ITableEntry
{
    public Guid TableBillLineHistoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid TableSessionId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public TableBillLineHistoryEventType EventType { get; set; }
    public Guid? FromTableBillId { get; set; }
    public Guid? ToTableBillId { get; set; }
    public int Quantity { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Guid ActorUserId { get; set; }
}
