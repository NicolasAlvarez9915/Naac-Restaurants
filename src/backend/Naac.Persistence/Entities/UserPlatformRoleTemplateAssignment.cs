namespace Naac.Persistence.Entities;

public sealed class UserPlatformRoleTemplateAssignment
{
    public Guid UserId { get; set; }
    public Guid RoleTemplateId { get; set; }
    public DateTime AssignedAtUtc { get; set; }
    public Guid? AssignedByUserId { get; set; }

    public NaacUser User { get; set; } = null!;
    public RoleTemplate RoleTemplate { get; set; } = null!;
    public NaacUser? AssignedByUser { get; set; }
}
