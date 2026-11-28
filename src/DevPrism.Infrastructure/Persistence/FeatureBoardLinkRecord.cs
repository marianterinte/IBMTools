// Spec: 05_DATA_MODEL and 06_CONNECTORS_AND_SYNC. Durable local provenance for a feature associated with a tracker card.
namespace DevPrism.Infrastructure.Persistence;

/// <summary>Links a verified external identity to a local feature without transferring ownership of tracker status.</summary>
public sealed class FeatureBoardLinkRecord
{
    public Guid Id { get; init; }
    public Guid ProjectId { get; init; }
    public Guid FeatureId { get; init; }
    public Guid SelectionId { get; init; }
    public required string ItemId { get; init; }
    public required string Title { get; init; }
    public string? SourceUrl { get; init; }
    public DateTimeOffset ObservedAt { get; init; }
}
