// Documentation V3/03-review-si-dovezi.md — versioned coordination and evidence attached to a feature.
namespace DevPrism.Infrastructure.Persistence;

public sealed class TeamFeatureWorkRecord
{
    public Guid ProjectId { get; init; }
    public Guid FeatureId { get; init; }
    public long Version { get; set; }
    public string Data { get; set; } = "{}";
}
