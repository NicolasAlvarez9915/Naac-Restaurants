namespace Naac.Persistence.Entities;

public sealed class RoleTemplatePermission
{
    public Guid RoleTemplateId { get; set; }
    public string PermissionKey { get; set; } = null!;

    public RoleTemplate RoleTemplate { get; set; } = null!;
    public Permission Permission { get; set; } = null!;
}
