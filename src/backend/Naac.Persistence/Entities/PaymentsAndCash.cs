namespace Naac.Persistence.Entities;

public interface IFinancialEntry
{
    Guid OrganizationId { get; set; }
}

public enum CashRegisterStatus : byte { Active = 1, Inactive = 2 }
public enum CashSessionStatus : byte { Open = 1, Closed = 2 }
public enum PaymentMethod : byte { Cash = 1, Card = 2, BankTransfer = 3 }
public enum CashMovementDirection : byte { In = 1, Out = 2 }

public sealed class CashRegister : IFinancialEntry
{
    public Guid CashRegisterId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public CashRegisterStatus Status { get; set; } = CashRegisterStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class CashSession : IFinancialEntry
{
    public Guid CashSessionId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid CashRegisterId { get; set; }
    public CashSessionStatus Status { get; set; } = CashSessionStatus.Open;
    public decimal OpeningAmount { get; set; }
    public DateTime OpenedAtUtc { get; set; }
    public Guid OpenedByUserId { get; set; }
    public decimal? ClosingExpectedAmount { get; set; }
    public decimal? CountedAmount { get; set; }
    public decimal? DifferenceAmount { get; set; }
    public string? DifferenceReasonCode { get; set; }
    public string? DifferenceReasonText { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public Guid? ClosedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class Payment : IFinancialEntry
{
    public Guid PaymentId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid? OrderId { get; set; }
    public Guid? TableSessionId { get; set; }
    public Guid? TableBillId { get; set; }
    public PaymentMethod Method { get; set; }
    public decimal Amount { get; set; }
    public string? ExternalReference { get; set; }
    public Guid? CashSessionId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public Guid RecordedByUserId { get; set; }
}

public sealed class PaymentAllocation : IFinancialEntry
{
    public Guid PaymentAllocationId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid PaymentId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
}

public sealed class PaymentRefund : IFinancialEntry
{
    public Guid PaymentRefundId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid PaymentId { get; set; }
    public Guid CashSessionId { get; set; }
    public decimal Amount { get; set; }
    public string ReasonCode { get; set; } = null!;
    public string? ReasonText { get; set; }
    public Guid IdempotencyKey { get; set; }
    public DateTime RefundedAtUtc { get; set; }
    public Guid RefundedByUserId { get; set; }
}

public sealed class PaymentRefundAllocation : IFinancialEntry
{
    public Guid PaymentRefundAllocationId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid PaymentRefundId { get; set; }
    public Guid PaymentId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
}

public sealed class CashMovement : IFinancialEntry
{
    public Guid CashMovementId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid CashSessionId { get; set; }
    public Guid? PaymentId { get; set; }
    public Guid? RefundId { get; set; }
    public CashMovementDirection Direction { get; set; }
    public string ReasonCode { get; set; } = null!;
    public decimal Amount { get; set; }
    public string? ReasonText { get; set; }
    public Guid IdempotencyKey { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Guid ActorUserId { get; set; }
}
