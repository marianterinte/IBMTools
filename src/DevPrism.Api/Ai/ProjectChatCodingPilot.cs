// Spec: 09_CHAT_AND_ACTIONS and 10_AGENT_ORCHESTRATION. Exact-plan approval for the local coding pilot.
namespace DevPrism.Api.Ai;

using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class ProjectChatEndpoints
{
    private static bool CodingPilotEnabled(Guid projectId, IConfiguration config, RatingCodingPilot pilot) =>
        pilot.Commit is not null && Guid.TryParse(config["CodingPilot:ProjectId"], out var fixture) && fixture == projectId;

    private static Task<IResult> CodingPilotStatus(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        RatingCodingPilot pilot, CancellationToken ct) => InProject(projectId, db, configuration, ct,
            () => Task.FromResult(Results.Ok(new CodingPilotAvailability(CodingPilotEnabled(projectId, configuration, pilot), pilot.Commit))));

    /// <summary>Runs only for the configured synthetic project and an already-approved, current plan.</summary>
    private static Task<IResult> RunCodingPilot(Guid projectId, Guid sessionId, Guid version, CodingPilotInput input,
        DevPrismDbContext db, IConfiguration configuration, RatingCodingPilot pilot, IbmProfiles profiles, OpenCodeModelProbe model,
        CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved || input.ExpectedModel is not { Length: > 0 and <= 160 })
            return Invalid("approved", "Approve this coding pilot and its model before running it.");
        if (!CodingPilotEnabled(projectId, configuration, pilot))
            return Conflict("Coding pilot is enabled only for the configured local demo project.");
        if (!pilot.Slot.Wait(0)) return Conflict("A coding pilot run is already in progress.");
        try
        {
            var approval = await db.ChatPlanReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                && row.SessionId == sessionId && row.PlanVersion == version, ct);
            if (approval is null) return Conflict("Approve this work item before running the coding pilot.");
            var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                && row.SessionId == sessionId && row.Id == version && row.Intent == PlanIntent, ct);
            if (turn is null || ToTurn(turn).Reply.Plan is not { } plan || plan.PlaybookVersion != PlaybookVersion)
                return Conflict("The approved plan is not available for this pilot.");
            var currentVersion = await db.Projects.AsNoTracking().Where(row => row.Id == projectId).Select(row => row.Version).SingleAsync(ct);
            if (currentVersion != plan.ProjectVersion || !await PlanningSourcesCurrent(projectId, plan.Sources, db, ct))
                return Conflict("The approved plan has stale settings or evidence. Review a fresh proposal.");
            if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return Conflict("Set up the IBM OpenCode model in AI settings.");
            if (!await pilot.BaselineMatches(ct)) return Conflict("The local rating fixture did not match the configured base commit.");
            var payload = System.Text.Json.JsonSerializer.Serialize(plan.Proposal);
            var edit = await model.EditPilot(profile, input.ExpectedModel, RatingCodingPilot.Baseline, payload, ct, new(projectId, "Coding pilot", approval.FeatureId));
            if (edit?.Source is not { } source) return Conflict("The model did not provide a supported rating module. Check the profile and the approved task.");
            var result = await pilot.Verify(source, ct);
            if (result.Status == "Passed")
            {
                var id = Guid.NewGuid();
                pilot.Latest = new(id, projectId, sessionId, version, source);
                result = result with { RunId = id };
            }
            return Results.Ok(result);
        }
        finally { pilot.Slot.Release(); }
    });

    /// <summary>Creates a local branch only for the exact successfully tested artifact shown in chat.</summary>
    private static Task<IResult> CreatePilotBranch(Guid projectId, Guid sessionId, Guid version, PilotBranchInput input,
        DevPrismDbContext db, IConfiguration configuration, RatingCodingPilot pilot, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || input.RunId == Guid.Empty) return Invalid("approved", "Confirm creation of a local branch for the tested diff.");
            if (!CodingPilotEnabled(projectId, configuration, pilot)) return Results.NotFound();
            if (!pilot.Slot.Wait(0)) return Conflict("A coding pilot operation is already running.");
            try
            {
                if (pilot.Latest is not { } run || run.Id != input.RunId || run.ProjectId != projectId
                    || run.SessionId != sessionId || run.Version != version || !await db.ChatPlanReceipts.AsNoTracking()
                        .AnyAsync(row => row.ProjectId == projectId && row.SessionId == sessionId && row.PlanVersion == version, ct))
                    return Conflict("The tested diff is no longer available. Rerun and review the pilot.");
                var branch = await pilot.CreateBranch(version, run.Source, ct);
                return branch is null ? Conflict("Could not create the local branch. Check the fixture or existing branch.") : Results.Ok(branch);
            }
            finally { pilot.Slot.Release(); }
        });

    internal sealed record CodingPilotInput(bool Approved, string? ExpectedModel);
    internal sealed record CodingPilotAvailability(bool Enabled, string? BaseCommit);
    internal sealed record PilotBranchInput(bool Approved, Guid RunId);

    /// <summary>Runs the exact approved repository plan against a matching configured snapshot.</summary>
    private static Task<IResult> RunRepositoryPlan(Guid projectId, Guid sessionId, Guid version, CodingPilotInput input,
        DevPrismDbContext db, IConfiguration configuration, LocalRepoCoding localRepo, GitHubRepositoryRun githubRun, RatingCodingPilot pilot,
        IbmProfiles profiles, OpenCodeModelProbe model, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved || input.ExpectedModel is not { Length: > 0 and <= 160 })
            return Invalid("approved", "Approve the repository run and its model before continuing.");
        if (!pilot.Slot.Wait(0)) return Conflict("A coding operation is already in progress.");
        try
        {
            var approved = await db.ChatPlanReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                && row.SessionId == sessionId && row.PlanVersion == version, ct);
            if (approved is null) return Conflict("Approve this work item before running it on the repository.");
            var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                && row.SessionId == sessionId && row.Id == version && row.Intent == PlanIntent, ct);
            if (turn is null || ToTurn(turn).Reply.Plan is not { CodingTarget: { } target } plan || plan.PlaybookVersion != PlaybookVersion)
                return Conflict("Draft a new plan with the checked, runnable Repo code source selected.");
            if (plan.RunProfile == DotNetReactBootstrap.Profile) return Conflict("Use Run approved starter for this plan.");
            var settings = await db.Projects.AsNoTracking().Where(row => row.Id == projectId)
                .Select(row => new { row.Version, row.GitHubRepository }).SingleAsync(ct);
            if (settings.Version != plan.ProjectVersion || settings.GitHubRepository != target.Repository
                || !await PlanningSourcesCurrent(projectId, plan.Sources, db, ct))
                return Conflict("The approved plan has stale settings or evidence. Review a fresh proposal.");
            if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return Conflict("Set up the IBM OpenCode model in AI settings.");
            if (!target.Repository.StartsWith("local:", StringComparison.Ordinal))
            {
                var remote = await githubRun.Load(projectId, target.Repository, target.Commit, ct);
                if (remote is null) return Conflict("The approved GitHub snapshot or offline test profile is unavailable. Check the repository and draft a fresh plan.");
                var edit = await model.EditGitHubModule(profile, input.ExpectedModel, remote, plan.Proposal, ct, new(projectId, "Repository edit", approved.FeatureId));
                if (edit?.Source is not { } source) return Conflict("The model did not return a supported replacement for the approved file.");
                return Results.Ok(await githubRun.Verify(target.Commit, remote, source, ct));
            }
            var snapshot = await localRepo.Load(projectId, target.Repository, ct);
            if (snapshot is null || snapshot.Commit != target.Commit)
                return Conflict("The repository no longer matches the plan's verified commit. Check repository and draft a new plan.");
            var answer = await model.EditRepository(profile, input.ExpectedModel, snapshot, plan.Proposal, ct, new(projectId, "Repository edit", approved.FeatureId));
            if (answer?.Edits is not { Length: > 0 } edits)
                return Conflict("The model did not return supported module edits. Check the model or narrow the approved task.");
            return Results.Ok(await localRepo.Verify(snapshot, edits, ct));
        }
        finally { pilot.Slot.Release(); }
    });
}
