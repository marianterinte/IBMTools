// ADR-39. Project-scoped model usage without prompt or response contents.
namespace DevPrism.Infrastructure.Persistence;

public sealed class DevelopmentUsageRecord
{
    public Guid Id { get; init; }
    public Guid ProjectId { get; init; }
    public Guid? FeatureId { get; set; }
    public Guid? CorrelationId { get; init; }
    public Guid? ActorId { get; init; }
    public required string Model { get; init; }
    public required string Operation { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public required string Outcome { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
}

public sealed class DevelopmentRateRecord
{
    public Guid ProjectId { get; init; }
    public required string Model { get; init; }
    public decimal InputUsdPerMillion { get; set; }
    public decimal OutputUsdPerMillion { get; set; }
}
