// Spec: 09_CHAT_AND_ACTIONS and 12_SECURITY_AND_OPERATIONS. Run and publish a reviewed work item.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Uses the server-observed base for new plans and the saved selection for legacy approvals.</summary>
    private static RepoCodeSelection? FeatureTarget(Reply reply) =>
        reply is { Plan: { RunProfile: null } plan, SourceRequest: { GitHub: true, RepoCode: { } selected } }
            ? plan.FeatureBase ?? selected : null;

    /// <summary>Shows a persisted result only within the approved session and project.</summary>
    private static Task<IResult> FeatureDeliveryStatus(Guid projectId, Guid sessionId, Guid version, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!await db.ChatPlanReceipts.AsNoTracking().AnyAsync(row => row.ProjectId == projectId && row.SessionId == sessionId
            && row.PlanVersion == version, ct)) return Results.NotFound();
        var row = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(turn => turn.ProjectId == projectId
            && turn.SessionId == sessionId && turn.Id == version && turn.Intent == PlanIntent, ct);
        if (row is null || FeatureTarget(ToTurn(row).Reply) is not { } repo) return Results.NotFound();
        return await runner.ReadFeatureResult(projectId, version, repo.Repository, ct) is { } result ? Results.Ok(result) : Results.NotFound();
    });

    /// <summary>Runs the saved DishRating approval against the pinned source and reviewed tracker.</summary>
    private static Task<IResult> RunFeatureDelivery(Guid projectId, Guid sessionId, Guid version, FeatureDeliveryInput input,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap runner, RatingCodingPilot pilot,
        IbmProfiles profiles, OpenCodeModelProbe model, GitHubAuthorization github, ILoggerFactory logs, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || input.ExpectedModel is not { Length: > 0 and <= 160 } || input.TrackerVersion == Guid.Empty)
                return Invalid("approved", "Approve the displayed repository, branch, and board before running.");
            if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is already running.");
            try
            {
                if (await CurrentSpecs(db, projectId, ct) is not null)
                    return Conflict("This project has Project Specs. Use Features → Delivery to review and verify new implementation.");
                var receipt = await db.ChatPlanReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                    && row.SessionId == sessionId && row.PlanVersion == version, ct);
                if (receipt is null) return Conflict("Approve the work item before starting delivery.");
                var row = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(turn => turn.ProjectId == projectId
                    && turn.SessionId == sessionId && turn.Id == version && turn.Intent == PlanIntent, ct);
                if (row is null) return Results.NotFound();
                var reply = ToTurn(row).Reply;
                if (reply.Plan is not { PlaybookVersion: PlaybookVersion, RunProfile: null } plan
                    || FeatureTarget(reply) is not { } repo)
                    return Conflict("This runner needs a feature plan drafted with GitHub Projects and Repo code selected.");

                var project = await db.Projects.AsNoTracking().Where(item => item.Id == projectId)
                    .Select(item => new { item.Version, item.GitHubRepository, item.BackendStack, item.FrontendStack }).SingleAsync(ct);
                if (project.Version != plan.ProjectVersion || project is not { BackendStack: ".NET", FrontendStack: "React" }
                    || !string.Equals(GitHubRepoRef.Parse(project.GitHubRepository), repo.Repository, StringComparison.OrdinalIgnoreCase)
                    || !await PlanningSourcesCurrent(projectId, plan.Sources, db, ct))
                    return Conflict("The approved plan is out of date. Draft it again using the current settings.");
                var active = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
                if (active is null || active.Version != input.TrackerVersion || active.Provider != SourceSelection.GitHub
                    || !SourceSelection.TryRead(active.Provider, active.ScopeKey, out var source)
                    || !GitHubProjectRef.TryParse(new Uri(source.SourceUrl), out var board))
                    return Conflict("The active GitHub board changed. Review the current board before executing.");
                var previous = await runner.ReadFeatureResult(projectId, version, repo.Repository, ct);
                if (previous is { Delivery: { Status: "Delivered", PullRequest: not null } }
                    && string.Equals(previous.Delivery.BoardUrl, board.Url, StringComparison.OrdinalIgnoreCase)) return Results.Ok(previous);
                if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return Conflict("Configure the IBM OpenCode profile first.");

                var run = await runner.ImplementFeature(projectId, version, repo, plan.Proposal, profile, input.ExpectedModel, model, ct, usageFeatureId: receipt.FeatureId);
                if (run.Result is not { Status: "Passed", Branch: { } branch, Commit: { } commit })
                {
                    // Keep any prior publication links if a partial delivery now needs a fresh base.
                    var stopped = run.Result.Status == "MainMoved" && previous is not null
                        ? previous with { Run = run.Result } : new FeatureExecution(run.Result);
                    if (run.Result.Status == "MainMoved") await runner.SaveFeatureResult(projectId, version, repo.Repository, stopped, ct);
                    return Results.Ok(stopped);
                }
                if (await ProjectTrackerEndpoints.LoadActive(projectId, db, ct) != active
                    || !await db.Projects.AnyAsync(item => item.Id == projectId && item.Version == plan.ProjectVersion, ct))
                    return Results.Ok(new FeatureExecution(run.Result, run.Diff, new("SettingsChanged", "The code passed checks, but settings changed before publication.")));

                var delivery = await runner.Deliver(projectId, version, repo, branch, commit, board, github.Token, ct, plan.Proposal, receipt.FeatureId);
                if (delivery is { IssueUrl: { } issue })
                {
                    var observed = await GitHubProjectsEndpoints.ObserveSelection(projectId, active.Id, github, db, logs, ct);
                    var card = observed.Observation?.Board?.Items.FirstOrDefault(item => string.Equals(item.Url, issue, StringComparison.OrdinalIgnoreCase));
                    if (card is not null && string.Equals(card.Status, "Todo", StringComparison.OrdinalIgnoreCase))
                        delivery = delivery with { Status = "Delivered", Message = "Feature implemented, tested and published. The issue is in Todo.", BoardUrl = board.Url };
                    else if (card is not null)
                        delivery = delivery with { Status = "Delivered", Message = $"Feature implemented, tested and published. The issue is on the board: {card.Status ?? "no status"}.", BoardUrl = board.Url };
                }
                if (delivery.PullRequest is null && delivery is { BranchUrl: not null, IssueUrl: not null })
                    delivery = delivery with { Message = delivery.Message + " GitHub did not confirm a pull request; retry to resume without creating another issue." };
                var result = new FeatureExecution(run.Result, run.Diff, delivery, previous?.Review?.Head == commit ? previous.Review : null);
                await runner.SaveFeatureResult(projectId, version, repo.Repository, result, ct);
                return Results.Ok(result);
            }
            finally { pilot.Slot.Release(); }
        });

    private static Task<IResult> ReviewFeatureDelivery(Guid projectId, Guid sessionId, Guid version, FeatureReviewInput input,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap runner, RatingCodingPilot pilot,
        IbmProfiles profiles, OpenCodeModelProbe model, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (input.ExpectedModel is not { Length: > 0 and <= 160 }) return Invalid("expectedModel", "Enable IBM AI before requesting a review.");
        if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is already running.");
        try
        {
            var approval = await LoadFeaturePull(projectId, sessionId, version, db, runner, ct);
            if (approval is not { } current) return Results.NotFound();
            var diff = await runner.ReviewDiff(projectId, current.Repository, current.Pull, ct);
            if (diff is null || profiles.Find(IbmProfiles.CodingAgents) is not { } profile)
                return Conflict("The tested diff or model profile is unavailable.");
            var evidence = current.Result.Run.Message + "\n" + string.Join('\n', (current.Result.Run.Output ?? "").Split('\n')
                .Where(line => line.StartsWith("Prism: ", StringComparison.Ordinal)));
            var feature = await db.ChatPlanReceipts.Where(row => row.ProjectId == projectId && row.SessionId == sessionId && row.PlanVersion == version)
                .Select(row => (Guid?)row.FeatureId).SingleOrDefaultAsync(ct);
            var review = await model.ReviewFeature(profile, input.ExpectedModel, diff, string.Join('\n', current.Plan.Proposal.AcceptanceCriteria), evidence, ct,
                new(projectId, "Code review", feature));
            if (review is null) return Conflict("IBM did not return a usable review.");
            var result = current.Result with { Review = new(current.Pull.Head, review) };
            await runner.SaveFeatureResult(projectId, version, current.Repository, result, ct);
            return Results.Ok(result);
        }
        finally { pilot.Slot.Release(); }
    });

    private static Task<IResult> MergeFeatureDelivery(Guid projectId, Guid sessionId, Guid version, FeatureMergeInput input,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap runner, RatingCodingPilot pilot, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || !GitHubRepoReader.ValidCommit(input.Head) || !GitHubRepoReader.ValidCommit(input.Base))
                return Invalid("approved", "Confirm the reviewed PR and both commit IDs before merging.");
            if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is already running.");
            try
            {
                if (await CurrentSpecs(db, projectId, ct) is not null)
                    return Conflict("The legacy chat runner cannot verify Project Specs for merge. Review this PR with the project's required checks in GitHub.");
                var approval = await LoadFeaturePull(projectId, sessionId, version, db, runner, ct);
                if (approval is not { } current) return Results.NotFound();
                if (current.Pull.Number != input.Number || current.Pull.Head != input.Head || current.Pull.Base != input.Base
                    || current.Result.Review?.Head != input.Head) return Conflict("Review the exact tested commit before merging.");
                if (current.Result.Delivery?.Status != "Delivered") return Conflict("Confirm the GitHub issue on the board before merging.");
                var branch = DotNetReactBootstrap.FeatureBranch(version, current.Plan.Proposal.Title);
                DotNetReactBootstrap.PullRequest? merged;
                try { merged = await runner.MergeFeature(projectId, current.Repository, branch, current.Pull, ct); }
                catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException))
                { return Conflict("GitHub did not confirm the merge. Check the PR before retrying."); }
                if (merged is not { Merged: true }) return Conflict("Merge was not confirmed. Check the PR's current commits, required reviews and status checks on GitHub.");
                var result = current.Result with { Delivery = current.Result.Delivery! with { PullRequest = merged } };
                await runner.SaveFeatureResult(projectId, version, current.Repository, result, ct);
                return Results.Ok(result);
            }
            finally { pilot.Slot.Release(); }
        });

    private static async Task<FeaturePull?> LoadFeaturePull(Guid projectId, Guid sessionId, Guid version, DevPrismDbContext db,
        DotNetReactBootstrap runner, CancellationToken ct)
    {
        if (!await db.ChatPlanReceipts.AnyAsync(row => row.ProjectId == projectId && row.SessionId == sessionId && row.PlanVersion == version, ct)) return null;
        var row = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(turn => turn.ProjectId == projectId
            && turn.SessionId == sessionId && turn.Id == version && turn.Intent == PlanIntent, ct);
        if (row is null) return null;
        var reply = ToTurn(row).Reply;
        if (reply.Plan is not { } plan || FeatureTarget(reply) is not { } repo) return null;
        var project = await db.Projects.AsNoTracking().Where(item => item.Id == projectId)
            .Select(item => new { item.GitHubRepository, item.Version }).SingleAsync(ct);
        if (project.Version != plan.ProjectVersion || !string.Equals(GitHubRepoRef.Parse(project.GitHubRepository), repo.Repository, StringComparison.OrdinalIgnoreCase)) return null;
        var result = await runner.ReadFeatureResult(projectId, version, repo.Repository, ct);
        return result is { Run.Status: "Passed", Delivery.PullRequest: { } pull } && result.Run.Commit == pull.Head && repo.Commit == pull.Base
            ? new(repo.Repository, plan, result, pull) : null;
    }

    private sealed record FeaturePull(string Repository, PlanRevision Plan, FeatureExecution Result, DotNetReactBootstrap.PullRequest Pull);
    internal sealed record FeatureDeliveryInput(bool Approved, string? ExpectedModel, Guid TrackerVersion);
    internal sealed record FeatureReviewInput(string? ExpectedModel);
    internal sealed record FeatureMergeInput(bool Approved, int Number, string? Head, string? Base);
    internal sealed record FeatureReview(string Head, string Notes);
    internal sealed record FeatureExecution(DotNetReactBootstrap.Result Run, string? Diff = null, DotNetReactBootstrap.DeliveryResult? Delivery = null, FeatureReview? Review = null);
}
