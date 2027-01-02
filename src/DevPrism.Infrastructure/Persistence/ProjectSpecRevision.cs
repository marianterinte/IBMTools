namespace DevPrism.Infrastructure.Persistence;

/// <summary>An approved product contract. Editing creates a new revision.</summary>
public sealed class ProjectSpecRevision
{
    public Guid ProjectId { get; init; }
    public long Revision { get; init; }
    public Guid ApprovedBy { get; init; }
    public DateTimeOffset ApprovedAt { get; init; }
    public required string Document { get; init; }
}
