namespace Naac.Persistence.Entities;

public enum CustomerStatus : byte { Active = 1, Inactive = 2 }
public enum CustomerConsentPurpose : byte { Profile = 1, Marketing = 2 }
public enum CustomerConsentAction : byte { Granted = 1, Revoked = 2 }
public enum CustomerConsentChannel : byte { Web = 1, InPerson = 2, Other = 3 }
public enum OrderChannel : byte { Counter = 1, DineIn = 2 }
public enum OrderStatus : byte { Open = 1, Submitted = 2, Fulfilled = 3, Cancelled = 4 }
public enum OrderPaymentStatus : byte { Unpaid = 1, PartiallyPaid = 2, Paid = 3 }
public enum OrderLineStatus : byte
{
    Open = 1, Queued = 2, Preparing = 3, Ready = 4, Delivered = 5, Cancelled = 6
}
public enum OrderDiscountHistoryEventType : byte { Applied = 1, Changed = 2, Removed = 3 }

public interface IOrderEntry
{
    Guid OrganizationId { get; set; }
}

public sealed class Customer : IOrderEntry
{
    public Guid CustomerId { get; set; }
    public Guid OrganizationId { get; set; }
    public string DisplayName { get; set; } = null!;
    public string? Email { get; set; }
    public string? PhoneE164 { get; set; }
    public CustomerStatus Status { get; set; } = CustomerStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class CustomerConsent : IOrderEntry
{
    public Guid CustomerConsentId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CustomerId { get; set; }
    public CustomerConsentPurpose Purpose { get; set; }
    public string PolicyVersion { get; set; } = null!;
    public CustomerConsentAction Action { get; set; }
    public CustomerConsentChannel Channel { get; set; }
    public DateTime RecordedAtUtc { get; set; }
}

public sealed class BranchOrderCounter : IOrderEntry
{
    public Guid OrganizationId { get; set; }
    public Guid BranchId { get; set; }
    public long NextOrderNumber { get; set; } = 1;
}

public sealed class Order : IOrderEntry
{
    public Guid OrderId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public long OrderNumber { get; set; }
    public OrderChannel Channel { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Open;
    public OrderPaymentStatus PaymentStatus { get; set; } = OrderPaymentStatus.Unpaid;
    public Guid? CustomerId { get; set; }
    public string CurrencyCode { get; set; } = "COP";
    public decimal SubtotalAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string? Note { get; set; }
    public Guid IdempotencyKey { get; set; }
    public byte[] RequestHash { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class OrderLine : IOrderEntry
{
    public Guid OrderLineId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public Guid? ProductVariantId { get; set; }
    public string ProductNameSnapshot { get; set; } = null!;
    public string? VariantNameSnapshot { get; set; }
    public int Quantity { get; set; }
    public decimal UnitAmount { get; set; }
    public decimal LineTotalAmount { get; set; }
    public string? Note { get; set; }
    public OrderLineStatus Status { get; set; } = OrderLineStatus.Open;
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class OrderLineModifier : IOrderEntry
{
    public Guid OrderLineModifierId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public Guid ProductId { get; set; }
    public Guid ModifierGroupId { get; set; }
    public Guid ModifierOptionId { get; set; }
    public string GroupNameSnapshot { get; set; } = null!;
    public string OptionNameSnapshot { get; set; } = null!;
    public decimal UnitAmount { get; set; }
}

public sealed class OrderStatusHistory : IOrderEntry
{
    public Guid OrderStatusHistoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid OrderId { get; set; }
    public OrderStatus? FromStatus { get; set; }
    public OrderStatus ToStatus { get; set; }
    public Guid ChangedByUserId { get; set; }
    public DateTime ChangedAtUtc { get; set; }
    public string? ReasonCode { get; set; }
    public string? ReasonText { get; set; }
}

public sealed class OrderLineStatusHistory : IOrderEntry
{
    public Guid OrderLineStatusHistoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public OrderLineStatus? FromStatus { get; set; }
    public OrderLineStatus ToStatus { get; set; }
    public Guid ChangedByUserId { get; set; }
    public DateTime ChangedAtUtc { get; set; }
    public string? ReasonCode { get; set; }
    public string? ReasonText { get; set; }
}

public sealed class OrderDiscount : IOrderEntry
{
    public Guid OrderDiscountId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid OrderId { get; set; }
    public Guid? OrderLineId { get; set; }
    public decimal Percentage { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid UpdatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class OrderDiscountHistory : IOrderEntry
{
    public Guid OrderDiscountHistoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderDiscountId { get; set; }
    public Guid? OrderLineId { get; set; }
    public OrderDiscountHistoryEventType EventType { get; set; }
    public decimal? PreviousPercentage { get; set; }
    public decimal? NewPercentage { get; set; }
    public decimal DiscountAmountDelta { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Guid ActorUserId { get; set; }
}
