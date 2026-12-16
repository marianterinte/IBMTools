// Spec: 05_DATA_MODEL and feature-delivery-poc/03. Feature delivery lives independently of chat.
namespace DevPrism.Infrastructure.Persistence;

/// <summary>Stores the proposed target, immutable approved plan, and latest delivery checkpoints.</summary>
public sealed class FeatureDeliveryPlanRecord
{
    public Guid ProjectId { get; init; }
    public Guid Id { get; init; }
    public Guid? FeatureId { get; set; }
    public required string Snapshot { get; set; }
    public string? ApprovedPlan { get; set; }
    public required string State { get; set; }
    public string? Evidence { get; set; }
    public string? Candidate { get; set; }
    public string? Publication { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
