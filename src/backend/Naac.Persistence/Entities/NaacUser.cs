using Microsoft.AspNetCore.Identity;

namespace Naac.Persistence.Entities;

public enum NaacUserStatus : byte
{
    Active = 1,
    Suspended = 2,
    Disabled = 3
}

public sealed class NaacUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = null!;
    public NaacUserStatus Status { get; set; } = NaacUserStatus.Active;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
