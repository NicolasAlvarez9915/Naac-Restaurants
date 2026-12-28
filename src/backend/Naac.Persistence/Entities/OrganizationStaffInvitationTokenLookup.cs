namespace Naac.Persistence.Entities;

public sealed class OrganizationStaffInvitationTokenLookup
{
    public byte[] TokenHash { get; set; } = null!;
    public Guid OrganizationId { get; set; }
    public Guid OrganizationStaffInvitationId { get; set; }
}
