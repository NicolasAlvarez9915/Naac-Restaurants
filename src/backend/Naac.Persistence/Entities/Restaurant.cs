namespace Naac.Persistence.Entities;

public enum RestaurantStatus : byte
{
    Active = 1,
    Inactive = 2
}

public sealed class Restaurant
{
    public Guid RestaurantId { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = null!;
    public RestaurantStatus Status { get; set; } = RestaurantStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public Organization Organization { get; set; } = null!;
    public ICollection<Branch> Branches { get; } = new List<Branch>();
}
