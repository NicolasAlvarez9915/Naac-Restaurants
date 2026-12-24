namespace Naac.Persistence.Entities;

public sealed class OrganizationRolePermission
{
    public Guid RoleId { get; set; }
    public string PermissionKey { get; set; } = null!;

    public OrganizationRole Role { get; set; } = null!;
    public Permission Permission { get; set; } = null!;
}
