// Documentation V3/03-review-si-dovezi.md and 04-lucru-in-echipa.md — a separate, project-scoped review path for existing PRs.
namespace DevPrism.Api.Features;

using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;

internal static partial class TeamDelivery
{
    internal static void MapTeamDelivery(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{projectId:guid}");
        project.MapGet("/team/members", Members).Produces<Member[]>().Produces(404);
        project.MapGet("/team/review-queue", Queue).Produces<QueueItem[]>().Produces(404);
        var feature = project.MapGroup("/features/{featureId:guid}/team-delivery");
        feature.MapGet("", Get).Produces<View>().Produces(404);
        feature.MapGet("/memory", ReadMemory).Produces<ProjectBrain.Report>().Produces(404);
        feature.MapPost("/memory", ReviewMemory).AllowProjectMember().Produces<View>().Produces(403).Produces(404).ProducesProblem(409);
        feature.MapPost("/semantic-review", ReviewSemantic).AllowProjectMember();
        feature.MapGet("/decision-links", DecisionImpact.ListLinks);
        feature.MapPost("/decision-links", UpdateDecisionLink).AllowProjectMember();
        feature.MapPut("/criteria", SaveCriteria).AllowProjectMember().Produces<View>().Produces(403).Produces(404).ProducesProblem(409);
        feature.MapPost("/pull", Pull).AllowProjectMember().Produces<View>().Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(502);
        feature.MapPost("/request", RequestReview).AllowProjectMember().Produces<View>().Produces(403).Produces(404).ProducesProblem(409);
        feature.MapPost("/verdict", VerifyCriterion).AllowProjectMember().Produces<View>().Produces(403).Produces(404).ProducesProblem(409);
        feature.MapPost("/approve", Approve).AllowProjectMember().Produces<View>().Produces(403).Produces(404).ProducesProblem(409);
    }

    private static Task<Member[]> Members(Guid projectId, DevPrismDbContext db, CancellationToken ct) =>
        (from membership in db.ProjectMemberships.AsNoTracking()
         join user in db.WorkspaceUsers.AsNoTracking() on membership.UserId equals user.Id
         where membership.ProjectId == projectId
         orderby user.Name, user.Id
         select new Member(user.Id, user.Name)).ToArrayAsync(ct);

    /// <summary>Lists open review requests assigned to the authenticated user.</summary>
    private static async Task<QueueItem[]> Queue(Guid projectId, DevPrismDbContext db, CancellationToken ct)
    {
        var actor = db.WorkspaceUserId;
        var rows = await (from row in db.TeamFeatureWork.AsNoTracking()
                          join feature in db.Features.AsNoTracking() on new { row.ProjectId, Id = row.FeatureId } equals new { feature.ProjectId, feature.Id }
                          where row.ProjectId == projectId && feature.ArchivedAt == null && feature.DoneAt == null
                          orderby feature.Name, feature.Id
                          select new { feature.Id, feature.Name, row.Data, row.Version }).ToArrayAsync(ct);
        var queue = new List<QueueItem>();
        foreach (var row in rows)
        {
            var data = TeamWorkData.Read(new() { Version = row.Version, Data = row.Data });
            if (data.Requested && data.Reviewer == actor && (!data.HasCurrentReview()
                || (await DecisionImpact.PendingCriteria(projectId, data, db, ct)).Count > 0)) queue.Add(new(row.Id, row.Name));
        }
        return queue.ToArray();
    }

