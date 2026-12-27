namespace Naac.Persistence.Entities;

public enum OrderLineInventoryReservationStatus : byte
{
    Reserved = 1,
    Consumed = 2,
    Released = 3
}

public sealed class OrderLineInventoryReservation : IKitchenEntry
{
    public Guid OrderLineInventoryReservationId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public Guid InventoryItemId { get; set; }
    public decimal BaseQuantity { get; set; }
    public Guid? InventoryRecipeId { get; set; }
    public int? RecipeVersionNumber { get; set; }
    public OrderLineInventoryReservationStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class OrderLineInventoryReservationHistory : IKitchenEntry
{
    public Guid OrderLineInventoryReservationHistoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid OrderLineInventoryReservationId { get; set; }
    public OrderLineInventoryReservationStatus? FromStatus { get; set; }
    public OrderLineInventoryReservationStatus ToStatus { get; set; }
    public DateTime ChangedAtUtc { get; set; }
    public Guid ChangedByUserId { get; set; }
    public string? ReasonCode { get; set; }
    public string? ReasonText { get; set; }
}
