// Spec: 09_CHAT_AND_ACTIONS. Approve a feature brief without starting code delivery.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class ProjectChatEndpoints
{
    internal sealed record DesignTarget(string Provider, Guid? TrackerVersion = null, string? Repository = null, string? Board = null);

    /// <summary>Freezes the destination before the user approves the brief.</summary>
    private static async Task<DesignTarget> ResolveDesignTarget(Guid projectId, DevPrismDbContext db, CancellationToken ct)
    {
        var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
        if (tracker is null) return new("Prism");
        if (TryWizardBoard(tracker, out var board)) return new(SourceSelection.GitHub, tracker.Version,
            GitHubRepoRef.Parse(await Repository(projectId, db, ct)), board.Url);
        return new(tracker.Provider, tracker.Version);
    }

    /// <summary>Restores accepted briefs in the original conversation without making a provider call.</summary>
    private static Task<IResult> ReadFeatureDesign(Guid projectId, Guid sessionId, Guid version, DevPrismDbContext db,
        IConfiguration configuration, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.SessionId == sessionId
            && row.Id == version && row.Intent == PlanIntent, ct);
        if (turn is null || ToTurn(turn).Reply.Plan?.Design is null) return Results.NotFound();
        var brief = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
            && row.Id == version && row.FeatureId != null, ct);
        return brief is null ? Results.NotFound() : Results.Ok(WizardView(brief));
    });

    /// <summary>Prepares the approved brief for explicit implementation review without copying its feature or issue.</summary>
    private static Task<IResult> DraftFromBrief(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        GitHubRepoReader reader, DotNetReactBootstrap runner, IbmProfiles profiles, GitHubAuthorization github, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            if (row is null) return Results.NotFound();
            var view = WizardView(row);
            if (row.State != "BriefPublished" || view.Publication?.IssueUrl is null) return Conflict("Publish the brief before preparing implementation.");
            var target = ReadWizardSnapshot(row);
            if (!runner.IsFeatureConfigured(projectId, target.Repo) || !await WizardTargetCurrent(projectId, target, db, ct))
                return Conflict("The brief's repository, tracker or source context changed.");
            if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile || profile.PrepareTest(out var credential) != OpenCodeModelProbe.TestState.Ready
                || credential is null) return Conflict("Configure the IBM OpenCode model before preparing implementation.");
            var main = await reader.CheckMain(target.Repo, ct);
            if (main is not { Status: "Ready", Commit: { } basis }) return Conflict($"GitHub main could not be verified ({main.Status}). Try again.");
            var id = Guid.NewGuid();
            var branch = DotNetReactBootstrap.WizardFeatureBranch(row.Id, view.Proposal.Title);
            var next = target with { Base = basis, Model = credential.ModelId, Proposal = view.Proposal,
                CanWriteBoard = github.Token?.CanWriteProjects == true, TrackDuringExecution = true, BriefFeatureId = featureId, Branch = branch };
            db.FeatureDeliveryPlans.Add(new() { ProjectId = projectId, Id = id, Snapshot = JsonSerializer.Serialize(next), State = "Draft", UpdatedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new WizardDraft("proposal", "Implement this brief on the existing feature and issue.", id, target.Repo, basis,
                target.Board, branch, next.CanWriteBoard, view.Proposal));
        });

    /// <summary>Persists a reviewed brief and reconciles one issue; it cannot queue a coding job.</summary>
    private static Task<IResult> PublishFeatureDesign(Guid projectId, Guid sessionId, Guid version, ExecutePlanInput input,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap runner, GitHubAuthorization github,
        RatingCodingPilot pilot, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved) return Invalid("approved", "Review the feature brief before accepting it.");
        if (!pilot.Slot.Wait(0)) return Conflict("Another delivery is running. Wait for it to finish, then retry.");
        try
        {
            var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                && row.SessionId == sessionId && row.Id == version && row.Intent == PlanIntent, ct);
            if (turn is null || ToTurn(turn).Reply.Plan is not { Design: { } design, PlaybookVersion: PlaybookVersion } plan)
                return Results.NotFound();
            var existing = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == version, ct);
            if (existing?.State is "BriefSaved" or "BriefPublished" || existing is not null && ReadWizardSnapshot(existing).BriefFeatureId == existing.FeatureId)
                return Results.Ok(WizardView(existing!));
            if (existing is not null && existing.State != "BriefPending") return Conflict("This proposal already belongs to another delivery.");
            if (design != await ResolveDesignTarget(projectId, db, ct) || !await db.Projects.AnyAsync(row => row.Id == projectId && row.Version == plan.ProjectVersion, ct)
                || !await PlanningSourcesCurrent(projectId, plan.Sources, db, ct)) return Conflict("The destination or project context changed. Draft the brief again.");
            if (design.Provider != "Prism" && (design.Provider != SourceSelection.GitHub || design.Repository is not { } repo
                || !runner.IsFeatureConfigured(projectId, repo))) return Conflict("Issue publication is available only for the configured GitHub demo repository.");

            if (existing is null)
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var sessions = await db.ChatSessions.FromSql($"SELECT * FROM project_chat_sessions WHERE project_id = {projectId} AND id = {sessionId} FOR UPDATE").ToArrayAsync(ct);
                if (sessions is not [var session] || session.TurnCount != turn.Position)
                    return Conflict("Review the latest feature brief before accepting it.");
                var proposal = plan.Proposal;
                var titleKey = FeatureKey(proposal.Title);
                var key = (titleKey.Length == 0 ? "brief" : titleKey[..Math.Min(titleKey.Length, 60)].TrimEnd('-')) + "-" + version.ToString("N")[..12];
                if (FeatureEndpoints.Validate(projectId, new(key, proposal.Title, proposal.Description, proposal.Kind), clock, out var feature) is { } invalid)
                    return invalid;
                db.Features.Add(feature!);
                var snapshot = new WizardSnapshot(turn.Text, design.Repository ?? "", "", design.TrackerVersion ?? Guid.Empty, design.Board ?? "",
                    plan.ProjectVersion!.Value, "", plan.Sources, false, proposal);
                existing = new() { ProjectId = projectId, Id = version, FeatureId = feature!.Id, Snapshot = JsonSerializer.Serialize(snapshot),
                    ApprovedPlan = JsonSerializer.Serialize(proposal), State = design.Provider == "Prism" ? "BriefSaved" : "BriefPending", UpdatedAt = clock.GetUtcNow() };
                db.FeatureDeliveryPlans.Add(existing);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            if (existing.State == "BriefSaved") return Results.Ok(WizardView(existing));
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            if (tracker is null || tracker.Version != design.TrackerVersion || !TryWizardBoard(tracker, out var board))
                return Conflict("The approved GitHub board is no longer active.");
            var previous = WizardView(existing).Publication;
            var result = await runner.PrepareFeatureTask(projectId, design.Repository!, existing.FeatureId!.Value, plan.Proposal, board,
                github.Token, "Todo", ct, expectedIssue: previous?.IssueUrl, includeAssumptions: true);
            existing.Publication = JsonSerializer.Serialize(new WizardPublication(result with { IssueUrl = result.IssueUrl ?? previous?.IssueUrl }, result.BoardColumn));
            await SaveWizardStage(db, existing, result is { IssueUrl: not null, BoardUrl: not null } ? "BriefPublished" : "BriefPending", clock, ct);
            return Results.Ok(WizardView(existing));
        }
        finally { pilot.Slot.Release(); }
    });
}
