namespace Naac.Persistence.Entities;

public enum OrganizationStatus : byte
{
    PendingSetup = 0,
    Active = 1,
    Suspended = 2,
    Closed = 3
}

public sealed class Organization
{
    public Guid OrganizationId { get; set; }
    public string LegalName { get; set; } = null!;
    public string? CommercialName { get; set; }
    public string? TaxIdentifier { get; set; }
    public string TimeZoneId { get; set; } = "America/Bogota";
    public OrganizationStatus Status { get; set; } = OrganizationStatus.PendingSetup;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public ICollection<Restaurant> Restaurants { get; } = new List<Restaurant>();
}
