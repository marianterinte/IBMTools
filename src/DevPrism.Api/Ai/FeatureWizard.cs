// Spec: 09_CHAT_AND_ACTIONS and feature-delivery-poc/03. Versioned feature planning and explicit delivery approvals.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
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
            var boardWritable = false;
            string[] columns = [];
            if (tracker is not null && TryWizardBoard(tracker, out var board))
            {
                var observation = await GitHubProjectsEndpoints.ObserveSelection(projectId, tracker.Id, github, db, logs, ct);
                boardStatus = observation.Observation?.Board is not null ? "ReadSucceeded" : observation.Observation?.Status
                    ?? (observation.Error is IStatusCodeHttpResult { StatusCode: 409 } ? "Busy" : "Unavailable");
                columns = observation.Observation?.Board?.Statuses.ToArray() ?? [];
                boardWritable = (await ProjectEndpoints.BoardGrant(projectId, board, db, github, ct))?.CanWriteProjects == true;
            }
            if (tracker != await ProjectTrackerEndpoints.LoadActive(projectId, db, ct)
                || repo != GitHubRepoRef.Parse(await Repository(projectId, db, ct))) return Conflict("Project setup changed. Check it again.");
            return Results.Ok(new WizardSetup(main?.Status ?? "RepositoryRequired", main?.Commit, boardStatus,
                 boardWritable, columns, clock.GetUtcNow()));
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

}
