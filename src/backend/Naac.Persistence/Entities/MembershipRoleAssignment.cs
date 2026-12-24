namespace Naac.Persistence.Entities;

public enum MembershipRoleScopeType : byte
{
    Organization = 2,
    Restaurant = 4,
    Branch = 8
}

public sealed class MembershipRoleAssignment
{
    public Guid AssignmentId { get; set; }
    public Guid MembershipId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid RoleId { get; set; }
    public MembershipRoleScopeType ScopeType { get; set; }
    public Guid? RestaurantId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? AssignedByUserId { get; set; }
    public DateTime AssignedAtUtc { get; set; }

    public OrganizationMembership Membership { get; set; } = null!;
    public OrganizationRole Role { get; set; } = null!;
}
