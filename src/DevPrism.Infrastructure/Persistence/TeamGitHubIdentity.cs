// Documentation V3/07-monitoring-team-activity.md — explicit project attribution, never a provider credential.
namespace DevPrism.Infrastructure.Persistence;

public sealed class TeamGitHubIdentity
{
    public Guid ProjectId { get; init; }
    public Guid UserId { get; init; }
    public required string AccountId { get; set; }
    public required string Login { get; set; }
}
