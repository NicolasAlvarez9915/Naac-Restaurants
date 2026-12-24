namespace Naac.Persistence.Entities;

public enum OrganizationMembershipStatus : byte
{
    Active = 1,
    Suspended = 2,
    Revoked = 3
}

public sealed class OrganizationMembership
{
    public Guid MembershipId { get; set; }
    public Guid UserId { get; set; }
    public Guid OrganizationId { get; set; }
    public OrganizationMembershipStatus Status { get; set; } = OrganizationMembershipStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }

    public NaacUser User { get; set; } = null!;
    public Organization Organization { get; set; } = null!;
    public ICollection<MembershipRoleAssignment> RoleAssignments { get; } =
        new List<MembershipRoleAssignment>();
}
