namespace Naac.Persistence.Entities;

public interface ICatalogPrice : ICatalogEntry
{
    Guid BranchId { get; set; }
    Guid ProductId { get; set; }
    decimal Amount { get; set; }
    DateTime ValidFromUtc { get; set; }
    DateTime? ValidToUtc { get; set; }
    Guid? ChangedByUserId { get; set; }
    DateTime CreatedAtUtc { get; set; }
}

public sealed class BranchPrice : ICatalogPrice
{
    public Guid BranchPriceId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public Guid? ProductVariantId { get; set; }
    public decimal Amount { get; set; }
    public DateTime ValidFromUtc { get; set; }
    public DateTime? ValidToUtc { get; set; }
    public Guid? ChangedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class BranchModifierOptionPrice : ICatalogPrice
{
    public Guid BranchModifierOptionPriceId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public Guid ModifierGroupId { get; set; }
    public Guid ModifierOptionId { get; set; }
    public decimal Amount { get; set; }
    public DateTime ValidFromUtc { get; set; }
    public DateTime? ValidToUtc { get; set; }
    public Guid? ChangedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
