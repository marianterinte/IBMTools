// Spec: 09_CHAT_AND_ACTIONS. Approve a feature brief without starting code delivery.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;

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
    private static Task<IResult> ReadFeatureDesign(Guid projectId, Guid sessionId, Guid version, HttpContext context, DevPrismDbContext db,
        IConfiguration configuration, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!await VisibleSessions(db, projectId, context.CanManageProject()).AnyAsync(row => row.Id == sessionId, ct)) return Results.NotFound();
        var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.SessionId == sessionId
            && row.Id == version && row.Intent == PlanIntent, ct);
        if (turn is null || ToTurn(turn).Reply.Plan?.Design is null) return Results.NotFound();
        var brief = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
            && row.Id == version && row.FeatureId != null, ct);
        return brief is null ? Results.NotFound() : Results.Ok(WizardView(brief));
    });

    /// <summary>Allows replanning only when no published or unconfirmed branch would be superseded.</summary>
    private static bool CanRefreshExistingPlan(FeatureDeliveryPlanRecord row)
    {
        if (row.State is "BriefSaved" or "BriefPublished") return true;
        if (row.State == "BriefPending") return !ReadWizardSnapshot(row).ManualBrief
            || WizardView(row).Publication?.Status is not ("BriefWriteStarted" or "IssueUnconfirmed");
        if (row.State is not ("NeedsNewPlan" or "Blocked" or "Interrupted")) return false;
        var publication = WizardView(row).Publication;
        return publication?.PullRequest is null && publication?.BranchUrl is null
            && publication?.Status is not ("PushUnconfirmed" or "DeliveryUnconfirmed" or "PullUnconfirmed" or "IssueUnconfirmed");
    }

    /// <summary>Refreshes the base of an existing brief or interrupted feature without copying its issue.</summary>
    private static Task<IResult> DraftFromBrief(Guid projectId, Guid featureId, HttpContext context,
        DevPrismDbContext db, IConfiguration configuration,
        GitHubRepoReader reader, IbmProfiles profiles, GitHubAuthorization github, DotNetReactBootstrap runner, PenpotLocalSession penpot,
        TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            BriefImplementationInput? input = null;
            // The original endpoint accepts a bodyless POST. Minimal API content-type routing would hide it if a JSON body were inferred.
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
            {
                if (!context.Request.HasJsonContentType()) return Invalid("design", "Send the implementation options as JSON.");
                try { input = await context.Request.ReadFromJsonAsync<BriefImplementationInput>(ct); }
                catch (JsonException) { return Invalid("design", "The implementation options are invalid."); }
            }
            if (input?.UsePenpot == true && !context.User.IsInRole(WorkspaceAccess.Manager)) return Results.StatusCode(403);
            var feature = await db.Features.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Id == featureId, ct);
            if (feature is null) return Results.NotFound();
            if (feature.DoneAt is not null || feature.ArchivedAt is not null) return ClosedFeature();
            var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            if ((row is not null && !CanRefreshExistingPlan(row)) || (row is null && await db.ChatPlanReceipts.AnyAsync(item =>
                    item.ProjectId == projectId && item.FeatureId == featureId, ct)))
                return Conflict("This feature already has a delivery or earlier approval. Review existing work before preparing implementation.");
            var project = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct);
            var proposal = row is null ? new OpenCodeModelProbe.PlanningProposal(feature.Kind, feature.Name,
                string.IsNullOrWhiteSpace(feature.Description) ? feature.Name : feature.Description, [], [], []) : WizardView(row).Proposal;
            var target = row is null ? new WizardSnapshot(proposal.Description, "", "", Guid.Empty, "", project.Version, "", [], false, proposal,
                ManualBrief: true, ExistingRecordVersion: feature.Version) : ReadWizardSnapshot(row);
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            if (project is not { BackendStack: ".NET", FrontendStack: "React" } || GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo)
                return Conflict("Configure the .NET and React delivery repository.");
            var managed = ProjectEndpoints.ManagedSource(project);
            if (!(managed is null ? runner.IsFeatureConfigured(projectId, repo) : runner.CanRunManaged(project))) return RunnerProfileRequired();
            var boardUrl = tracker is not null && TryWizardBoard(tracker, out var board) ? board.Url : "";
            if ((target.Repo.Length > 0 && !string.Equals(target.Repo, repo, StringComparison.OrdinalIgnoreCase))
                || (target.Board.Length > 0 && !string.Equals(target.Board, boardUrl, StringComparison.OrdinalIgnoreCase)))
                return Conflict("The saved feature points to a different repository or board.");
            var currentSources = target.Sources;
            if (currentSources.Length == 0 || !await PlanningSourcesCurrent(projectId, currentSources, db, ct))
            {
                var refreshed = await ReadPlanningContext(projectId, db, proposal.Title, proposal.Description, ct);
                if (refreshed.Limited) return Conflict("Too many local decisions match this feature. Review its scope before preparing implementation.");
                currentSources = refreshed.Sources;
            }
            var checkProfile = input?.CheckProfile ?? DotNetReactBootstrap.StandardChecks;
            if (checkProfile != DotNetReactBootstrap.StandardChecks) return Invalid("checkProfile", "New plans use standard runner checks. Map feature-specific checks in Team review.");
            if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile || profile.PrepareTest(out var credential) != OpenCodeModelProbe.TestState.Ready
                || credential is null) return Conflict("Configure the IBM OpenCode model before preparing implementation.");
            var main = managed is null ? await reader.CheckMain(repo, ct) : await runner.ReadManagedMain(project, null, ct);
            if (main is not { Status: "Ready", Commit: { } basis }) return MainReadProblem(main.Status);
            ReviewedPenpotContext? designContext = null;
            if (input?.UsePenpot == true)
            {
                var visual = await ReadVisualSnapshot(feature, db, ct);
                if (ImplementationPenpotFrame(visual, target, feature.DesignOperationId) is not { } selected
                    || !SourceSelection.TryPenpotLink(selected.Url, out var file, out var page, out var team) || page is null)
                    return Conflict("Attach a link to an exact Penpot board before preparing the design-based plan.");
                if (input.PenpotUrl is not null && selected.Url != input.PenpotUrl)
                    return Conflict("The attached Penpot frame changed. Reload the feature and review the current design.");
                var active = await DiscoverProjectPenpot(projectId, db, penpot, ct);
                if (active.Status != "Ready") return PenpotDesignProblem(active.Status);
                if (!PenpotCanvas.TryTarget(active.Url, out var destination) || destination is null || destination.File != file
                    || destination.Page != page || team is not null && team != destination.Team) return PenpotDesignProblem("DifferentTarget");
                var observation = await PenpotCanvas.ReadDesign(destination, selected.Frame, selected.Marker, credential.ApiKey, ct);
                if (observation is not { Status: "Confirmed", Design: { } design }) return PenpotDesignProblem(observation.Status);
                if (!await db.Features.AnyAsync(item => item.ProjectId == projectId && item.Id == featureId && item.Version == feature.Version
                    && item.DesignOperationId == feature.DesignOperationId && item.DoneAt == null && item.ArchivedAt == null, ct)) return VisualChanged();
                designContext = new(destination.FrameUrl(selected.Frame), null, clock.GetUtcNow(), observation.Revision, design, feature.DesignOperationId);
            }
            var id = Guid.NewGuid();
            var next = target with { Repo = repo, Board = boardUrl, TrackerVersion = boardUrl.Length > 0 ? tracker!.Version : Guid.Empty, ProjectVersion = project.Version,
                Base = basis, Model = credential.ModelId, Proposal = proposal, CanWriteBoard = github.Token?.CanWriteProjects == true,
                TrackDuringExecution = false, BriefFeatureId = featureId, Branch = DotNetReactBootstrap.WizardFeatureBranch(id, proposal.Title),
                PreviousRevision = row?.UpdatedAt, Files = managed is null ? null : main.Excerpts?.Where(file => DotNetReactBootstrap.IsManagedFeaturePath(file.Path))
                    .Select(file => file.Path).ToArray(), PenpotContext = designContext, CheckProfile = checkProfile, Sources = currentSources,
                CodeRulesRevision = project.CodeRulesRevision, CodeRules = ProjectCode.Guidance(project), ManagedWorkspace = managed?.Workspace,
                 Revision = null, ReactModules = managed is not null, ManagedCodeStandard = managed is not null,
                 SpecsRevision = (await CurrentSpecs(db, projectId, ct))?.Revision };
            var draft = new FeatureDeliveryPlanRecord { ProjectId = projectId, Id = id, Snapshot = JsonSerializer.Serialize(next), State = "Draft", UpdatedAt = clock.GetUtcNow() };
            db.FeatureDeliveryPlans.Add(draft);
            await db.SaveChangesAsync(ct);
            return Results.Ok(SavedWizardDraft(draft, next));
        });

    internal sealed record BriefImplementationInput(bool UsePenpot, string? CheckProfile = null, string? PenpotUrl = null);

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
                feature!.CreatedBy = db.WorkspaceUserId;
                await FeatureTrackerSync.Queue(feature, db, clock, ct);
                var autoSync = db.FeatureTrackerSync.Local.Any(item => item.FeatureId == feature.Id);
                var snapshot = new WizardSnapshot(turn.Text, design.Repository ?? "", "", design.TrackerVersion ?? Guid.Empty, design.Board ?? "",
                    plan.ProjectVersion!.Value, "", plan.Sources, false, proposal);
                existing = new() { ProjectId = projectId, Id = version, FeatureId = feature!.Id, Snapshot = JsonSerializer.Serialize(snapshot),
                    ApprovedPlan = JsonSerializer.Serialize(proposal), State = autoSync || design.Provider == "Prism" ? "BriefSaved" : "BriefPending", UpdatedAt = clock.GetUtcNow() };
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
