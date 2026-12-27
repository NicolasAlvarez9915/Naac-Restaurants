namespace Naac.Persistence.Entities;

public interface IKitchenEntry
{
    Guid OrganizationId { get; set; }
}

public sealed class KitchenStation : IKitchenEntry
{
    public Guid KitchenStationId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public bool IsDefault { get; set; }
    public int DisplayOrder { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid UpdatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class KitchenRoute : IKitchenEntry
{
    public Guid KitchenRouteId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid KitchenStationId { get; set; }
    public Guid? ProductId { get; set; }
    public Guid? CategoryId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid UpdatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class KitchenRound : IKitchenEntry
{
    public Guid KitchenRoundId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid OrderId { get; set; }
    public int RoundNumber { get; set; }
    public Guid IdempotencyKey { get; set; }
    public byte[] RequestHash { get; set; } = null!;
    public DateTime SentAtUtc { get; set; }
    public Guid SentByUserId { get; set; }
}

public sealed class KitchenTicket : IKitchenEntry
{
    public Guid KitchenTicketId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid OrderId { get; set; }
    public Guid KitchenRoundId { get; set; }
    public Guid KitchenStationId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
}

public sealed class KitchenTicketLine : IKitchenEntry
{
    public Guid KitchenTicketLineId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid KitchenTicketId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
}
