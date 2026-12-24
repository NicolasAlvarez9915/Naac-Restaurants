namespace Naac.Persistence.Entities;

public enum PlatformCityStatus : byte
{
    Active = 1,
    Inactive = 2
}

public sealed class PlatformCity
{
    public Guid CityId { get; set; }
    public string CountryCode { get; set; } = "CO";
    public string DepartmentName { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? OfficialCode { get; set; }
    public PlatformCityStatus Status { get; set; } = PlatformCityStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public ICollection<Branch> Branches { get; } = new List<Branch>();
    public ICollection<BranchCityHistory> BranchCityHistory { get; } = new List<BranchCityHistory>();
}
