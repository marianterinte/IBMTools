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
        MapFeatureSuggestions(project);
        MapProjectSpecs(project);
        MapFeatureVisuals(project);
        project.MapGet("/feature-plans/availability", WizardAvailability).Produces<WizardCapability>().Produces(404).ProducesProblem(503);
        project.MapPost("/feature-plans/runner/podman/start", StartWizardPodman).Produces(204)
            .ProducesProblem(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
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
        project.MapPost("/features/{featureId:guid}/delivery/adjust", QueueWizardRevision).WorkstationOnly().Produces<WizardAccepted>(202)
            .ProducesValidationProblem().Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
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
        DotNetReactBootstrap runner, IbmProfiles profiles, ManagedDeliveryWorkspace workspace, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        var repo = GitHubRepoRef.Parse(project.GitHubRepository);
        var repoConfigured = project is { BackendStack: ".NET", FrontendStack: "React" } && repo is not null;
        var managed = ProjectEndpoints.ManagedSource(project);
        var configured = repoConfigured && HasWizardRunner(project, repo!, runner);
        var diagnostic = configured ? await DiagnoseWizardRunner(runner, managed is not null, ct) : null;
        var runnerStatus = !configured ? "NotConfigured" : diagnostic is null ? "Ready" : "Unavailable";
        var aiStatus = profiles.Find(IbmProfiles.CodingAgents)?.PrepareTest(out _) ?? TestState.KeyRequired;
        var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
        var boardConfigured = tracker is not null && TryWizardBoard(tracker, out _);
        var checks = new WizardPrerequisites(repoConfigured, aiStatus.ToString(), runnerStatus, boardConfigured);
        if (!repoConfigured) return Results.Ok(new WizardCapability(false, "DeliverySettings",
            "Save the .NET and React stack and the GitHub repository in Delivery settings.", runnerStatus, checks));
        if (runnerStatus == "NotConfigured") return Results.Ok(new WizardCapability(false,
            ProjectEndpoints.IsProvisionedRepository(project, repo!) ? "DeliverySetup" : "RunnerProfile",
            managed is not null ? "This project's runner workspace is on the PC that finished setup."
                : "This project has no local coding runner. Complete delivery setup for a Prism-created repository or use Team review.", runnerStatus, checks));
        if (managed is not null && workspace.GrantFor(managed.Repository) is null)
            return Results.Ok(new WizardCapability(false, "RepositoryAuthorization", RepositoryReadMessage("RepositoryAuthorization", true), runnerStatus, checks, diagnostic));
        if (diagnostic is not null)
            return Results.Ok(new WizardCapability(false, "RunnerUnavailable", diagnostic.Message, runnerStatus, checks, diagnostic));
        if (aiStatus != TestState.Ready) return Results.Ok(new WizardCapability(false, "AiSettings",
            "Select OpenCode and save its key and model in AI settings.", runnerStatus, checks));
        return Results.Ok(new WizardCapability(true, Runner: runnerStatus, Prerequisites: checks));
    });

    private static bool HasWizardRunner(ProjectRecord project, string repo, DotNetReactBootstrap runner) =>
        ProjectEndpoints.ManagedSource(project) is null ? runner.IsFeatureConfigured(project.Id, repo) : runner.CanRunManaged(project);

    private static async Task<WizardRunnerDiagnostic?> DiagnoseWizardRunner(DotNetReactBootstrap runner, bool managed, CancellationToken ct)
    {
        var check = await runner.ProbeFeatureRunner(ct, managed, quickConnectionCheck: true);
        switch (check)
        {
            case DotNetReactBootstrap.RunnerCheck.Ready: return null;
            case DotNetReactBootstrap.RunnerCheck.ToolsUnavailable:
                return new("The local runner profile is incomplete. Check the Podman executable and the pinned React image in the workstation configuration.");
            case DotNetReactBootstrap.RunnerCheck.DotNetUnavailable:
                return new("Rootless Podman is reachable, but the .NET runner image did not pass the local checks.");
            case DotNetReactBootstrap.RunnerCheck.ReactUnavailable:
                return new("Rootless Podman is reachable, but the React runner image did not pass the local checks.");
        }

        var machine = runner.FeaturePodmanPath(managed) is { } podman ? await DishRatingPreview.ReadRunnerMachine(podman, ct) : null;
        return machine switch
        {
            "stopped" => new("The local Podman machine is stopped. Start it here to enable the coding runner.", CanStartPodman: true),
            "starting" => new("The Podman machine is starting. Check again once the rootless connection is ready."),
            "running" => new("The Podman machine is running, but its rootless connection is not responding. Check podman-machine-default in Podman Desktop."),
            _ => new("Prism could not determine the Podman machine state or reach its rootless connection. Check podman-machine-default in Podman Desktop, then try again."),
        };
    }

    /// <summary>Starts only the existing runner machine using the server-owned profile for this project.</summary>
    private static Task<IResult> StartWizardPodman(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectId, ct);
        if (project is null) return Results.NotFound();
        if (project is not { BackendStack: ".NET", FrontendStack: "React" } || GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo
            || !HasWizardRunner(project, repo, runner) || runner.FeaturePodmanPath(ProjectEndpoints.ManagedSource(project) is not null) is not { } podman)
            return Conflict("This project does not have a configured local coding runner.");

        var error = await DishRatingPreview.StartRunnerMachine(podman, ct);
        return error is null ? Results.NoContent() : Results.Problem(statusCode: 503, title: error);
    });

    /// <summary>Checks the exact repository and tracker without calling IBM, Figma or writing to GitHub.</summary>
    private static Task<IResult> CheckWizardSetup(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        GitHubRepoReader reader, GitHubAuthorization github, TeamGitHub repositoryReader, DotNetReactBootstrap runner,
        ILoggerFactory logs, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
            var repo = GitHubRepoRef.Parse(project.GitHubRepository);
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            var usesRunner = repo is not null && runner.IsFeatureConfigured(projectId, repo);
            var repository = new TeamGitHub.BranchObservation("RepositoryRequired", null, null);
            if (repo is not null)
            {
                if (ProjectEndpoints.ManagedSource(project) is not null)
                {
                    var main = await runner.ReadManagedMain(project, null, ct);
                    repository = new(main.Status, "main", main.Commit);
                    usesRunner = true;
                }
                else if (usesRunner)
                {
                    var main = await reader.CheckMain(repo, ct);
                    repository = new(main.Status, "main", main.Commit);
                }
                else
                {
                    var provisioned = ProjectEndpoints.IsProvisionedRepository(project, repo);
                    var grant = ProjectEndpoints.ProvisionedRepositoryGrant(project, repo, github);
                    repository = await repositoryReader.ObserveBranch(projectId, repo, project.TeamTargetBranch, ct, grant,
                        grant is not null ? projectId : null);
                    if (provisioned && repository.Status is ("NotFoundOrPrivate" or "AccessDenied"))
                        repository = repository with { Status = "RepositoryAuthorization" };
                }
            }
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
                || !await db.Projects.AnyAsync(row => row.Id == projectId && row.Version == project.Version, ct)) return Conflict("Project setup changed. Check it again.");
            return Results.Ok(new WizardSetup(repository.Status, repository.Commit, boardStatus,
                 boardWritable, columns, clock.GetUtcNow(), repository.Branch, RepositoryReadMessage(repository.Status, usesRunner)));
        });

    /// <summary>Projects the exact inputs consulted and the pinned target; a design link is not AI evidence.</summary>
    private static WizardDraft SavedWizardDraft(FeatureDeliveryPlanRecord row, WizardSnapshot snapshot) => new("proposal", "Review the saved plan.",
        row.Id, snapshot.Repo, snapshot.Base, snapshot.Board, WizardBranch(row.Id, snapshot), snapshot.CanWriteBoard, snapshot.Proposal,
        snapshot.DesignId, row.UpdatedAt.AddMinutes(30), snapshot.Sources, snapshot.Files, snapshot.CheckProfile,
        snapshot.PenpotContext is { } design ? new(design.Url, design.ObservedAt, design.Layout, design.Revision,
            design.Design is { } handoff ? handoff with { Assets = null } : null, design.Design?.Assets?.Length ?? 0) : null,
        snapshot.CodeRulesRevision, snapshot.ReactModules, snapshot.ManagedCodeStandard, snapshot.SpecsRevision);

    /// <summary>Produces a one-shot draft from project context without creating a feature, session or remote artifact.</summary>
    private static Task<IResult> DraftWizardPlan(Guid projectId, WizardInput input, DevPrismDbContext db, IConfiguration configuration,
        GitHubRepoReader reader, IbmProfiles profiles, OpenCodeModelProbe probe, GitHubAuthorization github, DotNetReactBootstrap runner,
        TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.AllowIbm) return Invalid("allowIbm", "Allow sending this request and limited code context to IBM before drafting.");
        var checkProfile = input.CheckProfile ?? DotNetReactBootstrap.StandardChecks;
        if (checkProfile != DotNetReactBootstrap.StandardChecks) return Invalid("checkProfile", "New plans use standard runner checks. Map feature-specific checks in Team review.");
        var text = input.Request?.Trim();
        var answer = input.Answer?.Trim();
        if (text is not { Length: > 0 and <= 2200 } || text.Contains('\0') || answer is { Length: > 500 } || answer?.Contains('\0') == true)
            return Invalid("request", "Enter a request up to 2,200 characters and an optional answer up to 500 characters.");
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        if (project is not { BackendStack: ".NET", FrontendStack: "React" } || GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo)
            return Conflict("Configure a .NET + React delivery repository for this project.");
        var managed = ProjectEndpoints.ManagedSource(project);
        if (!(managed is null ? runner.IsFeatureConfigured(projectId, repo) : runner.CanRunManaged(project))) return RunnerProfileRequired();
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
                        && saved.CodeRulesRevision == project.CodeRulesRevision && await SpecsCurrent(projectId, saved.SpecsRevision, db, ct)
                        ? Results.Ok(SavedWizardDraft(prior, saved)) : Conflict("This draft request ID has already been used. Start a fresh plan.");
                }
            }
            var source = managed is null ? await reader.ReadMain(repo, text, ct) : await runner.ReadManagedMain(project, null, ct);
            if (source is not { Status: "Ready", Commit: { } basis, Excerpts: { } excerpts })
                return MainReadProblem(source.Status);
            var context = await ReadPlanningContext(projectId, db, null, text, ct);
            if (context.Limited) return Results.Problem(statusCode: 422,
                title: "This request matches more local work items or decisions than Prism can safely include. Narrow it to one feature before reviewing the plan.");
            var request = string.IsNullOrWhiteSpace(answer) ? text : $"{text}\n\nUser's answer to the clarification: {answer}";
            var editable = managed is null ? excerpts : excerpts.Where(file => DotNetReactBootstrap.IsManagedFeaturePath(file.Path)).ToArray();
            var reusePaths = managed is null ? [] : ManagedReuseContext.Candidates(request, editable);
            var facts = editable
                .OrderByDescending(file => reusePaths.Contains(file.Path))
                .Select(file => new PlanningFact(reusePaths.Contains(file.Path) ? "reuse-candidate" : "github-source-excerpt", file.Path, null,
                    file.Text[..Math.Min(file.Text.Length, ManagedFeatureSources.IsModule(file.Path) ? 480 : 1600)]));
            var codeRules = ProjectCode.Guidance(project);
            var specs = await CurrentSpecs(db, projectId, ct);
            var id = input.RequestId ?? Guid.NewGuid();
            var response = await probe.DraftFeaturePlan(profile, credential.ModelId, request, [.. context.Facts, .. facts,
                .. codeRules.Select(rule => new PlanningFact("project-coding-preference", "Code settings (within runner scope)", project.CodeRulesRevision, rule)),
                .. SpecsGuidance(specs).Select(rule => new PlanningFact("project-spec", "Approved product contract", specs?.Revision, rule))], ct,
                new(projectId, "Feature planning", Correlation: id), managed: managed is not null);
            if (response is not { State: TestState.Succeeded, Answer: { } result }) return WizardPlanningProblem(response);
            if (result.Proposal is not { } proposal)
                return Results.Ok(new WizardDraft(result.Kind == "question" && !string.IsNullOrWhiteSpace(answer) ? "answer" : result.Kind,
                    result.Kind == "question" && !string.IsNullOrWhiteSpace(answer) ? "Prism still needs more detail. Update the original request and try again." : result.Message));
            var branch = DotNetReactBootstrap.WizardFeatureBranch(id, proposal.Title);
            var snapshot = new WizardSnapshot(text, repo, basis, boardUrl.Length > 0 ? tracker!.Version : Guid.Empty, boardUrl, project.Version, credential.ModelId,
                context.Sources, github.Token?.CanWriteProjects == true, proposal, input.DesignId, Branch: branch,
                Files: editable.Select(file => file.Path).ToArray(),
                Clarification: answer, CheckProfile: checkProfile, CodeRulesRevision: project.CodeRulesRevision, CodeRules: codeRules,
                ManagedWorkspace: managed?.Workspace, ReactModules: managed is not null, ManagedCodeStandard: managed is not null, SpecsRevision: specs?.Revision);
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

    private static IResult RunnerProfileRequired() => Results.Problem(statusCode: 409,
        title: "Local implementation requires a coding runner configured for this project and repository. Use Team review to attach a PR from your IDE.",
        extensions: new Dictionary<string, object?> { ["code"] = "RunnerProfile" });

    private static IResult MainReadProblem(string status) => Results.Problem(statusCode: 409, title: RepositoryReadMessage(status, usesRunner: true),
        extensions: new Dictionary<string, object?> { ["code"] = status });

    private static string RepositoryReadMessage(string status, bool usesRunner) => status switch
    {
        "Ready" => usesRunner ? "Runner source verified." : "GitHub confirmed the branch and commit. Local implementation still requires a configured runner.",
        "RepositoryRequired" => "Set the repository in Delivery settings.",
        "RepositoryAuthorization" => "Prism could not read this private repository. Authorize repository access separately from the board.",
        "NotFoundOrPrivate" => "GitHub did not expose this repository. Check the repo name and access for the account used by Prism.",
        "AccessDenied" => "GitHub denied repository access. Check the connected account's repository permissions.",
        "AccessRequired" => "Git could not access this repository. Sign in with the workstation Git credential helper; GitHub Projects writing does not grant Git access.",
        "MainMissing" => "The local runner reads main, but this repository has no main branch.",
        "BranchMissing" => "GitHub did not find the selected branch. Verify the branch name and push its first commit.",
        "EmptyRepository" => "The repository has no readable commit. Push its initial source files.",
        "NoReadableFiles" => "The branch exists, but no build source was found. A README-only repository is not a runnable application.",
        "UnsupportedBase" => "Main no longer matches this project's supported .NET + React starter profile.",
        "GitRequired" => "Git is not available to the workstation runner.",
        "RateLimited" => "GitHub rate-limited this repository check. Try again later.",
        "Busy" or "TimedOut" => "The repository read did not finish. Try again shortly.",
        _ => $"The repository could not be verified ({status}). Check the repository, credentials and network before retrying.",
    };

}
