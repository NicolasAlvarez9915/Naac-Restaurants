namespace Naac.Persistence.Entities;

public enum BranchStatus : byte
{
    Active = 1,
    Inactive = 2
}

public sealed class Branch
{
    public Guid BranchId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid CityId { get; set; }
    public string Name { get; set; } = null!;
    public string Address { get; set; } = null!;
    public string? TimeZoneId { get; set; }
    public BranchStatus Status { get; set; } = BranchStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public Restaurant Restaurant { get; set; } = null!;
    public PlatformCity City { get; set; } = null!;
    public ICollection<BranchCityHistory> CityHistory { get; } = new List<BranchCityHistory>();
}
