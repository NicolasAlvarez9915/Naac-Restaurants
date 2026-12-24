namespace Naac.Persistence.Entities;

public sealed class OrganizationAuditEvent
{
    public Guid AuditEventId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? ActorUserId { get; set; }
    public string ActionCode { get; set; } = null!;
    public string SubjectType { get; set; } = null!;
    public Guid SubjectId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string? DetailsJson { get; set; }
}
