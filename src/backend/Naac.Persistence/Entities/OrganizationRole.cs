namespace Naac.Persistence.Entities;

public sealed class OrganizationRole
{
    public Guid RoleId { get; set; }
    public Guid OrganizationId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public Guid? ClonedFromTemplateId { get; set; }
    public byte AllowedScopeMask { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public Organization Organization { get; set; } = null!;
    public RoleTemplate? ClonedFromTemplate { get; set; }
    public ICollection<OrganizationRolePermission> Permissions { get; } =
        new List<OrganizationRolePermission>();
}
