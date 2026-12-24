namespace Naac.Persistence.Entities;

public sealed class BranchCityHistory
{
    public Guid BranchCityHistoryId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BranchId { get; set; }
    public Guid CityId { get; set; }
    public DateTime ValidFromUtc { get; set; }
    public DateTime? ValidToUtc { get; set; }
    public Guid? ChangedByUserId { get; set; }
    public string Reason { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }

    public Branch Branch { get; set; } = null!;
    public PlatformCity City { get; set; } = null!;
}
