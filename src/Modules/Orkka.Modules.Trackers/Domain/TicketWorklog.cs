namespace Orkka.Modules.Trackers.Domain;

using Orkka.SharedKernel.Domain;

// The ticket identity survives a new task, a re-import and a change of repository.
// Failed attempts remain visible without blocking a corrected submission.
public sealed class TicketWorklog : TenantEntity
{
    public Ulid ProjectId { get; set; }
    public Ulid TaskId { get; set; }
    public required string UserId { get; set; }
    public required string Kind { get; set; }
    public required string SiteUrl { get; set; }
    public required string TicketId { get; set; }
    public required string TicketKey { get; set; }
    public required string WorkDate { get; set; }
    public required string StartTime { get; set; }
    public int Minutes { get; set; }
    public required string Status { get; set; }
    public string? RemoteId { get; set; }
    public string? Error { get; set; }
}
