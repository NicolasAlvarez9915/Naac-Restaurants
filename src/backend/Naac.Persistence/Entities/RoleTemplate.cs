namespace Naac.Persistence.Entities;

public sealed class RoleTemplate
{
    public Guid RoleTemplateId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public byte AllowedScopeMask { get; set; }
    public bool IsReadOnly { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public ICollection<RoleTemplatePermission> RoleTemplatePermissions { get; } =
        new List<RoleTemplatePermission>();
}
