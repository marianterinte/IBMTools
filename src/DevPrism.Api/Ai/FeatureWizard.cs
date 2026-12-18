// Spec: 09_CHAT_AND_ACTIONS and feature-delivery-poc/03. Versioned feature planning and explicit delivery approvals.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    internal static readonly string[] WizardImplementationStates = ["Implementing", "PreparingTask", "StartingTask", "WritingCode", "RecoveringEdit", "FixingChecks", "TestingApi", "TestingWeb", "SavingCommit"];
    internal static readonly string[] WizardPublicationStates = ["Publishing", "PushingBranch", "ConfirmingIssue", "OpeningPullRequest", "SyncingBoard", "BoardUpdating"];

    /// <summary>Records an observed stage so Delivery can follow work across reloads.</summary>
    internal static async Task SaveWizardStage(DevPrismDbContext db, FeatureDeliveryPlanRecord row, string stage, TimeProvider clock, CancellationToken ct)
    {
        row.State = stage;
        row.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Registers the independent wizard and feature-scoped delivery surface.</summary>
    internal static void MapFeatureWizard(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{projectId:guid}");
        MapFeatureBriefs(project);
        MapFeatureVisuals(project);
        project.MapGet("/feature-plans/availability", WizardAvailability).Produces<WizardCapability>().Produces(404).ProducesProblem(503);
        project.MapPost("/feature-plans/check", CheckWizardSetup).Produces<WizardSetup>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/feature-plans", DraftWizardPlan).Produces<WizardDraft>().ProducesValidationProblem().Produces(404)
            .ProducesProblem(409).ProducesProblem(422).ProducesProblem(429).ProducesProblem(502).ProducesProblem(503).ProducesProblem(504);
        project.MapPost("/features/{featureId:guid}/implementation-plan", DraftFromBrief).Produces<WizardDraft>()
            .ProducesValidationProblem().Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/feature-plans/{planId:guid}/execute", QueueWizardPlan).Produces<WizardAccepted>(202)
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapGet("/features/{featureId:guid}/delivery", ReadWizardDelivery).Produces<WizardDelivery>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/resume", ResumeWizardDelivery).Produces<WizardAccepted>(202)
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapGet("/features/{featureId:guid}/delivery/design", ReadWizardDesignLink).Produces<WizardDesign>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/design/read", ReadWizardDesign).AllowProjectMember().Produces<WizardDesign>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/issue/read", ReadWizardIssue).AllowProjectMember().Produces<DotNetReactBootstrap.IssueObservation>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/pull/read", ReadWizardPull).AllowProjectMember().Produces<DotNetReactBootstrap.PullObservation>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/open-pulls/read", ReadOpenWizardPulls).AllowProjectMember().Produces<DotNetReactBootstrap.OpenPulls>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/board/read", ReadWizardBoard).AllowProjectMember().Produces<WizardBoardObservation>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/review", ReviewWizardChanges).Produces<WizardDelivery>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/publish", PublishWizardDelivery).Produces<WizardDelivery>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/reconcile", ReconcileWizardDelivery).Produces<WizardDelivery>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/merge", MergeWizardDelivery).Produces<WizardDelivery>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        MapFeatureBranchPreview(project);
    }

    /// <summary>Explains the saved prerequisites without contacting GitHub, IBM, or Figma.</summary>
    private static Task<IResult> WizardAvailability(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, IbmProfiles profiles, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        var repo = GitHubRepoRef.Parse(project.GitHubRepository);
        var repoConfigured = project is { BackendStack: ".NET", FrontendStack: "React" } && repo is not null;
        var runnerStatus = !repoConfigured || !runner.IsFeatureConfigured(projectId, repo!) ? "NotConfigured"
            : await runner.IsFeatureRunnerReady(ct) ? "Ready" : "Unavailable";
        var aiStatus = profiles.Find(IbmProfiles.CodingAgents)?.PrepareTest(out _) ?? TestState.KeyRequired;
        var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
        var boardConfigured = tracker is not null && TryWizardBoard(tracker, out _);
        var checks = new WizardPrerequisites(repoConfigured, aiStatus.ToString(), runnerStatus, boardConfigured);
        if (!repoConfigured) return Results.Ok(new WizardCapability(false, "DeliverySettings",
            "Save the .NET and React stack and the GitHub repository in Delivery settings.", runnerStatus, checks));
        if (aiStatus != TestState.Ready) return Results.Ok(new WizardCapability(false, "AiSettings",
            "Select OpenCode and save its key and model in AI settings.", runnerStatus, checks));
        return Results.Ok(new WizardCapability(true, Runner: runnerStatus, Prerequisites: checks));
    });

    /// <summary>Checks the exact repository and tracker without calling IBM, Figma or writing to GitHub.</summary>
    private static Task<IResult> CheckWizardSetup(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        GitHubRepoReader reader, GitHubAuthorization github, ILoggerFactory logs, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var repo = GitHubRepoRef.Parse(await Repository(projectId, db, ct));
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            var main = repo is null ? null : await reader.CheckMain(repo, ct);
        var boardStatus = "NotConfigured";
            string[] columns = [];
            if (tracker is not null && TryWizardBoard(tracker, out _))
            {
                var observation = await GitHubProjectsEndpoints.ObserveSelection(projectId, tracker.Id, github, db, logs, ct);
                boardStatus = observation.Observation?.Board is not null ? "ReadSucceeded" : observation.Observation?.Status
                    ?? (observation.Error is IStatusCodeHttpResult { StatusCode: 409 } ? "Busy" : "Unavailable");
                columns = observation.Observation?.Board?.Statuses.ToArray() ?? [];
            }
            if (tracker != await ProjectTrackerEndpoints.LoadActive(projectId, db, ct)
                || repo != GitHubRepoRef.Parse(await Repository(projectId, db, ct))) return Conflict("Project setup changed. Check it again.");
            return Results.Ok(new WizardSetup(main?.Status ?? "RepositoryRequired", main?.Commit, boardStatus,
                github.Token?.CanWriteProjects == true, columns, clock.GetUtcNow()));
        });

    /// <summary>Projects the exact inputs consulted and the pinned target; a design link is not AI evidence.</summary>
    private static WizardDraft SavedWizardDraft(FeatureDeliveryPlanRecord row, WizardSnapshot snapshot) => new("proposal", "Review the saved plan.",
        row.Id, snapshot.Repo, snapshot.Base, snapshot.Board, WizardBranch(row.Id, snapshot), snapshot.CanWriteBoard, snapshot.Proposal,
        snapshot.DesignId, row.UpdatedAt.AddMinutes(30), snapshot.Sources, snapshot.Files, snapshot.CheckProfile,
        snapshot.PenpotContext is { } design ? new(design.Url, design.ObservedAt, design.Layout, design.Revision) : null,
        snapshot.CodeRulesRevision);

    /// <summary>Produces a one-shot draft from project context without creating a feature, session or remote artifact.</summary>
    private static Task<IResult> DraftWizardPlan(Guid projectId, WizardInput input, DevPrismDbContext db, IConfiguration configuration,
        GitHubRepoReader reader, IbmProfiles profiles, OpenCodeModelProbe probe, GitHubAuthorization github,
        TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.AllowIbm) return Invalid("allowIbm", "Allow sending this request and limited code context to IBM before drafting.");
        var checkProfile = input.CheckProfile ?? DotNetReactBootstrap.StandardChecks;
        if (!DotNetReactBootstrap.ValidCheckProfile(checkProfile)) return Invalid("checkProfile", "Choose a supported verification profile.");
        var text = input.Request?.Trim();
        var answer = input.Answer?.Trim();
        if (text is not { Length: > 0 and <= 2200 } || text.Contains('\0') || answer is { Length: > 500 } || answer?.Contains('\0') == true)
            return Invalid("request", "Enter a request up to 2,200 characters and an optional answer up to 500 characters.");
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        if (project is not { BackendStack: ".NET", FrontendStack: "React" } || GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo)
            return Conflict("Configure a .NET + React delivery repository for this project.");
        var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
        var boardUrl = tracker is not null && TryWizardBoard(tracker, out var board) ? board.Url : "";
        if (input.DesignId is { } designId && await LoadWizardFrame(projectId, designId, db, ct) is null)
            return Invalid("designId", "Choose a saved Figma frame in this project.");
        var profile = profiles.Find(IbmProfiles.CodingAgents);
        if (profile is null) return Conflict("Configure the IBM OpenCode profile before drafting.");
        var readiness = profile.PrepareTest(out var credential);
        if (credential is null) return PlanningProblem(readiness);
        if (Sensitive(text, credential.ApiKey) || answer is not null && Sensitive(answer, credential.ApiKey)) return PlanningProblem(TestState.SensitiveInput);
        if (!DraftSlot.Wait(0)) return DraftProblem(TestState.Busy);
        try
        {
            if (input.RequestId is { } requestId)
            {
                if (requestId == Guid.Empty) return Invalid("requestId", "Use a valid draft request ID.");
                var prior = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == requestId, ct);
                if (prior is not null)
                {
                    var saved = ReadWizardSnapshot(prior);
                    return prior.State == "Draft" && saved.BriefFeatureId is null && saved.Request == text && saved.Clarification == answer
                        && saved.DesignId == input.DesignId && (saved.CheckProfile ?? DotNetReactBootstrap.StandardChecks) == checkProfile
                        && saved.CodeRulesRevision == project.CodeRulesRevision
                        ? Results.Ok(SavedWizardDraft(prior, saved)) : Conflict("This draft request ID has already been used. Start a fresh plan.");
                }
            }
            var source = await reader.ReadMain(repo, text, ct);
            if (source is not { Status: "Ready", Commit: { } basis, Excerpts: { } excerpts })
                return Conflict($"GitHub main could not be read ({source.Status}). Try Review plan again.");
            var context = await ReadPlanningContext(projectId, db, null, text, ct);
            if (context.Limited) return Results.Problem(statusCode: 422,
                title: "This request matches more local work items or decisions than Prism can safely include. Narrow it to one feature before reviewing the plan.");
            var request = string.IsNullOrWhiteSpace(answer) ? text : $"{text}\n\nUser's answer to the clarification: {answer}";
            var facts = excerpts.Select(file => new PlanningFact("github-source-excerpt", file.Path, null, file.Text));
            var codeRules = ProjectCode.Guidance(project);
            var id = input.RequestId ?? Guid.NewGuid();
            var response = await probe.DraftFeaturePlan(profile, credential.ModelId, request, [.. context.Facts, .. facts,
                .. codeRules.Select(rule => new PlanningFact("project-coding-preference", "Code settings (within runner scope)", project.CodeRulesRevision, rule))], ct,
                new(projectId, "Feature planning", Correlation: id));
            if (response is not { State: TestState.Succeeded, Answer: { } result }) return WizardPlanningProblem(response);
            if (result.Proposal is not { } proposal)
                return Results.Ok(new WizardDraft(result.Kind == "question" && !string.IsNullOrWhiteSpace(answer) ? "answer" : result.Kind,
                    result.Kind == "question" && !string.IsNullOrWhiteSpace(answer) ? "Prism still needs more detail. Update the original request and try again." : result.Message));
            var branch = DotNetReactBootstrap.WizardFeatureBranch(id, proposal.Title);
            var snapshot = new WizardSnapshot(text, repo, basis, boardUrl.Length > 0 ? tracker!.Version : Guid.Empty, boardUrl, project.Version, credential.ModelId,
                context.Sources, github.Token?.CanWriteProjects == true, proposal, input.DesignId, Branch: branch,
                Files: excerpts.Select(file => file.Path).ToArray(), Clarification: answer, CheckProfile: checkProfile,
                CodeRulesRevision: project.CodeRulesRevision, CodeRules: codeRules);
            var row = new FeatureDeliveryPlanRecord { Id = id, ProjectId = projectId, Snapshot = JsonSerializer.Serialize(snapshot), State = "Draft", UpdatedAt = clock.GetUtcNow() };
            db.FeatureDeliveryPlans.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Ok(SavedWizardDraft(row, snapshot) with { Message = result.Message });
        }
        finally { DraftSlot.Release(); }
    });

    /// <summary>Reports the planning failure while keeping local saving available.</summary>
    private static IResult WizardPlanningProblem(PlanningObservation observation) => observation.State switch
    {
        TestState.InvalidDraft or TestState.InvalidResponse or TestState.NoAssistantText => Results.Problem(statusCode: 502,
            title: (observation.Diagnostic ?? "IBM did not return a usable feature plan.") + " Your request is still here. Retry or save a local record.",
            extensions: new Dictionary<string, object?> { ["code"] = observation.State.ToString() }),
        _ => PlanningProblem(observation.State),
    };

    /// <summary>Saves one exact edited plan and durably schedules isolated implementation.</summary>
    private static Task<IResult> QueueWizardPlan(Guid projectId, Guid planId, WizardExecute input, HttpContext context, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, IbmProfiles profiles, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || input.Proposal is null) return Invalid("approved", "Review and approve the plan before executing.");
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Id == planId, ct);
            if (row is null) return Results.NotFound();
            var approved = JsonSerializer.Serialize(input.Proposal);
            if (row.FeatureId is { } existing) return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, existing) : Conflict("A different version of this plan already ran.");
            var target = ReadWizardSnapshot(row);
            if (target.PenpotContext is not null && !context.User.IsInRole(WorkspaceAccess.Manager)) return Results.StatusCode(403);
            if (row.State == "Adopted" && target.BriefFeatureId is { } adopted)
                return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, adopted) : Conflict("A different version of this plan already ran.");
            if (row.State != "Draft") return Conflict("This proposal cannot be executed here.");
            if (clock.GetUtcNow() - row.UpdatedAt > TimeSpan.FromMinutes(30)) return Conflict("This plan expired. Use Review plan to refresh it.");
            var profile = profiles.Find(IbmProfiles.CodingAgents);
            if (profile is null) return Conflict("The IBM model is no longer available.");
            profile.PrepareTest(out var credential);
            if (credential is null || credential.ModelId != target.Model) return Conflict("The IBM profile changed. Refresh the plan.");
            if (target.ManualBrief ? !ValidManualBrief(input.Proposal, credential.ApiKey, target.ExistingRecordVersion is not null)
                : !ValidProposal(input.Proposal, credential.ApiKey))
                return Invalid("proposal", "Use valid brief text and single-line criteria without credentials.");
            if (WizardPlanStructureChanged(input.Proposal, target.Proposal)) return Invalid("proposal", "Only the reviewed title, description, criteria and assumptions may be edited.");
            if (target.BriefFeatureId is not null && approved != JsonSerializer.Serialize(target.Proposal))
                return Conflict("Implementation must use the accepted brief for this existing feature.");
            if (!runner.IsFeatureConfigured(projectId, target.Repo) || !await runner.IsFeatureRunnerReady(ct))
                return Results.Problem(statusCode: 503, title: DotNetReactBootstrap.StartRunner);
            if (await runner.CheckFeatureBase(target.Repo, target.Base, ct) is { } baseProblem) return Conflict(baseProblem.Message);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Re-read under the project lock so simultaneous submissions cannot both insert a feature.
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
                return Results.NotFound();
            await db.Entry(row).ReloadAsync(ct);
            if (db.Entry(row).State == EntityState.Detached) return Results.NotFound();
            if (row.FeatureId is { } concurrent) return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, concurrent) : Conflict("A different version of this plan already ran.");
            if (row.State == "Adopted" && target.BriefFeatureId is { } accepted)
                return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, accepted) : Conflict("A different version of this plan already ran.");
            if (!await WizardTargetCurrent(projectId, target, db, ct) || !await CodeRulesCurrent(projectId, target, db, ct))
                return Conflict("Project context or Code rules changed. Refresh the plan and review again.");
            if (target.BriefFeatureId is { } briefId)
            {
                if (!await FeatureWorkIsOpen(projectId, briefId, db, ct)) return ClosedFeature();
                var brief = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == briefId, ct);
                if (target is { ExistingRecordVersion: { } version, PreviousRevision: null })
                {
                    if (brief is not null || !await db.Features.AnyAsync(item => item.ProjectId == projectId && item.Id == briefId && item.Version == version, ct)
                        || await db.ChatPlanReceipts.AnyAsync(item => item.ProjectId == projectId && item.FeatureId == briefId, ct))
                        return Conflict("This feature changed or has another delivery. Open it again before implementing.");
                    row.FeatureId = briefId;
                    row.ApprovedPlan = approved;
                    row.State = "Queued";
                    row.UpdatedAt = clock.GetUtcNow();
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return AcceptedWizard(projectId, briefId);
                }
                if (brief is null || !CanRefreshExistingPlan(brief) || brief.UpdatedAt != target.PreviousRevision)
                    return Conflict("This feature's delivery changed. Open it again before preparing a new plan.");
                var previous = ReadWizardSnapshot(brief) with { BriefFeatureId = briefId };
                db.FeatureDeliveryPlans.Add(new() { Id = Guid.NewGuid(), ProjectId = projectId, Snapshot = JsonSerializer.Serialize(previous),
                    ApprovedPlan = brief.ApprovedPlan, Evidence = brief.Evidence, Publication = brief.Publication,
                    State = "Superseded", UpdatedAt = brief.UpdatedAt });
                brief.Snapshot = row.Snapshot;
                brief.ApprovedPlan = approved;
                brief.Evidence = null;
                brief.Candidate = null;
                brief.State = "Queued";
                brief.UpdatedAt = clock.GetUtcNow();
                row.State = "Adopted";
                row.ApprovedPlan = approved;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return AcceptedWizard(projectId, briefId);
            }
            var key = FeatureKey(input.Proposal.Title);
            key = (key.Length == 0 ? "work-item" : key[..Math.Min(key.Length, 60)].TrimEnd('-')) + "-" + planId.ToString("N")[..12];
            if (FeatureEndpoints.Validate(projectId, new(key, input.Proposal.Title, input.Proposal.Description, input.Proposal.Kind), clock, out var feature) is { } error) return error;
            db.Features.Add(feature!);
            row.FeatureId = feature!.Id;
            row.ApprovedPlan = approved;
            row.State = "Queued";
            row.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await db.DevelopmentUsage.Where(item => item.ProjectId == projectId && item.CorrelationId == planId
                && item.Operation == "Feature planning" && item.FeatureId == null)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.FeatureId, feature.Id), ct);
            await transaction.CommitAsync(ct);
            return AcceptedWizard(projectId, feature.Id);
        });

    /// <summary>Compares normalized approved content even if PostgreSQL has reformatted the JSON.</summary>
    private static bool SameApproval(string? stored, string proposed) => stored is not null
        && JsonSerializer.Serialize(JsonSerializer.Deserialize<PlanningProposal>(stored)) == proposed;

    /// <summary>Prevents client edits to the internal task graph and workflow kind.</summary>
    private static bool WizardPlanStructureChanged(PlanningProposal edited, PlanningProposal original) => edited.Kind != original.Kind
        || JsonSerializer.Serialize(edited.Tasks) != JsonSerializer.Serialize(original.Tasks);

    /// <summary>Reads delivery locally by feature ID with no dependence on a chat turn.</summary>
    private static Task<IResult> ReadWizardDelivery(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        if (row is not null) return Results.Ok(WizardView(row));
        var legacy = await ReadLegacyFeatureDelivery(projectId, featureId, db, runner, ct);
        return legacy is null ? Results.NotFound() : Results.Ok(legacy);
    });

    /// <summary>Requeues an interrupted local attempt without creating a second feature or publishing anything.</summary>
    private static Task<IResult> ResumeWizardDelivery(Guid projectId, Guid featureId, WizardResume input, HttpContext context, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, GitHubRepoReader reader, IbmProfiles profiles, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved || !GitHubRepoReader.ValidCommit(input.Base)) return Invalid("approved", "Confirm the approved base before resuming.");
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        if (row is null) return Results.NotFound();
        if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
        var target = ReadWizardSnapshot(row);
        if (target.PenpotContext is not null && !context.User.IsInRole(WorkspaceAccess.Manager)) return Results.StatusCode(403);
        if (target.Base != input.Base) return Conflict("The approved base changed. Refresh this feature.");
        if (!await WizardTargetCurrent(projectId, target, db, ct) || !await CodeRulesCurrent(projectId, target, db, ct))
            return Conflict("Project context or Code rules changed. Review a fresh plan for this feature.");
        if (row.State == "Queued" || WizardImplementationStates.Contains(row.State)) return AcceptedWizard(projectId, featureId);
        if (row.State != "Interrupted" && !CanRetryWizard(WizardView(row))) return Conflict("This implementation needs a fresh plan or a verified result.");
        if (!await runner.IsFeatureRunnerReady(ct)) return Results.Problem(statusCode: 503, title: DotNetReactBootstrap.StartRunner);
        if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile || profile.PrepareTest(out var credential) != TestState.Ready
            || credential?.ModelId != target.Model) return Conflict("The saved OpenCode model changed. Review a fresh plan.");
        var main = await reader.CheckMain(target.Repo, ct);
        if (main.Status != "Ready") return Conflict($"GitHub main could not be verified ({main.Status}). Try again.");
        if (main.Commit != target.Base)
        {
            await db.FeatureDeliveryPlans.Where(item => item.ProjectId == projectId && item.Id == row.Id && item.State == row.State && item.UpdatedAt == row.UpdatedAt)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, "NeedsNewPlan").SetProperty(item => item.UpdatedAt, clock.GetUtcNow()), ct);
            return Conflict(DotNetReactBootstrap.MainMoved);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockBriefProject(projectId, db, ct)) return Results.NotFound();
        if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
        var count = await db.FeatureDeliveryPlans.Where(item => item.ProjectId == projectId && item.Id == row.Id && item.State == row.State && item.UpdatedAt == row.UpdatedAt)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, "Queued").SetProperty(item => item.UpdatedAt, clock.GetUtcNow()), ct);
        await transaction.CommitAsync(ct);
        return count == 1 ? AcceptedWizard(projectId, featureId) : Conflict("The delivery state changed. Refresh before continuing.");
    });

    private static bool CanRetryWizard(WizardDelivery view) => view.State == "Blocked" && view.Evidence?.Run.Status is
        "RunnerUnavailable" or "BaseUnavailable" or "RunnerFailed" or "NoImplementation" or "ChecksFailed" or "DiffUnavailable" or "BranchFailed" or "StaleBase" or "Unavailable";

    /// <summary>Checks local lifecycle independently of the delivery outcome.</summary>
    internal static Task<bool> FeatureWorkIsOpen(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct) =>
        db.Features.AnyAsync(item => item.ProjectId == projectId && item.Id == featureId && item.ArchivedAt == null && item.DoneAt == null, ct);

    private static IResult ClosedFeature() => Conflict("Restore or reopen this feature in Prism before starting or publishing work.");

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

    /// <summary>Shows a stored design link without making a provider call or claiming file access.</summary>
    private static Task<IResult> ReadWizardDesignLink(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        if (row is null) return Results.NotFound();
        var target = ReadWizardSnapshot(row);
        if (target.BriefDesign is { } link && TryBriefDesign(link.Provider, link.ScopeKey, out var design))
        {
            CanvasLayout? layout = null;
            if (link is { Direct: false, OperationId: Guid operation, FrameId: Guid frameId })
            {
                var receipt = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId
                    && item.Id == operation && item.State == "DesignConfirmed", ct);
                if (receipt is not null && ReadWizardSnapshot(receipt).PenpotAttempt is { } attempt
                    && attempt.FrameId == frameId && attempt.SavedFeatureId == featureId
                    && (attempt.ConfirmedLayout ?? attempt.Layout) is { } savedLayout && ValidCanvas(savedLayout)) layout = savedLayout;
            }
            return Results.Ok(new WizardDesign(link.FrameId is null ? "LinkOnly" : "FrameLinked",
                link.FrameId is Guid frame ? design.SourceUrl + $"&board-id={frame:D}" : design.SourceUrl, null, Provider: design.Provider,
                Layout: layout, CanRecreate: row.State == "BriefSaved" && row.Publication is null && target.ManualBrief
                    && link.FrameId is not null && link.OperationId is not null));
        }
        return target.DesignId is { } id && await LoadWizardFrame(projectId, id, db, ct) is { } source
            ? Results.Ok(new WizardDesign("NotChecked", source.SourceUrl, null)) : Results.NotFound();
    });

    /// <summary>Reads either metadata or an image on demand, never both and never sends the result to IBM.</summary>
    private static Task<IResult> ReadWizardDesign(Guid projectId, Guid featureId, bool? preview, DevPrismDbContext db, IConfiguration configuration,
        McpSessionState sessions, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (await FeatureFrame(projectId, featureId, db, ct) is not { } source) return Results.NotFound();
        WizardDesign Result(string status, string[]? layers = null, byte[]? png = null, long? retry = null) =>
            new(status, source.SourceUrl, clock.GetUtcNow(), layers, png, RetryAfterSeconds: retry);
        if (!sessions.Operation.Wait(0)) return McpOperations.Busy();
        try
        {
            var profile = await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct);
            if (!profile.Enabled || profile.Endpoint is null || sessions.Token(profile) is not { } token) return Results.Ok(Result("SignInRequired"));
            if (sessions.FigmaCooldown() is { } wait) return Results.Ok(Result("RateLimited", retry: wait));
            var result = await McpRemote.Check(profile, token, source, ct, figmaMetadata: preview != true, figmaScreenshot: preview == true);
            if (profile != await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct)) return McpProfiles.Conflict();
            if (await FeatureFrame(projectId, featureId, db, ct) != source) return Results.NotFound();
            sessions.Set(profile, result.Status, result.Status is "SignInRequired" or "AccessDenied" ? null : token);
            return Results.Ok(Result(result.SourceStatus ?? result.Status, result.Layers, result.Png,
                result.Status == "RateLimited" ? sessions.PauseFigma(result.RetryAfterSeconds) : null));
        }
        finally { sessions.Operation.Release(); }
    });

    /// <summary>Reads the issue confirmed for this delivery, never an arbitrary browser-supplied URL.</summary>
    private static Task<IResult> ReadWizardIssue(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        var view = row is null ? await ReadLegacyFeatureDelivery(projectId, featureId, db, runner, ct) : WizardView(row);
        if (view?.Publication?.IssueUrl is not { } url) return Results.NotFound();
        return Results.Ok(await runner.ReadDeliveredIssue(projectId, view.Repository, url, ct));
    });

    /// <summary>Refreshes the confirmed PR identity without confusing current provider state with the tested commit.</summary>
    private static Task<IResult> ReadWizardPull(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        var view = row is null ? await ReadLegacyFeatureDelivery(projectId, featureId, db, runner, ct) : WizardView(row);
        if (view?.Publication?.PullRequest is not { } pull || view.Evidence?.Run.Branch is not { } branch) return Results.NotFound();
        return Results.Ok(await runner.ReadDeliveredPull(projectId, view.Repository, branch, pull.Number, ct, verifyMain: true));
    });

    /// <summary>Resolves only the saved Figma frame for the feature currently being viewed.</summary>
    private static async Task<SourceSelection?> FeatureFrame(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct)
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        return row is not null && ReadWizardSnapshot(row).DesignId is { } id ? await LoadWizardFrame(projectId, id, db, ct) : null;
    }

    /// <summary>Shows repository PRs even if a local feature was deleted, and links matching deliveries without recreating them.</summary>
    private static Task<IResult> ReadOpenWizardPulls(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var saved = await db.Projects.AsNoTracking().Where(row => row.Id == projectId).Select(row => row.GitHubRepository).SingleAsync(ct);
        if (GitHubRepoRef.Parse(saved) is not { } repo || !runner.IsFeatureConfigured(projectId, repo))
            return Results.Ok(new DotNetReactBootstrap.OpenPulls("RepositoryNotConfigured"));
        var result = await runner.ReadOpenPulls(projectId, repo, ct);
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

    private sealed record ReviewQueueLink(Guid FeatureId, string Url);

    /// <summary>Verifies a confirmed issue against the current configured board, without moving or adding the card.</summary>
    private static Task<IResult> ReadWizardBoard(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, GitHubAuthorization github, ILoggerFactory logs, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            var view = row is null ? await ReadLegacyFeatureDelivery(projectId, featureId, db, runner, ct) : WizardView(row);
            if (view?.Publication?.IssueUrl is not { } issue) return Results.NotFound();
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            if (tracker is null || !TryWizardBoard(tracker, out var target)
                || !string.Equals(target.Url, view.Board, StringComparison.OrdinalIgnoreCase))
                return Conflict("This delivery is not linked to the active project board.");
            var read = await GitHubProjectsEndpoints.ObserveSelection(projectId, tracker.Id, github, db, logs, ct);
            if (read.Error is { } error) return error;
            if (tracker != await ProjectTrackerEndpoints.LoadActive(projectId, db, ct)) return Conflict("The active board changed during the read.");
            var observed = clock.GetUtcNow();
            if (read.Observation?.Board is not { } board)
                return Results.Ok(new WizardBoardObservation(read.Observation?.Status ?? "Unavailable", target.Url, observed));
            var card = board.Items.FirstOrDefault(item => !item.DetailsUnavailable && string.Equals(item.Url, issue, StringComparison.OrdinalIgnoreCase));
            var status = card is not null ? "ReadSucceeded"
                : board.Truncated || board.Items.Any(item => item.DetailsUnavailable) ? "NotConfirmed" : "NotOnBoard";
            return Results.Ok(new WizardBoardObservation(status, target.Url, observed, card?.Status));
        });

    /// <summary>Resolves authorized node links without widening the project's provider scope.</summary>
    private static async Task<SourceSelection?> LoadWizardFrame(Guid projectId, Guid id, DevPrismDbContext db, CancellationToken ct)
    {
        var key = await SourceSelectionEndpoints.SavedSelections(db, projectId).Where(row => row.Id == id && row.Provider == SourceSelection.Figma)
            .Select(row => row.ScopeKey).SingleOrDefaultAsync(ct);
        return key is not null && key.Contains("?node-id=", StringComparison.Ordinal) && SourceSelection.TryRead(SourceSelection.Figma, key, out var source)
            ? source : null;
    }

    /// <summary>Reviews the verified diff and evidence without granting approval to publish or merge.</summary>
    private static Task<IResult> ReviewWizardChanges(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        IbmProfiles profiles, OpenCodeModelProbe model, RatingCodingPilot pilot, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is running. Try again when it finishes.");
            try
            {
                var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
                if (row is null) return Results.NotFound();
                var view = WizardView(row);
                if (view.Evidence is not { Run: { Status: "Passed", Commit: { } head }, Diff: { } diff } evidence
                    || profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return Conflict("The tested diff or IBM profile is not available.");
                var checks = evidence.Run.Message + "\n" + string.Join('\n', (evidence.Run.Output ?? "").Split('\n')
                    .Where(line => line.StartsWith("Prism: ", StringComparison.Ordinal)));
                var project = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct);
                var review = await model.ReadFeatureReview(profile, expectedModel: null, diff,
                    string.Join('\n', view.Proposal.AcceptanceCriteria), checks, ct, ProjectCode.Guidance(project), new(projectId, "Code review", featureId));
                if (review.Answer is not { } answer)
                    return Conflict($"IBM review was not available ({review.State}). You can still review the tested diff in Prism.");
                row.Evidence = JsonSerializer.Serialize(evidence with { Review = new(head, answer.Message) });
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                return Results.Ok(WizardView(row));
            }
            finally { pilot.Slot.Release(); }
        });

    /// <summary>Approves publication only for the displayed target and independently tested head.</summary>
    private static Task<IResult> PublishWizardDelivery(Guid projectId, Guid featureId, WizardPublish input, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, RatingCodingPilot pilot, GitHubAuthorization github, ILoggerFactory logs,
        TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved || !GitHubRepoReader.ValidCommit(input.Head) || !GitHubRepoReader.ValidCommit(input.Base))
            return Invalid("approved", "Approve the exact tested changes before publishing.");
        if (!await pilot.Slot.WaitAsync(TimeSpan.FromSeconds(25), ct))
            return Results.Problem(statusCode: 503, title: "The runner is still busy. This request did not publish anything. Try again when the active run finishes.");
        var started = false;
        try
        {
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            if (row is null) return Results.NotFound();
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            var view = WizardView(row);
            if (view.Evidence is not { Run: { Status: "Passed", Branch: { } branch, Commit: { } head }, Diff: { } diff }
                || view.Base != input.Base || head != input.Head) return Conflict("The approved diff no longer matches the tested artifact.");
            if (row.State == "Published" && !input.SyncBoard) return Results.Ok(view);
            if (row.State is not ("ReadyToPublish" or "PublishPartial" or "PublishUnknown" or "Published")) return Conflict("There is no publishable result for this feature.");
            var target = ReadWizardSnapshot(row);
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            if (!await WizardTargetCurrent(projectId, target, db, ct)) return Conflict("The delivery target or approved context changed.");
            GitHubProjectRef? board = tracker is not null && TryWizardBoard(tracker, out var activeBoard) ? activeBoard : null;
            var boardGrant = github.Token;
            if (input.SyncBoard)
            {
                if (board is null) return Conflict("Select an active GitHub Projects board before syncing the issue.");
                if ((target.Board.Length == 0 || input.BoardUrl is not null) && input.BoardUrl != board.Url)
                    return Conflict("Review the current board destination before syncing the issue.");
                if (target.Board.Length > 0 && !string.Equals(target.Board, board.Url, StringComparison.OrdinalIgnoreCase))
                    return Conflict("The active board differs from the saved delivery board. Restore the original board before syncing.");
                if (view.Publication?.PullRequest is not { } recorded || view.Publication.IssueUrl is null || recorded.Head != head
                    || (await runner.ReadDeliveredPull(projectId, target.Repo, branch, recorded.Number, ct)).Pull is not { } currentPull
                    || currentPull.Head != head || currentPull.State is not ("open" or "merged"))
                    return Conflict("The linked pull request is no longer open or merged at the tested commit.");
                if (input.BoardColumn != (currentPull.State == "merged" ? "Done" : "In Review"))
                    return Conflict("The PR state or approved board column changed. Review the board update again.");
                if (boardGrant?.CanWriteProjects != true)
                    return Conflict("Authorize GitHub Projects write access before updating the board.");
                if (tracker != await ProjectTrackerEndpoints.LoadActive(projectId, db, ct))
                    return Conflict("The board changed during verification. Review the destination again.");
            }
            if (await runner.ReadFeatureDiff(projectId, target.Repo, target.Base, head, ct) != diff) return Conflict("The original tested diff could not be verified.");
            if (input.SyncBoard && target.Board.Length == 0 && board is not null && tracker is not null)
                row.Snapshot = JsonSerializer.Serialize(target with { Board = board.Url, TrackerVersion = tracker.Version });
            row.State = input.SyncBoard ? "BoardUpdating" : "Publishing";
            row.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            started = true;
            // The persisted checkpoint survives browser disconnect. The existing broker verifies refs and reconciles prior writes.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var token = deadline.Token;
            DotNetReactBootstrap.DeliveryResult result;
            var lastConfirmed = view.Publication;
            var issueAttempted = row.Publication is not null && JsonSerializer.Deserialize<WizardPublication>(row.Publication)?.IssueAttempted == true;

            // Preserve the attempted write even if its HTTP response or the local clone is lost.
            async Task RecordIssueAttempt(bool attempted, CancellationToken cancel)
            {
                issueAttempted = attempted;
                row.Publication = JsonSerializer.Serialize(new WizardPublication(lastConfirmed ?? new("IssueUnconfirmed", "Issue creation has not been confirmed."),
                    view.BoardStatus, IssueAttempted: attempted));
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(cancel);
            }

            // Persist each receipt before the next remote step can time out or the app can be restarted.
            async Task SaveReceipt(DotNetReactBootstrap.DeliveryResult receipt, CancellationToken cancel)
            {
                lastConfirmed = receipt with { IssueUrl = receipt.IssueUrl ?? lastConfirmed?.IssueUrl,
                    BoardUrl = lastConfirmed?.BoardUrl, PullRequest = receipt.PullRequest ?? lastConfirmed?.PullRequest };
                row.Publication = JsonSerializer.Serialize(new WizardPublication(lastConfirmed, view.BoardStatus, IssueAttempted: issueAttempted));
                if (receipt.PullRequest is not null && receipt.IssueUrl is not null) row.State = "Published";
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(cancel);
            }
            if (input.SyncBoard)
            {
                var previous = view.Publication!;
                var update = await runner.PrepareFeatureTask(projectId, target.Repo, featureId, view.Proposal, board!, boardGrant,
                    input.BoardColumn!, token, expectedIssue: previous.IssueUrl);
                result = update with { BranchUrl = previous.BranchUrl, PullRequest = previous.PullRequest };
            }
            else
                result = await runner.Deliver(projectId, row.Id, new(target.Repo, target.Base), branch, head, board,
                    null, token, view.Proposal, featureId, approvedBranch: WizardBranch(row.Id, target), setFeatureTodo: false,
                    progress: (stage, cancel) => SaveWizardStage(db, row, stage, clock, cancel), expectedIssue: view.Publication?.IssueUrl,
                    publishCodeOnly: true, checkpoint: SaveReceipt, issueAttempted: issueAttempted, recordIssueAttempt: RecordIssueAttempt);
            result = result with { BranchUrl = result.BranchUrl ?? view.Publication?.BranchUrl, IssueUrl = result.IssueUrl ?? view.Publication?.IssueUrl,
                PullRequest = result.PullRequest ?? view.Publication?.PullRequest, BoardUrl = result.BoardUrl ?? view.Publication?.BoardUrl };
            if (result.Status == "MainMoved" && (view.State is "PublishUnknown" or "PublishPartial"))
                result = result with { Status = "DeliveryUnconfirmed", Message = "Main advanced after an unconfirmed publication. Check the original branch, issue and pull request before preparing another plan." };
            var observedStatus = view.BoardStatus;
            // Keep provider receipts even if the follow-up read is interrupted. The mutation response alone is not the final board observation.
            row.Publication = JsonSerializer.Serialize(new WizardPublication(result, observedStatus, IssueAttempted: issueAttempted));
            await db.SaveChangesAsync(token);
            if (result.IssueUrl is { } issue && input.SyncBoard)
            {
                var observed = await GitHubProjectsEndpoints.ObserveSelection(projectId, tracker!.Id, github, db, logs, token);
                var card = observed.Observation?.Board?.Items.FirstOrDefault(item => !item.DetailsUnavailable
                    && string.Equals(item.Url, issue, StringComparison.OrdinalIgnoreCase));
                observedStatus = card is null ? null : card.Status ?? "No status";
                if (!string.Equals(observedStatus, input.BoardColumn, StringComparison.OrdinalIgnoreCase))
                    result = result with { Status = "BoardUnconfirmed", Message = result.Status == "IssueConfirmed"
                        ? "GitHub accepted the update, but the board read did not confirm the requested column." : result.Message };
            }
            row.Publication = JsonSerializer.Serialize(new WizardPublication(result, observedStatus, IssueAttempted: issueAttempted));
            row.State = result.Status switch
            {
                "MainMoved" => "NeedsNewPlan",
                _ when result is { PullRequest: not null, IssueUrl: not null } => "Published",
                "DeliveryUnconfirmed" or "PushUnconfirmed" or "IssueUnconfirmed" or "PullUnconfirmed" => "PublishUnknown",
                _ => "PublishPartial",
            };
            row.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
            return Results.Ok(WizardView(row));
        }
        finally
        {
            // If the provider outcome is unknown, surface it and require a reconciled retry instead of leaving a spinner.
            try
            {
                using var recover = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                if (started) await db.FeatureDeliveryPlans.Where(item => item.ProjectId == projectId && item.FeatureId == featureId && WizardPublicationStates.Contains(item.State))
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, input.SyncBoard ? "Published" : "PublishUnknown")
                        .SetProperty(item => item.UpdatedAt, clock.GetUtcNow()), recover.Token);
            }
            catch (Exception error) when (error is Npgsql.NpgsqlException or OperationCanceledException or TimeoutException) { }
            finally { pilot.Slot.Release(); }
        }
    });

    /// <summary>Merges only a confirmed PR at the exact tested and reviewed head, subject to GitHub policy.</summary>
    private static Task<IResult> MergeWizardDelivery(Guid projectId, Guid featureId, WizardMerge input, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, RatingCodingPilot pilot, DishRatingPreview preview, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || input.Number <= 0 || !GitHubRepoReader.ValidCommit(input.Head) || !GitHubRepoReader.ValidCommit(input.Base))
                return Invalid("approved", "Confirm the reviewed PR and commit IDs before merging.");
            if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is running. Try again when it finishes.");
            try
            {
                var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
                if (row is null) return Results.NotFound();
                if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
                var current = WizardView(row);
                if (current.State is not ("Published" or "PublishPartial") || current.Publication?.PullRequest is not { } pull
                    || current.Evidence is not { Run: { Status: "Passed", Branch: { } branch, Commit: { } tested }, Diff: { } diff }
                    || pull.Number != input.Number || pull.Head != tested || pull.Head != input.Head
                    || pull.Base != current.Base || pull.Base != input.Base) return Conflict("Review the currently tested PR commit before merging.");
                if (pull.Merged) return Results.Ok(current);
                if (!await WizardTargetCurrent(projectId, ReadWizardSnapshot(row), db, ct)) return Conflict("The reviewed delivery context changed.");
                if (await runner.ReadFeatureDiff(projectId, current.Repository, current.Base, tested, ct) != diff)
                    return Conflict("The original tested diff could not be verified.");
                DotNetReactBootstrap.PullRequest? merged;
                try { merged = await runner.MergeFeature(projectId, current.Repository, branch, pull, ct); }
                catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or IOException or OperationCanceledException or JsonException))
                { return Conflict("GitHub did not confirm the merge. Read the current PR before trying again."); }
                if (merged is not { Merged: true }) return Conflict("Merge was not confirmed. Check the PR head, main, and GitHub requirements.");
                row.Publication = JsonSerializer.Serialize(new WizardPublication(current.Publication! with { PullRequest = merged }, current.BoardStatus));
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                preview.RestartFromMain(projectId, current.Repository, afterMerge: true);
                return Results.Ok(WizardView(row));
            }
            finally { pilot.Slot.Release(); }
        });

    /// <summary>Parses the saved active board only; URLs from model or browser are not delivery targets.</summary>
    internal static bool TryWizardBoard(ProjectTrackerEndpoints.ActiveRow tracker, out GitHubProjectRef board)
    {
        board = default!;
        if (tracker.Provider != SourceSelection.GitHub || !SourceSelection.TryRead(tracker.Provider, tracker.ScopeKey, out var source)
            || !GitHubProjectRef.TryParse(new Uri(source.SourceUrl), out var verified)) return false;
        board = verified;
        return true;
    }

    /// <summary>Invalidates plans when project, tracker or consulted local decision revisions change.</summary>
    internal static async Task<bool> WizardTargetCurrent(Guid projectId, WizardSnapshot target, DevPrismDbContext db, CancellationToken ct) =>
        await db.Projects.AnyAsync(row => row.Id == projectId && row.Version == target.ProjectVersion, ct)
        && (target.DesignId is not { } design || await LoadWizardFrame(projectId, design, db, ct) is not null)
        && await PlanningSourcesCurrent(projectId, target.Sources, db, ct);

    internal static Task<bool> CodeRulesCurrent(Guid projectId, WizardSnapshot target, DevPrismDbContext db, CancellationToken ct) =>
        db.Projects.AnyAsync(row => row.Id == projectId && row.CodeRulesRevision == target.CodeRulesRevision, ct);

    private static IResult AcceptedWizard(Guid projectId, Guid featureId) =>
        Results.Accepted($"/api/v1/projects/{projectId:D}/features/{featureId:D}/delivery", new WizardAccepted(featureId));

    internal static WizardSnapshot ReadWizardSnapshot(FeatureDeliveryPlanRecord row) => JsonSerializer.Deserialize<WizardSnapshot>(row.Snapshot)!;

    /// <summary>Older approved plans keep their original branch name for retries and publication.</summary>
    internal static string WizardBranch(Guid id, WizardSnapshot snapshot) => snapshot.Branch ?? DotNetReactBootstrap.FeatureBranch(id, "Feature");

    private static WizardDelivery WizardView(FeatureDeliveryPlanRecord row)
    {
        var target = ReadWizardSnapshot(row);
        var publication = row.Publication is null ? null : JsonSerializer.Deserialize<WizardPublication>(row.Publication);
        var plan = JsonSerializer.Deserialize<PlanningProposal>(row.ApprovedPlan!)!;
        var evidence = row.Evidence is null ? null : JsonSerializer.Deserialize<WizardEvidence>(row.Evidence);
        return new(row.State, target.Repo, target.Base, target.Board, target.Request, plan, evidence, publication?.Result, publication?.BoardStatus,
            row.UpdatedAt, target.DesignId is not null || target.BriefDesign is not null, row.FeatureId, target.CheckProfile, target.ManualBrief,
            target.BriefDesign is { Provider: SourceSelection.Penpot, FrameId: not null, OperationId: not null, Direct: false },
            CriterionCoverage(plan.AcceptanceCriteria, target.CheckProfile, evidence?.Run));
    }

    internal sealed record WizardCapability(bool Enabled, string? Blocker = null, string? Reason = null, string? Runner = null,
        WizardPrerequisites? Prerequisites = null);
    internal sealed record WizardPrerequisites(bool RepositoryConfigured, string Model, string Runner, bool BoardConfigured);
    internal sealed record WizardSetup(string RepositoryStatus, string? Commit, string BoardStatus, bool HasBoardWriteGrant,
        string[] Columns, DateTimeOffset ObservedAt);
    internal sealed record WizardInput(string? Request, bool AllowIbm, string? Answer = null, Guid? DesignId = null, Guid? RequestId = null,
        string? CheckProfile = null);
    internal sealed record WizardExecute(bool Approved, PlanningProposal? Proposal);
    internal sealed record WizardResume(bool Approved, string? Base);
    internal sealed record WizardPublish(bool Approved, string? Base, string? Head, bool SyncBoard = false, string? BoardColumn = null, string? BoardUrl = null);
    internal sealed record WizardMerge(bool Approved, int Number, string? Base, string? Head);
    internal sealed record WizardDraft(string Kind, string Message, Guid? PlanId = null, string? Repository = null, string? Base = null,
        string? Board = null, string? Branch = null, bool CanWriteBoard = false, PlanningProposal? Proposal = null,
        Guid? DesignId = null, DateTimeOffset? ExpiresAt = null, PlanningSource[]? Sources = null, string[]? Files = null, string? CheckProfile = null,
        WizardDesignInput? DesignContext = null, long? CodeRulesRevision = null);
    internal sealed record WizardDesignInput(string Url, DateTimeOffset ObservedAt, CanvasLayout Layout, long? Revision = null);
    internal sealed record WizardAccepted(Guid FeatureId);
    internal sealed record WizardSnapshot(string Request, string Repo, string Base, Guid TrackerVersion, string Board, long ProjectVersion,
        string Model, PlanningSource[] Sources, bool CanWriteBoard, PlanningProposal Proposal, Guid? DesignId = null, bool TrackDuringExecution = false,
        Guid? BriefFeatureId = null, string? Branch = null, DateTimeOffset? PreviousRevision = null,
        string[]? Files = null, string? Clarification = null, string? CheckProfile = null, bool ManualBrief = false,
        BriefDesignReference? BriefDesign = null, PenpotAttempt? PenpotAttempt = null, ReviewedPenpotContext? PenpotContext = null,
        long? CodeRulesRevision = null, string[]? CodeRules = null, long? ExistingRecordVersion = null, FeatureVisualAttempt? VisualAttempt = null);
    internal sealed record WizardEvidence(DotNetReactBootstrap.Result Run, string? Diff = null, FeatureReview? Review = null);
    internal sealed record WizardPublication(DotNetReactBootstrap.DeliveryResult Result, string? BoardStatus, BriefApproval? BriefApproval = null,
        bool IssueAttempted = false);
    internal sealed record WizardDelivery(string State, string Repository, string Base, string Board, string Request, PlanningProposal Proposal,
        WizardEvidence? Evidence, DotNetReactBootstrap.DeliveryResult? Publication, string? BoardStatus, DateTimeOffset UpdatedAt, bool HasDesign,
        Guid? FeatureId = null, string? CheckProfile = null, bool ManualBrief = false, bool HasPenpotFrame = false,
        CriterionEvidence[]? CriteriaCoverage = null);
    internal sealed record WizardDesign(string Status, string Url, DateTimeOffset? ObservedAt, string[]? Layers = null, byte[]? Png = null,
        long? RetryAfterSeconds = null, string Provider = SourceSelection.Figma, CanvasLayout? Layout = null, bool CanRecreate = false);
    internal sealed record WizardBoardObservation(string Status, string Url, DateTimeOffset ObservedAt, string? Column = null);
}
