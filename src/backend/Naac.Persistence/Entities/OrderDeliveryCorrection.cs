namespace Naac.Persistence.Entities;

public sealed class OrderDeliveryCorrection : IOrderEntry
{
    public Guid OrderDeliveryCorrectionId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OriginalOrderLineId { get; set; }
    public Guid ReplacementOrderLineId { get; set; }
    public Guid ActualDeliveredProductId { get; set; }
    public Guid? ActualDeliveredProductVariantId { get; set; }
    public string ActualDeliveredProductNameSnapshot { get; set; } = null!;
    public string? ActualDeliveredVariantNameSnapshot { get; set; }
    public int Quantity { get; set; }
    public string ReasonCode { get; set; } = null!;
    public string? ReasonText { get; set; }
    public Guid IdempotencyKey { get; set; }
    public byte[] RequestHash { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}
