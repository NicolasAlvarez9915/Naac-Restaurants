namespace Naac.Persistence.Entities;

public enum CatalogStatus : byte
{
    Active = 1,
    Inactive = 2
}

public enum AvailabilityStatus : byte
{
    Available = 1,
    Unavailable = 2
}

public interface ICatalogEntry
{
    Guid OrganizationId { get; set; }
    Guid RestaurantId { get; set; }
}

public interface INamedCatalogEntry : ICatalogEntry
{
    string Name { get; set; }
    int DisplayOrder { get; set; }
    CatalogStatus Status { get; set; }
    DateTime CreatedAtUtc { get; set; }
    DateTime UpdatedAtUtc { get; set; }
}

public sealed class Category : INamedCatalogEntry
{
    public Guid CategoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public int DisplayOrder { get; set; }
    public CatalogStatus Status { get; set; } = CatalogStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class Product : INamedCatalogEntry
{
    public Guid ProductId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid CategoryId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public int DisplayOrder { get; set; }
    public CatalogStatus Status { get; set; } = CatalogStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class ProductVariant : INamedCatalogEntry
{
    public Guid ProductVariantId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid ProductId { get; set; }
    public string Name { get; set; } = null!;
    public int DisplayOrder { get; set; }
    public CatalogStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class ModifierGroup : INamedCatalogEntry
{
    public Guid ModifierGroupId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public int DisplayOrder { get; set; }
    public CatalogStatus Status { get; set; } = CatalogStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class ModifierOption : INamedCatalogEntry
{
    public Guid ModifierOptionId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid ModifierGroupId { get; set; }
    public string Name { get; set; } = null!;
    public int DisplayOrder { get; set; }
    public CatalogStatus Status { get; set; } = CatalogStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class ProductModifierGroup : ICatalogEntry
{
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid ProductId { get; set; }
    public Guid ModifierGroupId { get; set; }
    public short MinimumSelections { get; set; }
    public short MaximumSelections { get; set; } = 1;
    public int DisplayOrder { get; set; }
}

public sealed class BranchProduct : ICatalogEntry
{
    public Guid BranchProductId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public bool IsEnabled { get; set; }
    public AvailabilityStatus AvailabilityStatus { get; set; } = AvailabilityStatus.Available;
    public DateTime UpdatedAtUtc { get; set; }
}
