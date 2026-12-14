// Spec: Documentation V2.0/09-demo-echipa.md. Local accounts and feature collaboration evidence.
namespace DevPrism.Infrastructure.Persistence;

/// <summary>Stores the login identity and password hash of a provisioned workstation account.</summary>
public sealed class WorkspaceUser
{
    public Guid Id { get; init; }
    public required string Email { get; init; }
    public required string Name { get; init; }
    public required string PasswordHash { get; set; }
    public bool CanManageWorkstation { get; init; }
}

/// <summary>Grants a workstation account access to exactly one project.</summary>
public sealed class ProjectMembership
{
    public Guid ProjectId { get; init; }
    public Guid UserId { get; init; }
    public bool CanManageProject { get; init; }
}

/// <summary>Records one plain-text comment with its authenticated author.</summary>
public sealed class FeatureComment
{
    public Guid Id { get; init; }
    public Guid ProjectId { get; init; }
    public Guid FeatureId { get; init; }
    public Guid AuthorId { get; init; }
    public required string Text { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Records the first human review of an exact, revision-bound candidate.</summary>
public sealed class RatingConflictReview
{
    public Guid ProjectId { get; init; }
    public Guid FeatureId { get; init; }
    public required string Fingerprint { get; init; }
    public Guid ReviewerId { get; init; }
    public bool Confirmed { get; init; }
    public DateTimeOffset ReviewedAt { get; init; }
}
