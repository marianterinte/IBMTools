namespace DevPrism.Infrastructure.Persistence;

/// <summary>The latest requested tracker update and the issue-creation receipt that survives retries.</summary>
public sealed class FeatureTrackerSyncRecord
{
    public Guid ProjectId { get; init; }
    public Guid FeatureId { get; init; }
    public Guid TrackerVersion { get; set; }
    public Guid RequestId { get; set; }
    public string? Repository { get; set; }
    public string Column { get; set; } = "Todo";
    public string? IssueUrl { get; set; }
    public bool IssueAttempted { get; set; }
    public string Outcome { get; set; } = "Pending";
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public int Attempts { get; set; }
}
