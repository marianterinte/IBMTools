// Spec: Documentation/dev-prism-ai-specs/05_DATA_MODEL.md (project scope).
namespace DevPrism.Infrastructure.Persistence;

/// <summary>A local workspace owned by the authenticated operator.</summary>
public sealed class ProjectRecord
{
    public Guid Id { get; init; }
    public Guid OwnerId { get; init; }
    public required string Slug { get; init; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public long Version { get; set; } = 1;
    public string? BackendStack { get; set; }
    public string? FrontendStack { get; set; }
    public string? GitHubRepository { get; set; }
    public string? TeamTargetBranch { get; set; }
    public string? CodeRules { get; set; }
    public long? CodeRulesRevision { get; set; }
    public string? Provisioning { get; set; }
    public string? StarterTemplate { get; set; }
    public bool? SemanticAnalysisEnabled { get; set; }
}
