namespace DevPrism.Infrastructure.Persistence;

/// <summary>Latest reviewed-input snapshot for one project member, retained across API restarts.</summary>
public sealed class FeatureSuggestionContextRecord
{
    public Guid ProjectId { get; init; }
    public Guid UserId { get; init; }
    public Guid Id { get; set; }
    public DateTimeOffset PreparedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public required string Snapshot { get; set; }
}
