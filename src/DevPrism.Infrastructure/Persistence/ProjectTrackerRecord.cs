// Spec: 05_DATA_MODEL and 06_CONNECTORS_AND_SYNC. The one active tracker selection, not a provider session.
namespace DevPrism.Infrastructure.Persistence;

/// <summary>Points to one saved source in the same project. No row means that there is no active tracker.</summary>
public sealed class ProjectTrackerRecord
{
    public Guid ProjectId { get; init; }
    public Guid SelectionId { get; set; }
    public Guid Version { get; set; }
    public bool AutoSync { get; set; }
}
