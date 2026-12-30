// Spec: Documentation V2.0/04-design-si-livrare.md. Delivery projection and authorized reads of linked GitHub artifacts.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Reads delivery locally by feature ID with no dependence on a chat turn.</summary>
    private static Task<IResult> ReadWizardDelivery(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var delivery = await ReadSavedDelivery(projectId, featureId, db, runner, ct);
        return delivery is null ? Results.NotFound() : Results.Ok(delivery);
    });

    /// <summary>Uses the current delivery first, falling back only when there is no wizard record.</summary>
    private static async Task<WizardDelivery?> ReadSavedDelivery(Guid projectId, Guid featureId, DevPrismDbContext db,
        DotNetReactBootstrap runner, CancellationToken ct)
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        return row is null ? await ReadLegacyFeatureDelivery(projectId, featureId, db, runner, ct) : WizardView(row);
    }

    /// <summary>Projects the last accessible legacy receipt without treating it as a new approval.</summary>
    private static async Task<WizardDelivery?> ReadLegacyFeatureDelivery(Guid projectId, Guid featureId, DevPrismDbContext db,
        DotNetReactBootstrap runner, CancellationToken ct)
    {
        var receipt = await db.ChatPlanReceipts.AsNoTracking().Where(item => item.ProjectId == projectId && item.FeatureId == featureId)
            .OrderByDescending(item => item.CreatedAt).FirstOrDefaultAsync(ct);
        if (receipt is null) return null;
        var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId
            && item.SessionId == receipt.SessionId && item.Id == receipt.PlanVersion && item.Intent == PlanIntent, ct);
        if (turn is null) return null;
        var reply = ToTurn(turn).Reply;
        if (reply.Plan is not { } plan || FeatureTarget(reply) is not { } target) return null;
        // Resolve current project settings before showing stored repository content.
        if (!string.Equals(await Repository(projectId, db, ct), target.Repository, StringComparison.OrdinalIgnoreCase)) return null;
        var result = await runner.ReadFeatureResult(projectId, receipt.PlanVersion, target.Repository, ct);
        if (result is null) return null;
        var diff = result.Run is { Status: "Passed", Commit: { } head }
            ? await runner.ReadFeatureDiff(projectId, target.Repository, target.Commit, head, ct) : null;
        return new WizardDelivery("Legacy", target.Repository, target.Commit, result.Delivery?.BoardUrl ?? "", turn.Text,
            plan.Proposal, new(result.Run, diff, result.Review), result.Delivery, null, receipt.CreatedAt, false);
    }

    /// <summary>Reads the issue confirmed for this delivery, never an arbitrary browser-supplied URL.</summary>
    private static Task<IResult> ReadWizardIssue(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var view = await ReadSavedDelivery(projectId, featureId, db, runner, ct);
        if (view?.Publication?.IssueUrl is not { } url) return Results.NotFound();
        var managed = await CurrentManagedDelivery(projectId, view.Repository, db, ct);
        return Results.Ok(await runner.ReadDeliveredIssue(projectId, view.Repository, url, ct, managed));
    });

    /// <summary>Refreshes the confirmed PR identity without confusing current provider state with the tested commit.</summary>
    private static Task<IResult> ReadWizardPull(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var view = await ReadSavedDelivery(projectId, featureId, db, runner, ct);
        if (view?.Publication?.PullRequest is not { } pull || (view.Branch ?? view.Evidence?.Run.Branch) is not { } branch) return Results.NotFound();
        var managed = await CurrentManagedDelivery(projectId, view.Repository, db, ct);
        return Results.Ok(await runner.ReadDeliveredPull(projectId, view.Repository, branch, pull.Number, ct, verifyMain: true, managed: managed));
    });

    /// <summary>Shows repository PRs even if a local feature was deleted, and links matching deliveries without recreating them.</summary>
    private static Task<IResult> ReadOpenWizardPulls(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        var managed = ProjectEndpoints.ManagedSource(project) is null ? null : project;
        if (GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo
            || !(managed is null ? runner.IsFeatureConfigured(projectId, repo) : runner.CanRunManaged(project)))
            return Results.Ok(new DotNetReactBootstrap.OpenPulls("RepositoryNotConfigured"));
        var result = await runner.ReadOpenPulls(projectId, repo, ct, managed);
        if (result.Items is not { Length: > 0 } pulls) return Results.Ok(result);
        var urls = pulls.Select(pull => pull.Url).ToArray();
        var links = await db.Database.SqlQuery<ReviewQueueLink>($"""
            SELECT "FeatureId" AS "FeatureId", "Publication" -> 'Result' -> 'PullRequest' ->> 'Url' AS "Url"
            FROM feature_delivery_plans
            WHERE "ProjectId" = {projectId} AND "FeatureId" IS NOT NULL
                AND ("Publication" -> 'Result' -> 'PullRequest' ->> 'Url') = ANY({urls})
            """).ToArrayAsync(ct);
        var unique = links.GroupBy(link => link.Url).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().FeatureId);
        return Results.Ok(result with { Items = pulls.Select(pull => unique.TryGetValue(pull.Url, out var feature)
            ? pull with { FeatureId = feature } : pull).ToArray() });
    });

    private static async Task<ProjectRecord?> CurrentManagedDelivery(Guid projectId, string repo, DevPrismDbContext db, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectId, ct);
        return project is not null && ProjectEndpoints.ManagedSource(project)?.Repository == repo ? project : null;
    }

    private static async Task<ProjectRecord?> ReadManagedDeliveryProject(Guid projectId, WizardSnapshot target, DevPrismDbContext db, CancellationToken ct)
    {
        if (target.ManagedWorkspace is not Guid expected) return null;
        var project = await CurrentManagedDelivery(projectId, target.Repo, db, ct);
        return project is not null && ProjectEndpoints.ManagedSource(project)?.Workspace == expected ? project : null;
    }

    private sealed record ReviewQueueLink(Guid FeatureId, string Url);

    /// <summary>Verifies a confirmed issue against the current configured board, without moving or adding the card.</summary>
    private static Task<IResult> ReadWizardBoard(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, GitHubAuthorization github, ILoggerFactory logs, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            if (tracker is null || !TryWizardBoard(tracker, out var target)) return Conflict("Select a GitHub board for this project.");
            var view = await ReadSavedDelivery(projectId, featureId, db, runner, ct);
            var linked = await db.FeatureBoardLinks.AsNoTracking().Where(row => row.ProjectId == projectId && row.FeatureId == featureId
                && row.SelectionId == tracker.Id).Select(row => row.ItemId).Take(2).ToArrayAsync(ct);
            if (linked.Length > 1) return Conflict("This feature has multiple linked cards on the active board. View their statuses in Kanban.");
            var issue = string.Equals(target.Url, view?.Board, StringComparison.OrdinalIgnoreCase) ? view?.Publication?.IssueUrl : null;
            if (issue is null && linked.Length == 0) return Results.NotFound();
            var read = await GitHubProjectsEndpoints.ObserveSelection(projectId, tracker.Id, github, db, logs, ct);
            if (read.Error is { } error) return error;
            if (tracker != await ProjectTrackerEndpoints.LoadActive(projectId, db, ct)) return Conflict("The active board changed during the read.");
            var observed = clock.GetUtcNow();
            if (read.Observation?.Board is not { } board)
                return Results.Ok(new WizardBoardObservation(read.Observation?.Status ?? "Unavailable", target.Url, observed));
            var card = board.Items.FirstOrDefault(item => !item.DetailsUnavailable && (linked.Length == 1
                ? item.Id == linked[0] : string.Equals(item.Url, issue, StringComparison.OrdinalIgnoreCase)));
            var status = card is not null ? "ReadSucceeded"
                : board.Truncated || board.Items.Any(item => item.DetailsUnavailable) ? "NotConfirmed" : "NotOnBoard";
            return Results.Ok(new WizardBoardObservation(status, target.Url, observed, card?.Status));
        });
}
