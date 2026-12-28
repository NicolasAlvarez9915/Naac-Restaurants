namespace Naac.Persistence.Entities;

public sealed class OrganizationAdminInvitationTokenLookup
{
    public byte[] TokenHash { get; set; } = null!;
    public Guid OrganizationId { get; set; }
    public Guid OrganizationAdminInvitationId { get; set; }
}
