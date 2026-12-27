namespace Naac.Persistence.Entities;

public enum UnitDimension : byte { Count = 1, Mass = 2, Volume = 3, Length = 4 }
public enum InventoryStatus : byte { Active = 1, Inactive = 2 }
public enum InventoryItemKind : byte { Ingredient = 1, FinishedGood = 2, Supply = 3 }
public enum InventoryTrackingMode : byte { NotTracked = 1, DirectStock = 2, RecipeTracked = 3 }
public enum InventoryRecipeStatus : byte { Draft = 1, Active = 2, Inactive = 3 }
public enum InventoryDirection : byte { Inbound = 1, Outbound = 2 }
public enum InventoryMovementType : byte
{
    InitialStock = 1, PurchaseReceipt = 2, SaleConsumption = 3, ProductionConsumption = 4,
    TransferIn = 5, TransferOut = 6, WasteSpoilage = 7, Damage = 8, CountCorrection = 9,
    SupplierReturn = 10, Other = 11
}
public enum CorrectionMovementPurpose : byte
{
    ReverseExpectedConsumption = 1,
    RecordActuallyDeliveredProduct = 2
}

public interface IInventoryEntry
{
    Guid OrganizationId { get; set; }
}

public sealed class UnitOfMeasure
{
    public Guid UnitOfMeasureId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string Symbol { get; set; } = null!;
    public UnitDimension Dimension { get; set; }
    public InventoryStatus Status { get; set; }
}

public sealed class InventoryItem : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid InventoryItemId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public InventoryItemKind ItemKind { get; set; }
    public Guid BaseUnitOfMeasureId { get; set; }
    public InventoryStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid UpdatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class InventoryItemUnit : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid InventoryItemId { get; set; }
    public Guid UnitOfMeasureId { get; set; }
    public decimal BaseQuantityPerUnit { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class ProductInventoryTracking : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid ProductId { get; set; }
    public InventoryTrackingMode TrackingMode { get; set; }
    public Guid? DirectInventoryItemId { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public Guid UpdatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class InventoryRecipe : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid InventoryRecipeId { get; set; }
    public Guid ProductId { get; set; }
    public int VersionNumber { get; set; }
    public InventoryRecipeStatus Status { get; set; }
    public string Name { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ActivatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid? ActivatedByUserId { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class InventoryRecipeLine : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid InventoryRecipeId { get; set; }
    public Guid InventoryRecipeLineId { get; set; }
    public Guid InventoryItemId { get; set; }
    public Guid UnitOfMeasureId { get; set; }
    public decimal Quantity { get; set; }
    public int DisplayOrder { get; set; }
}

public sealed class InventoryBalance : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid BranchId { get; set; }
    public Guid InventoryItemId { get; set; }
    public decimal OnHandBaseQuantity { get; set; }
    public decimal ReservedBaseQuantity { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] Version { get; set; } = null!;
}

public sealed class InventoryMovement : IInventoryEntry
{
    public Guid OrganizationId { get; set; }
    public Guid InventoryMovementId { get; set; }
    public Guid BranchId { get; set; }
    public Guid InventoryItemId { get; set; }
    public InventoryMovementType MovementType { get; set; }
    public decimal EnteredQuantity { get; set; }
    public Guid EnteredUnitOfMeasureId { get; set; }
    public decimal BaseQuantity { get; set; }
    public InventoryDirection Direction { get; set; }
    public string ReasonCode { get; set; } = null!;
    public string? ReasonText { get; set; }
    public Guid? InventoryTransferLineId { get; set; }
    public Guid? OrderDeliveryCorrectionId { get; set; }
    public CorrectionMovementPurpose? CorrectionMovementPurpose { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Guid ActorUserId { get; set; }
    public Guid IdempotencyKey { get; set; }
}