    private static async Task<IResult> Get(Guid projectId, Guid featureId, HttpContext context, DevPrismDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var feature = await db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == featureId, ct);
        if (feature is null) return Results.NotFound();
        var row = await db.TeamFeatureWork.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, ct);
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        var data = row is null ? TeamWorkData.Empty : TeamWorkData.Read(row);
        return Results.Ok(await CurrentView(feature, row?.Version ?? 0, data, project, context, db, clock, ct));
    }

    private static async Task<IResult> ReadMemory(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct)
    {
        var feature = await db.Features.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Id == featureId, ct);
        if (feature is null) return Results.NotFound();
        var row = await db.TeamFeatureWork.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        return Results.Ok(await ReadCurrentMemory(feature, row is null ? TeamWorkData.Empty : TeamWorkData.Read(row), db, ct));
    }

    /// <summary>Records a relationship against evidence resolved again by the server.</summary>
    private static Task<IResult> ReviewMemory(Guid projectId, Guid featureId, MemoryInput input, HttpContext context, DevPrismDbContext db,
        TimeProvider clock, CancellationToken ct) => Change(projectId, featureId, input.Version, context, db, clock, ct, async (state, data) =>
    {
        if (!state.Owner && !CanReview(state, data)) return Denied();
        var note = input.Note?.Trim();
        if (input.Verdict is not ("duplicate" or "extends" or "related" or "dismissed" or "resolved" or "confirmed-conflict")
            || note is not { Length: > 0 and <= 500 } || note.Any(char.IsControl)) return Invalid("Choose a relationship and enter a short reason.");
        var memory = await ReadCurrentMemory(state.Feature, data, db, ct);
        var match = memory.Matches.FirstOrDefault(item => item.EvidenceKey == input.EvidenceKey);
        if (match is null) return Conflict("Project memory changed. Reload the candidate before recording a verdict.");
        if (match.Kind == "Possible conflict" && (!context.CanManageProject() || input.Verdict is not ("dismissed" or "resolved" or "confirmed-conflict"))) return Denied();
        if (match.Kind != "Possible conflict" && input.Verdict is ("resolved" or "confirmed-conflict")) return Invalid("This candidate is not a possible conflict.");
        var review = new MemoryReview(match.FeatureId, match.Kind, match.EvidenceKey, input.Verdict!, note, state.Actor, clock.GetUtcNow(),
            match.Source, match.Revision, match.Excerpt, match.ProposedExcerpt);
        if (data.Relationships?.LastOrDefault(item => item.EvidenceKey == match.EvidenceKey) is { } previous
            && previous.Verdict == review.Verdict && previous.Note == review.Note && previous.Actor == state.Actor) return data;
        return data with { Relationships = (data.Relationships ?? []).Append(review).ToArray() };
    });

    private static Task<IResult> ReviewSemantic(Guid projectId, Guid featureId, SemanticReviewInput input, HttpContext context,
        DevPrismDbContext db, IMemoryCache cache, TimeProvider clock, CancellationToken ct) =>
        Change(projectId, featureId, input.Version, context, db, clock, ct, async (state, data) =>
        {
            if (!state.Owner && !CanReview(state, data)) return Denied();
            var note = input.Note?.Trim();
            if (input.Verdict is not ("confirmed" or "dismissed" or "clarify") || note is not { Length: > 0 and <= 500 }
                || note.Any(char.IsControl)) return Invalid("Choose a verdict and enter a short reason.");
            var match = await SemanticMemory.Resolve(projectId, featureId, state.Actor, input.Receipt, input.Source, db, cache, ct);
            if (match is null) return Conflict("The semantic result expired or the evidence changed. Analyze again.");
            if (match.Kind == "conflict" && input.Verdict == "confirmed" && !context.CanManageProject()) return Denied();
            if (match.Kind == "uncertain" && input.Verdict == "confirmed") return Invalid("Clarify an uncertain candidate before confirming a relationship.");
            var key = $"ai:{match.EvidenceKey}";
            var history = data.Relationships ?? [];
            if (history.LastOrDefault(item => item.EvidenceKey == key) is { } previous && previous.Verdict == input.Verdict
                && previous.Note == note && previous.Actor == state.Actor) return data;
            return data with { Relationships = history.Append(new MemoryReview(match.Source.FeatureId, match.Kind, key, input.Verdict,
                note, state.Actor, clock.GetUtcNow(), match.Source.Kind, match.Source.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                match.SourceQuote, match.ProposedQuote, "Semantic", match.Source.SourceId)).ToArray() };
        }, underLock: true);

    private static Task<IResult> UpdateDecisionLink(Guid projectId, Guid featureId, DecisionImpact.LinkInput input, HttpContext context,
        DevPrismDbContext db, TimeProvider clock, CancellationToken ct) =>
        Change(projectId, featureId, input.Version, context, db, clock, ct, async (state, data) =>
        {
            if (!context.CanManageProject() && !CanReview(state, data)) return Denied();
            var (updated, error) = await DecisionImpact.UpdateLink(projectId, input, data, state.Actor, db, clock, ct);
            return error is not null ? Result.From(error) : updated!;
        }, underLock: true);

    private static Task<ProjectBrain.Report> ReadCurrentMemory(FeatureRecord feature, TeamWorkData data, DevPrismDbContext db, CancellationToken ct) =>
        ProjectBrain.Discover(feature.ProjectId, string.Join('\n', new[] { feature.Name, feature.Description }.Concat(data.Criteria.Select(item => item.Text))),
            feature.Id, db, ct, (data.Relationships ?? []).GroupBy(item => item.EvidenceKey)
                .Where(group => group.Last().Verdict is "resolved" or "dismissed").Select(group => group.Key).ToHashSet(StringComparer.Ordinal));

    private static Task<IResult> SaveCriteria(Guid projectId, Guid featureId, CriteriaInput input, HttpContext context, DevPrismDbContext db,
        TimeProvider clock, CancellationToken ct) => Change(projectId, featureId, input.Version, context, db, clock, ct, async (state, data) =>
    {
        if (input.Items is not { Length: <= 12 } || input.Items.Any(item => item is null || item.Text?.Trim() is not { Length: > 0 and <= 300 }
            || item.Text.Any(char.IsControl) || item.Mode is not ("automatic" or "manual" or "both") || item.CheckKey?.Length > 300)
            || input.Items.Where(item => item.Id != null).GroupBy(item => item.Id).Any(group => group.Count() > 1))
            return Invalid("Enter up to twelve valid, distinct criteria.");
        var criteria = new List<TeamCriterion>();
        foreach (var edit in input.Items)
        {
            var prior = edit.Id is Guid id ? data.Criteria.FirstOrDefault(item => item.Id == id) : null;
            if (edit.Id is not null && prior is null) return Conflict("A criterion changed. Reload review.");
            var check = edit.Mode == "manual" ? null : edit.CheckKey;
            var observed = check is not null && data.Pull?.Checks.Any(item => item.Key == check) == true;
            if (check is not null && !observed && check != prior?.CheckKey) return Invalid("Select a check observed for this pull request.");
            var repoId = check is null ? null : observed ? data.Pull!.RepoId : prior?.CheckRepoId;
            var text = edit.Text!.Trim();
            var unchanged = prior is not null && prior.Text == text && prior.Mode == edit.Mode && prior.CheckKey == check && prior.CheckRepoId == repoId;
            if (!state.Owner && (!CanReview(state, data) || prior is null || prior.Text != text || prior.Mode != edit.Mode)) return Denied();
            criteria.Add(new(prior?.Id ?? Guid.NewGuid(), unchanged ? prior!.Revision : (prior?.Revision ?? 0) + 1, text, edit.Mode!, check, repoId,
                check == prior?.CheckKey && repoId == prior?.CheckRepoId ? prior?.SupersededCheckRun : null));
        }
        if (!state.Owner && !criteria.Select(item => item.Id).SequenceEqual(data.Criteria.Select(item => item.Id))) return Denied();
        if (data.Criteria.SequenceEqual(criteria)) return data;
        return data with { Criteria = [.. criteria], Revision = data.Revision + 1, Requested = !state.Owner && data.Requested };
    });

    private static Task<IResult> Pull(Guid projectId, Guid featureId, PullInput input, HttpContext context, DevPrismDbContext db,
        TeamGitHub github, GitHubAuthorization authorization, TimeProvider clock, CancellationToken ct) => Change(projectId, featureId, input.Version, context, db, clock, ct, async (state, data) =>
    {
        if (!state.Owner && (data.Pull is null || input.Number != data.Pull.Number || state.Actor != data.Reviewer)) return Denied();
        if (GitHubRepoRef.Parse(state.Project.GitHubRepository) is not { } repo || input.Number <= 0)
            return Invalid("Configure the repository and enter a positive GitHub pull request number.");
        var remote = await ObservePull(state.Project, repo, input.Number, github, authorization, ct);
        if (remote.Pull is not { } pull) return ProviderFailure(remote.Status);
        var branch = state.Project.TeamTargetBranch;
        if (branch is not null && pull.Branch != branch) return Conflict("The pull request targets a different branch than this project allows.");
        if (data.Pull is { } existing && existing.Number == pull.Number && existing.Repo == pull.Repo && existing.PullId != pull.PullId)
            return Conflict("The provider returned a different pull request identity. Check the project repository.");
        // A new head keeps the request in the reviewer's queue, but prior checks no longer satisfy it.
        var changedTarget = data.Pull is { } previous && (previous.PullId != pull.PullId || previous.RepoId != pull.RepoId);
        var history = data.Pull is { } old && (changedTarget || old.Head != pull.Head || old.Base != pull.Base)
            ? data.PriorPulls.Where(item => (item.PullId, item.Head, item.Base) != (old.PullId, old.Head, old.Base))
                .Append(old).TakeLast(30).ToArray() : data.PriorPulls;
        return data with { Pull = pull, PriorPulls = history, Requested = !changedTarget && data.Requested };
    });

    private static Task<IResult> RequestReview(Guid projectId, Guid featureId, RequestInput input, HttpContext context, DevPrismDbContext db,
        TimeProvider clock, CancellationToken ct) => Change(projectId, featureId, input.Version, context, db, clock, ct, async (state, data) =>
    {
        if (!state.Owner) return Denied();
        if (data.Criteria.Length == 0 || input.Reviewer == state.Actor || input.Reviewer == state.Feature.CreatedBy
            || !await db.ProjectMemberships.AnyAsync(row => row.ProjectId == projectId && row.UserId == input.Reviewer, ct))
            return Invalid("Add a criterion and select a different project member to review it.");
        return data with { Reviewer = input.Reviewer, Requested = true };
    });

    private static Task<IResult> VerifyCriterion(Guid projectId, Guid featureId, VerdictInput input, HttpContext context, DevPrismDbContext db,
        TeamGitHub github, GitHubAuthorization authorization, TimeProvider clock, CancellationToken ct) => Change(projectId, featureId, input.Version, context, db, clock, ct, async (state, data) =>
    {
        if (!CanReview(state, data)) return Denied();
        if (data.Criteria.FirstOrDefault(item => item.Id == input.Criterion) is not { } criterion || criterion.Mode == "automatic"
            || criterion.Revision != input.CriterionRevision || input.Head != data.Pull?.Head) return Conflict("The reviewed criterion or head changed.");
        var note = input.Note?.Trim();
        if (note is not { Length: > 0 and <= 500 } || note.Any(char.IsControl)) return Invalid("Add a short note about what you verified.");
        var current = await ConfirmHead(state, data, github, authorization, ct);
        if (current.Error is { } error) return Result.From(error);
        if (input.Passed is not bool passed) return Invalid("Select an explicit verification result.");
        var verdict = new TeamVerdict(criterion.Id, criterion.Revision, input.Head, state.Actor, passed, note, clock.GetUtcNow(),
            current.Pull?.PullId, criterion.Text);
        var previous = data.Verdicts.LastOrDefault(item => item.CriterionId == criterion.Id && item.Revision == criterion.Revision
            && item.Actor == state.Actor && item.Head == input.Head && item.PullId == verdict.PullId);
        if (previous is not null && previous.Passed == verdict.Passed && previous.Note == verdict.Note) return data with { Pull = current.Pull };
        return data with { Pull = current.Pull, Verdicts = data.Verdicts.Append(verdict).ToArray(),
            Reviews = data.Reviews.Select(review => review.Revision == data.Revision && review.Head == input.Head && review.Actor == state.Actor && review.PullId == verdict.PullId
                && review.SupersededAt is null ? review with { SupersededAt = verdict.At } : review).ToArray() };
    });

    private static Task<IResult> Approve(Guid projectId, Guid featureId, ApproveInput input, HttpContext context, DevPrismDbContext db,
        TeamGitHub github, GitHubAuthorization authorization, TimeProvider clock, CancellationToken ct) => Change(projectId, featureId, input.Version, context, db, clock, ct, async (state, data) =>
    {
        if (!CanReview(state, data)) return Denied();
        if (input.Head != data.Pull?.Head) return Conflict("The reviewed pull request head changed.");
        var current = await ConfirmHead(state, data, github, authorization, ct);
        if (current.Error is { } error) return Result.From(error);
        var checkedData = data with { Pull = current.Pull };
        if (current.Pull?.State == "Closed") return Conflict("The pull request closed without merging.");
        var coverage = checkedData.Coverage();
        if (data.Criteria.Length == 0 || coverage.Any(item => !item.Passed))
            return Conflict("At least one criterion still needs evidence on the reviewed target.");
        var runs = TeamWorkData.EvidenceRuns(coverage);
        if (!runs.SequenceEqual(TeamWorkData.EvidenceRuns(data.Coverage())))
            return Conflict("The CI runs changed. Refresh the pull request and review the new evidence before approving.");
        if (checkedData.HasCurrentReview()) return checkedData;
        return checkedData with { Reviews = data.Reviews.Append(new TeamReview(data.Revision, input.Head, state.Actor, clock.GetUtcNow(),
            current.Pull?.Base, current.Pull?.PullId, CheckRuns: runs)).ToArray() };
    }, validateApproval: true);

    /// <summary>Re-reads the PR before a verdict so a moved target never silently receives the earlier review.</summary>
    private static async Task<(TeamPullObservation? Pull, IResult? Error)> ConfirmHead(State state, TeamWorkData data, TeamGitHub github,
        GitHubAuthorization authorization, CancellationToken ct)
    {
        if (data.Pull is not { } saved) return (null, null);
        if (!MatchesTarget(state.Project, saved))
            return (null, Conflict("The configured repository or target branch changed.").Error);
        var observed = await ObservePull(state.Project, saved.Repo, saved.Number, github, authorization, ct);
        if (observed.Pull is not { } pull) return (null, ProviderFailure(observed.Status).Error);
        if (pull.Head != saved.Head || pull.PullId != saved.PullId || pull.RepoId != saved.RepoId || pull.Branch != saved.Branch || pull.Base != saved.Base)
            return (null, Conflict("The pull request changed. Refresh its checks before reviewing again.").Error);
        return (pull, null);
    }

    /// <summary>Reuses a live setup grant only after confirming the exact provisioned repository.</summary>
    private static async Task<(string Status, TeamPullObservation? Pull)> ObservePull(ProjectRecord project, string repo, int number,
        TeamGitHub github, GitHubAuthorization authorization, CancellationToken ct)
    {
        var grant = ProjectEndpoints.ProvisionedRepositoryGrant(project, repo, authorization);
        if (grant is null)
        {
            var read = await github.Observe(project.Id, repo, number, ct);
            return ProjectEndpoints.IsProvisionedRepository(project, repo) && read.Status is ("NotFoundOrPrivate" or "AccessDenied")
                ? ("RepositoryAuthorization", null) : read;
        }
        var identity = await GitHubRepositoryProvisioning.VerifiedNode(repo, project.Id, grant, ct);
        if (identity is null || ProjectEndpoints.ProvisionedRepositoryGrant(project, repo, authorization) != grant)
            return ("RepositoryAuthorization", null);
        var observed = await github.Observe(project.Id, repo, number, ct, grant);
        return observed.Pull is { } pull && pull.RepoId != identity ? ("UnverifiedResponse", null) : observed;
    }

    /// <summary>Commits changes with both project and feature revisions still current after any provider read.</summary>
    private static async Task<IResult> Change(Guid projectId, Guid featureId, long version, HttpContext context, DevPrismDbContext db,
        TimeProvider clock, CancellationToken ct, Func<State, TeamWorkData, Task<Result>> update, bool validateApproval = false, bool underLock = false)
    {
        if (db.WorkspaceUserId is not Guid actor) return Results.Unauthorized();
        var feature = await db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == featureId, ct);
        if (feature is null) return Results.NotFound();
        if (feature.ArchivedAt is not null || feature.DoneAt is not null) return Conflict("Reopen the feature before changing its review.").Error!;
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        var row = await db.TeamFeatureWork.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, ct);
        if ((row?.Version ?? 0) != version) return Conflict("Feature review changed. Reload before retrying.").Error!;
        var state = new State(actor, context.CanManageProject() || feature.CreatedBy == actor, feature, project);
        var prior = row is null ? TeamWorkData.Empty : TeamWorkData.Read(row);
        Result? result = underLock ? null : await update(state, prior);
        if (result?.Error is { } earlyError) return earlyError;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var locked = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM projects WHERE id = {projectId} AND version = {project.Version} FOR UPDATE").ToArrayAsync(ct);
            if (locked.Length != 1 || !await db.Features.AnyAsync(item => item.Id == featureId && item.ProjectId == projectId
                && item.Version == feature.Version && item.LifecycleRevision == feature.LifecycleRevision && item.DoneAt == null && item.ArchivedAt == null, ct))
                return Conflict("Project or feature changed. Reload review.").Error!;
            var role = await db.ProjectMemberships.Where(item => item.ProjectId == projectId && item.UserId == actor)
                .Select(item => (bool?)item.CanManageProject).SingleOrDefaultAsync(ct);
            if (role is null) return Results.NotFound();
            if (role.Value != context.CanManageProject()) return Denied().Error!;
            var currentVersion = await db.TeamFeatureWork.Where(item => item.ProjectId == projectId && item.FeatureId == featureId)
                .Select(item => (long?)item.Version).SingleOrDefaultAsync(ct) ?? 0;
            if (currentVersion != version) return Conflict("Feature review changed. Reload before retrying.").Error!;
            result ??= await update(state, prior);
            if (result.Error is { } error) return error;
            var data = result.Data!;
            var pendingImpact = await DecisionImpact.PendingCriteria(projectId, data, db, ct);
            if (validateApproval && pendingImpact.Count > 0)
                return Conflict("A linked decision changed. Revalidate its criteria before approving evidence.").Error!;
            if (validateApproval && HasUnresolvedConflict(await ReadCurrentMemory(feature, data, db, ct), data))
                return Conflict("A possible project-memory conflict needs a manager's resolution before approval.").Error!;
            if (ReferenceEquals(prior, data))
                return Results.Ok(await CurrentView(feature, version, data, project, context, db, clock, ct, pendingImpact));
            if (row is null)
            {
                row = new() { ProjectId = projectId, FeatureId = featureId };
                db.TeamFeatureWork.Add(row);
            }
            row.Version++;
            row.Data = data.Serialize();
            var view = await CurrentView(feature, row.Version, data, project, context, db, clock, ct, pendingImpact);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(view);
        }
        catch (DbUpdateConcurrencyException) { return Conflict("Feature review changed. Reload before retrying.").Error!; }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return Conflict("Feature review changed. Reload before retrying.").Error!; }
    }

    private static async Task<View> CurrentView(FeatureRecord feature, long version, TeamWorkData data, ProjectRecord project,
        HttpContext context, DevPrismDbContext db, TimeProvider clock, CancellationToken ct, HashSet<Guid>? pending = null)
    {
        var view = Summary(feature, version, data, project, context, db, clock);
        pending ??= await DecisionImpact.PendingCriteria(feature.ProjectId, data, db, ct);
        if (pending.Count > 0) return view with { Ready = false, Coverage = view.Coverage.Select(item => pending.Contains(item.CriterionId)
            ? item with { Passed = false, DecisionChanged = true } : item).ToArray() };
        return view.Ready && HasUnresolvedConflict(await ReadCurrentMemory(feature, data, db, ct), data) ? view with { Ready = false } : view;
    }

    private static View Summary(FeatureRecord feature, long version, TeamWorkData data, ProjectRecord project, HttpContext context, DevPrismDbContext db, TimeProvider clock)
    {
        data = data with { PriorPulls = data.PriorPulls.Where(pull => MatchesTarget(project, pull)).ToArray() };
        if (data.Pull is { } saved && !MatchesTarget(project, saved))
            data = data with { Pull = null, Requested = false,
                Verdicts = data.Verdicts.Where(item => item.PullId != saved.PullId).ToArray(),
                Reviews = data.Reviews.Where(item => item.PullId != saved.PullId).ToArray() };
        var current = data.Pull is null || MatchesTarget(project, data.Pull) && clock.GetUtcNow() - data.Pull.ObservedAt <= TimeSpan.FromMinutes(5);
        return new(version, feature.CreatedBy, GitHubRepoRef.Parse(project.GitHubRepository), context.CanManageProject() || feature.CreatedBy == db.WorkspaceUserId,
            data.Requested && data.Reviewer == db.WorkspaceUserId && feature.CreatedBy != db.WorkspaceUserId, data, data.Coverage(), current,
            current && data.HasCurrentReview());
    }

    private static bool MatchesTarget(ProjectRecord project, TeamPullObservation pull) =>
        string.Equals(project.GitHubRepository, pull.Repo, StringComparison.OrdinalIgnoreCase)
        && (project.TeamTargetBranch is null || project.TeamTargetBranch == pull.Branch);

    private static bool HasUnresolvedConflict(ProjectBrain.Report memory, TeamWorkData data) => memory.Matches.Any(item =>
        item.Kind == "Possible conflict" && data.Relationships?.LastOrDefault(review => review.EvidenceKey == item.EvidenceKey)?.Verdict is not ("resolved" or "dismissed"));

    private static bool CanReview(State state, TeamWorkData data) => data.Requested && data.Reviewer == state.Actor && state.Feature.CreatedBy != state.Actor;
    private static Result Denied() => Result.From(Results.StatusCode(403));
    private static Result Conflict(string title) => Result.From(Results.Problem(statusCode: 409, title: title));
    private static Result Invalid(string title) => Result.From(Results.Problem(statusCode: 400, title: title));
    private static Result ProviderFailure(string status) => Result.From(Results.Problem(statusCode: 502,
        title: status == "RepositoryAuthorization" ? "Repository access is required to read this pull request. Ask the project manager to authorize GitHub access, then retry."
            : $"GitHub read did not confirm the PR ({status}).",
        extensions: new Dictionary<string, object?> { ["code"] = status }));

    private sealed record State(Guid Actor, bool Owner, FeatureRecord Feature, ProjectRecord Project);
    private sealed record Result(TeamWorkData? Data, IResult? Error)
    {
        public static implicit operator Result(TeamWorkData data) => new(data, null);
        internal static Result From(IResult error) => new(null, error);
    }
    internal sealed record Member(Guid Id, string Name);
    internal sealed record QueueItem(Guid Id, string Name);
    internal sealed record View(long Version, Guid? Author, string? Repo, bool CanEdit, bool CanReview, TeamWorkData Work,
        TeamWorkData.CriterionStatus[] Coverage, bool ObservationCurrent, bool Ready);
    internal sealed record CriterionInput(Guid? Id, string? Text, string? Mode, string? CheckKey);
    internal sealed record CriteriaInput(long Version, CriterionInput[]? Items);
    internal sealed record PullInput(long Version, int Number);
    internal sealed record RequestInput(long Version, Guid Reviewer);
    internal sealed record VerdictInput(long Version, Guid Criterion, int CriterionRevision, string? Head, bool? Passed, string? Note);
    internal sealed record ApproveInput(long Version, string? Head);
    internal sealed record MemoryInput(long Version, string? EvidenceKey, string? Verdict, string? Note);
    internal sealed record SemanticReviewInput(long Version, Guid Receipt, int Source, string? Verdict, string? Note);
}
