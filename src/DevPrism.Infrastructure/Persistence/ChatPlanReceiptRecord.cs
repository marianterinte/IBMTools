// Spec: 05_DATA_MODEL and 09_CHAT_AND_ACTIONS. Immutable receipt for one approved plan's local action.
namespace DevPrism.Infrastructure.Persistence;

/// <summary>Records which exact chat proposal created the local work item. No external action is represented here.</summary>
public sealed class ChatPlanReceiptRecord
{
    public Guid ProjectId { get; init; }
    public Guid SessionId { get; init; }
    public Guid PlanId { get; init; }
    public Guid PlanVersion { get; init; }
    public Guid FeatureId { get; init; }
    public required string FeatureName { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}
