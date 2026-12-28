namespace Naac.Persistence.Entities;

public sealed class PlatformAuditEvent
{
    public Guid AuditEventId { get; set; }
    public Guid? ActorUserId { get; set; }
    public string ActionCode { get; set; } = null!;
    public string SubjectType { get; set; } = null!;
    public Guid SubjectId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string? DetailsJson { get; set; }
}
