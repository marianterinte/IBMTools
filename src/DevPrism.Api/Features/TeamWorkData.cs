// Documentation V3/03-review-si-dovezi.md — criterion identity and the active review target.
namespace DevPrism.Api.Features;

using System.Text.Json;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;

internal sealed record TeamCriterion(Guid Id, int Revision, string Text, string Mode, string? CheckKey, string? CheckRepoId = null,
    long? SupersededCheckRun = null);
internal sealed record TeamVerdict(Guid CriterionId, int Revision, string? Head, Guid Actor, bool Passed, string Note, DateTimeOffset At,
    string? PullId = null, string? CriterionText = null);
internal sealed record TeamReview(int Revision, string? Head, Guid Actor, DateTimeOffset At, string? Base = null, string? PullId = null,
    DateTimeOffset? SupersededAt = null, long[]? CheckRuns = null);
internal sealed record MemoryReview(Guid FeatureId, string Kind, string EvidenceKey, string Verdict, string Note, Guid Actor, DateTimeOffset At,
    string? Source = null, string? SourceRevision = null, string? SourceExcerpt = null, string? ProposedExcerpt = null,
    string? Origin = null, Guid? SourceId = null);
internal sealed record DecisionCriterionLink(Guid DecisionFeatureId, string Key, Guid DecisionId, int DecisionRevision,
    Guid CriterionId, int CriterionRevision, Guid Actor, DateTimeOffset At, string Note, string Action);
internal sealed record TeamWorkData(TeamCriterion[] Criteria, int Revision, Guid? Reviewer, bool Requested, TeamPullObservation? Pull,
    TeamVerdict[] Verdicts, TeamReview[] Reviews, TeamPullObservation[] PriorPulls, MemoryReview[]? Relationships = null,
    DecisionCriterionLink[]? DecisionLinks = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static TeamWorkData Empty { get; } = new([], 0, null, false, null, [], [], []);
    internal static TeamWorkData Read(TeamFeatureWorkRecord row) => JsonSerializer.Deserialize<TeamWorkData>(row.Data, Json) ?? Empty;
    internal string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>Projects current evidence; results on a previous head or criterion revision stay in history.</summary>
    internal CriterionStatus[] Coverage() => Criteria.Select(criterion =>
    {
        var check = Pull is not null && Pull.RepoId == criterion.CheckRepoId
            ? Pull.Checks.FirstOrDefault(item => item.Key == criterion.CheckKey) : null;
        var verdict = Verdicts.LastOrDefault(item => item.CriterionId == criterion.Id && item.Revision == criterion.Revision
            && item.Head == Pull?.Head && item.PullId == Pull?.PullId && item.Actor == Reviewer);
        var passed = (criterion.Mode == "manual" || Pull?.CheckCoverage == "Read" && check?.Result == "success" && check.RunId != criterion.SupersededCheckRun)
            && (criterion.Mode == "automatic" || verdict?.Passed == true);
        return new CriterionStatus(criterion.Id, passed, check, verdict);
    }).ToArray();

    /// <summary>Final approval belongs to the exact requirements, reviewer, PR head and integration base.</summary>
    internal bool HasCurrentReview()
    {
        if (!Requested || Pull?.State == "Closed" || Criteria.Length == 0) return false;
        var coverage = Coverage();
        if (coverage.Any(item => !item.Passed)) return false;
        var runs = EvidenceRuns(coverage);
        return Reviews.Any(review => review.Revision == Revision && review.Actor == Reviewer && review.Head == Pull?.Head
            && review.Base == Pull?.Base && review.PullId == Pull?.PullId && review.SupersededAt == null
            && runs.SequenceEqual(review.CheckRuns ?? []));
    }

    /// <summary>IDs of the observed runs, so a CI rerun on the same commit cannot inherit the earlier approval.</summary>
    internal static long[] EvidenceRuns(CriterionStatus[] coverage) => coverage.Where(item => item.Check is not null)
        .Select(item => item.Check!.RunId).Distinct().Order().ToArray();

    internal sealed record CriterionStatus(Guid CriterionId, bool Passed, TeamCheck? Check, TeamVerdict? Verdict, bool DecisionChanged = false);
}
