namespace DevPrism.Infrastructure.Persistence;

/// <summary>Generation receipt; only validated results are retained on the project.</summary>
public sealed class FeatureSuggestionRun
{
    public Guid ProjectId { get; init; }
    public Guid Id { get; init; }
    public Guid ContextId { get; init; }
    public Guid ActorId { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public required string Stage { get; set; }
    public string? Problem { get; set; }
    public string? Result { get; set; }
}

/// <summary>Remembers an explicit choice independently of generation history.</summary>
public sealed class FeatureSuggestionChoice
{
    public Guid ProjectId { get; init; }
    public required string Key { get; init; }
    public long Revision { get; set; }
    public bool Dismissed { get; set; }
    public Guid? FeatureId { get; set; }
}
