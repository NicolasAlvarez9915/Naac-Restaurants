namespace Naac.Persistence.Entities;

public sealed class Permission
{
    public string PermissionKey { get; set; } = null!;
    public string ModuleCode { get; set; } = null!;
    public string Description { get; set; } = null!;
    public bool IsP1 { get; set; }

    public ICollection<RoleTemplatePermission> RoleTemplatePermissions { get; } =
        new List<RoleTemplatePermission>();
}
