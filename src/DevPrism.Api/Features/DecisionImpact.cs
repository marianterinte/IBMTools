// Documentation V3/10-analiza-impactului.md — confirmed links and revision-bound evidence; no provider calls.
namespace DevPrism.Api.Features;

using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class DecisionImpact
{
    private const int FeatureLimit = 200;
    private const int RowLimit = 50;

    internal static void MapDecisionImpact(this RouteGroupBuilder api) => api.MapGet(
        "/projects/{projectId:guid}/features/{featureId:guid}/decisions/{versionId:guid}/impact", Get);

    private static async Task<IResult> Get(Guid projectId, Guid featureId, Guid versionId, DevPrismDbContext db, CancellationToken ct)
    {
        var selected = await db.Decisions.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
            && row.FeatureId == featureId && row.Id == versionId, ct);
        return selected is null ? Results.NotFound() : Results.Ok(await Build(selected, db, ct));
    }

    internal static async Task<IResult> ListLinks(Guid projectId, Guid featureId, HttpContext context, DevPrismDbContext db, CancellationToken ct)
    {
        if (!await db.Features.AnyAsync(row => row.ProjectId == projectId && row.Id == featureId, ct)) return Results.NotFound();
        var row = await db.TeamFeatureWork.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        var data = row is null ? TeamWorkData.Empty : TeamWorkData.Read(row);
        var choices = await db.Decisions.AsNoTracking().Where(item => item.ProjectId == projectId && item.State == DecisionState.Approved)
            .OrderBy(item => item.Key).ThenBy(item => item.FeatureId).Take(81).ToArrayAsync(ct);
        var latest = CurrentLinks(data);
        var active = await ActiveFor(projectId, latest, db, ct);
        var revisions = data.Criteria.ToDictionary(item => item.Id, item => item.Revision);
        var links = latest.Select(link => new LinkState(link, active.GetValueOrDefault((link.DecisionFeatureId, link.Key)),
            NeedsReview(link, active, revisions))).ToArray();
        return Results.Ok(new LinkView(row?.Version ?? 0, choices.Take(80).Select(ToDecision).ToArray(), links,
            choices.Length > 80, context.CanManageProject()));
    }

    internal static async Task<HashSet<Guid>> PendingCriteria(Guid projectId, TeamWorkData data, DevPrismDbContext db, CancellationToken ct)
    {
        var latest = CurrentLinks(data);
        var active = await ActiveFor(projectId, latest, db, ct);
        var revisions = data.Criteria.ToDictionary(item => item.Id, item => item.Revision);
        return latest.Where(link => NeedsReview(link, active, revisions)).Select(link => link.CriterionId).ToHashSet();
    }

    internal static async Task<(TeamWorkData? Data, IResult? Error)> UpdateLink(Guid projectId, LinkInput input, TeamWorkData data,
        Guid actor, DevPrismDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (input.Action is not ("link" or "reverify" or "unchanged") || input.Note?.Trim() is not { Length: > 0 and <= 500 } note
            || note.Any(char.IsControl)) return (null, Results.Problem(statusCode: 400, title: "Select an action and give a short reason."));
        var criterion = data.Criteria.SingleOrDefault(item => item.Id == input.CriterionId && item.Revision == input.CriterionRevision);
        if (criterion is null) return (null, Changed());
        var decision = await db.Decisions.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == input.DecisionId, ct);
        if (decision is null) return (null, Results.NotFound());
        if (decision.State != DecisionState.Approved) return (null, Changed());
        var prior = CurrentLinks(data).SingleOrDefault(item => item.CriterionId == criterion.Id && item.DecisionFeatureId == decision.FeatureId && item.Key == decision.Key);
        if (prior?.DecisionId == decision.Id && prior.CriterionRevision == criterion.Revision)
            return input.Action == "link" ? (data, null) : (null, Changed());
        if (prior?.DecisionId != input.ExpectedDecisionId || (prior is null) != (input.Action == "link")) return (null, Changed());
        if ((data.DecisionLinks?.Length ?? 0) >= 500) return (null, Results.Problem(statusCode: 409, title: "Decision link history reached its limit."));
        var next = input.Action == "reverify" ? criterion with { Revision = criterion.Revision + 1,
            SupersededCheckRun = data.Coverage().Single(item => item.CriterionId == criterion.Id).Check?.RunId ?? criterion.SupersededCheckRun } : criterion;
        var link = new DecisionCriterionLink(decision.FeatureId, decision.Key, decision.Id, decision.Revision,
            criterion.Id, next.Revision, actor, clock.GetUtcNow(), note, input.Action);
        return (data with { Revision = data.Revision + 1, Criteria = data.Criteria.Select(item => item.Id == next.Id ? next : item).ToArray(),
            DecisionLinks = (data.DecisionLinks ?? []).Append(link).ToArray() }, null);
    }

    internal static async Task<Report> Build(DecisionVersionRecord selected, DevPrismDbContext db, CancellationToken ct)
    {
        var current = await db.Decisions.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == selected.ProjectId
            && item.FeatureId == selected.FeatureId && item.Key == selected.Key && item.State == DecisionState.Approved, ct);
        var project = await db.Projects.AsNoTracking().Where(item => item.Id == selected.ProjectId)
            .Select(item => new { item.GitHubRepository, item.TeamTargetBranch }).SingleAsync(ct);
        // Filter on persisted links before applying the cap; ordinary review records don't consume the scan budget.
        var rows = await db.TeamFeatureWork.FromSql($"SELECT * FROM team_feature_work WHERE \"ProjectId\" = {selected.ProjectId} AND \"Data\" -> 'decisionLinks' @> {JsonLink(selected.FeatureId, selected.Key)}::jsonb")
            .AsNoTracking().OrderBy(item => item.FeatureId).Take(FeatureLimit + 1).ToArrayAsync(ct);
        var ids = rows.Take(FeatureLimit).Select(item => item.FeatureId).ToArray();
        var features = await db.Features.AsNoTracking().Where(item => item.ProjectId == selected.ProjectId && ids.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, ct);
        var result = new List<ImpactRow>();
        foreach (var row in rows.Take(FeatureLimit))
        {
            if (!features.TryGetValue(row.FeatureId, out var feature)) continue;
            var data = TeamWorkData.Read(row);
            var present = data.Criteria.ToDictionary(item => item.Id);
            var coverage = data.Coverage().ToDictionary(item => item.CriterionId);
            var links = selected.State == DecisionState.Superseded
                ? (data.DecisionLinks ?? []).Where(item => item.DecisionId == selected.Id && present.ContainsKey(item.CriterionId))
                    .GroupBy(item => item.CriterionId).Select(group => group.Last())
                : CurrentLinks(data).Where(item => item.DecisionFeatureId == selected.FeatureId && item.Key == selected.Key);
            foreach (var link in links)
            {
                var currentCriterion = present[link.CriterionId];
                var pull = data.Pull;
                var matchingTarget = pull is not null && string.Equals(project.GitHubRepository, pull.Repo, StringComparison.OrdinalIgnoreCase)
                    && (project.TeamTargetBranch is null || pull.Branch == project.TeamTargetBranch);
                var evidence = coverage[currentCriterion.Id];
                var state = selected.State == DecisionState.Draft ? "WouldNeedReview" : selected.State == DecisionState.Superseded
                    ? "Historical" : link.DecisionId != selected.Id || link.CriterionRevision != currentCriterion.Revision ? "NeedsRevalidation"
                    : evidence.Passed && (pull is null || matchingTarget) ? "RecordedEvidence" : "EvidenceNeeded";
                // Observations below describe the currently stored target, never a historical approval on this rule.
                result.Add(new(feature.Id, feature.Name, currentCriterion.Id, currentCriterion.Text, currentCriterion.Revision, link.DecisionRevision,
                    link.CriterionRevision, state, matchingTarget ? pull!.Url : null, matchingTarget ? pull!.Head : null,
                    matchingTarget ? pull!.ObservedAt : null, matchingTarget ? pull!.CheckCoverage : pull is null ? null : "TargetChanged",
                    matchingTarget ? evidence.Check?.Name : null, matchingTarget ? evidence.Check?.RunId : null,
                    matchingTarget ? evidence.Check?.Result : null, (matchingTarget || pull is null) ? evidence.Verdict?.Passed : null,
                    data.Reviews.Length > 0));
            }
        }
        var possible = selected.State == DecisionState.Draft
            ? await ProjectBrain.Discover(selected.ProjectId, selected.Statement, selected.FeatureId, db, ct) : null;
        var mapped = result.Select(item => item.FeatureId).ToHashSet();
        return new(ToDecision(selected), current is null ? null : ToDecision(current), result.Take(RowLimit).ToArray(),
            possible?.Matches.Where(item => !mapped.Contains(item.FeatureId)).ToArray() ?? [],
            rows.Length > FeatureLimit || result.Count > RowLimit || possible?.Coverage == "Partial");
    }

    private static string JsonLink(Guid feature, string key) => System.Text.Json.JsonSerializer.Serialize(new[] { new { decisionFeatureId = feature, key } });

    private static DecisionCriterionLink[] CurrentLinks(TeamWorkData data)
    {
        var ids = data.Criteria.Select(item => item.Id).ToHashSet();
        return (data.DecisionLinks ?? []).Where(item => ids.Contains(item.CriterionId)).GroupBy(item => (item.CriterionId, item.DecisionFeatureId, item.Key))
            .Select(group => group.Last()).ToArray();
    }

    private static bool NeedsReview(DecisionCriterionLink link, Dictionary<(Guid, string), Decision> active, Dictionary<Guid, int> revisions) =>
        active.GetValueOrDefault((link.DecisionFeatureId, link.Key))?.Id != link.DecisionId || revisions[link.CriterionId] != link.CriterionRevision;

    private static async Task<Dictionary<(Guid, string), Decision>> ActiveFor(Guid projectId, DecisionCriterionLink[] links, DevPrismDbContext db, CancellationToken ct)
    {
        if (links.Length == 0) return [];
        var features = links.Select(item => item.DecisionFeatureId).Distinct().ToArray();
        var keys = links.Select(item => item.Key).Distinct().ToArray();
        return (await db.Decisions.AsNoTracking().Where(item => item.ProjectId == projectId && item.State == DecisionState.Approved
            && features.Contains(item.FeatureId) && keys.Contains(item.Key)).ToArrayAsync(ct)).ToDictionary(item => (item.FeatureId, item.Key), ToDecision);
    }

    private static Decision ToDecision(DecisionVersionRecord row) => new(row.Id, row.FeatureId, row.Key, row.Revision, row.State.ToString(), row.Statement);
    private static IResult Changed() => Results.Problem(statusCode: 409, title: "The criterion, decision or link changed. Reload the review.");

    internal sealed record LinkInput(long Version, Guid CriterionId, int CriterionRevision, Guid DecisionId, Guid? ExpectedDecisionId, string? Action, string? Note);
    internal sealed record Decision(Guid Id, Guid FeatureId, string Key, int Revision, string State, string Statement);
    internal sealed record LinkState(DecisionCriterionLink Link, Decision? Active, bool NeedsRevalidation);
    internal sealed record LinkView(long Version, Decision[] Decisions, LinkState[] Links, bool Partial, bool CanManage);
    internal sealed record ImpactRow(Guid FeatureId, string Feature, Guid CriterionId, string Criterion, int CriterionRevision,
        int LinkedDecisionRevision, int LinkedCriterionRevision, string State, string? PullUrl, string? Head, DateTimeOffset? ObservedAt,
        string? CheckCoverage, string? Check, long? CheckRun, string? CheckResult, bool? ManualPassed, bool HasReviewHistory);
    internal sealed record Report(Decision Decision, Decision? Current, ImpactRow[] Rows, ProjectBrain.Match[] Possible, bool Partial);
}
