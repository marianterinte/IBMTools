// Spec: 09_CHAT_AND_ACTIONS and feature-delivery-poc/03. Versioned feature planning and explicit delivery approvals.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    internal static readonly string[] WizardImplementationStates = ["Implementing", "PreparingTask", "StartingTask", "WritingCode", "FixingChecks", "TestingApi", "TestingWeb", "SavingCommit"];
    internal static readonly string[] WizardPublicationStates = ["Publishing", "PushingBranch", "ConfirmingIssue", "OpeningPullRequest", "SyncingBoard"];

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
        project.MapGet("/feature-plans/availability", WizardAvailability).Produces<WizardCapability>().Produces(404).ProducesProblem(503);
        project.MapPost("/feature-plans", DraftWizardPlan).Produces<WizardDraft>().ProducesValidationProblem().Produces(404)
            .ProducesProblem(409).ProducesProblem(422).ProducesProblem(429).ProducesProblem(502).ProducesProblem(503).ProducesProblem(504);
        project.MapPost("/features/{featureId:guid}/implementation-plan", DraftFromBrief).Produces<WizardDraft>()
            .Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/feature-plans/{planId:guid}/execute", QueueWizardPlan).Produces<WizardAccepted>(202)
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapGet("/features/{featureId:guid}/delivery", ReadWizardDelivery).Produces<WizardDelivery>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/resume", ResumeWizardDelivery).Produces<WizardAccepted>(202)
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/design/read", ReadWizardDesign).Produces<WizardDesign>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/issue/read", ReadWizardIssue).Produces<DotNetReactBootstrap.IssueObservation>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/pull/read", ReadWizardPull).Produces<DotNetReactBootstrap.PullObservation>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/open-pulls/read", ReadOpenWizardPulls).Produces<DotNetReactBootstrap.OpenPulls>().Produces(404).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/board/read", ReadWizardBoard).Produces<WizardBoardObservation>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/review", ReviewWizardChanges).Produces<WizardDelivery>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/publish", PublishWizardDelivery).Produces<WizardDelivery>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/features/{featureId:guid}/delivery/merge", MergeWizardDelivery).Produces<WizardDelivery>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Explains the saved prerequisites without contacting GitHub, IBM, or Figma.</summary>
    private static Task<IResult> WizardAvailability(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, IbmProfiles profiles, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        if (project is not { BackendStack: ".NET", FrontendStack: "React" } || GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo)
            return Results.Ok(new WizardCapability(false, "DeliverySettings", "Save the .NET and React stack and the GitHub repository in Delivery settings."));
        var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
        if (tracker is null || !TryWizardBoard(tracker, out _))
            return Results.Ok(new WizardCapability(false, "TrackerSettings", "Select an active GitHub Projects board in Tracker settings."));
        if (!runner.IsFeatureConfigured(projectId, repo))
            return Results.Ok(new WizardCapability(false, "RunnerNotConfigured", "The local DishRating delivery runner is not configured for this project's repository. A saved board or repository URL does not configure the runner."));
        if (profiles.Find(IbmProfiles.CodingAgents)?.PrepareTest(out _) != TestState.Ready)
            return Results.Ok(new WizardCapability(false, "AiSettings", "Select OpenCode and save its key and model in AI settings."));
        if (!await runner.IsFeatureRunnerReady(ct))
            return Results.Ok(new WizardCapability(false, "RunnerUnavailable", DotNetReactBootstrap.StartRunner));
        return Results.Ok(new WizardCapability(true));
    });

    /// <summary>Produces a one-shot draft from project context without creating a feature, session or remote artifact.</summary>
    private static Task<IResult> DraftWizardPlan(Guid projectId, WizardInput input, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, GitHubRepoReader reader, IbmProfiles profiles, OpenCodeModelProbe probe, GitHubAuthorization github,
        TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.AllowIbm) return Invalid("allowIbm", "Allow sending this request and limited code context to IBM before drafting.");
        var text = input.Request?.Trim();
        var answer = input.Answer?.Trim();
        if (text is not { Length: > 0 and <= 2200 } || text.Contains('\0') || answer is { Length: > 500 } || answer?.Contains('\0') == true)
            return Invalid("request", "Enter a request up to 2,200 characters and an optional answer up to 500 characters.");
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        if (project is not { BackendStack: ".NET", FrontendStack: "React" } || GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo
            || !runner.IsFeatureConfigured(projectId, repo)) return Conflict("The DishRating .NET + React runner is not available for this project.");
        var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
        if (tracker is null || !TryWizardBoard(tracker, out var board)) return Conflict("Choose an active GitHub Projects board before drafting.");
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
            var source = await reader.ReadMain(repo, text, ct);
            if (source is not { Status: "Ready", Commit: { } basis, Excerpts: { } excerpts })
                return Conflict($"GitHub main could not be read ({source.Status}). Try Review plan again.");
            var context = await ReadPlanningContext(projectId, db, null, text, ct);
            var request = string.IsNullOrWhiteSpace(answer) ? text : $"{text}\n\nUser's answer to the clarification: {answer}";
            var facts = excerpts.Select(file => new PlanningFact("github-source-excerpt", file.Path, null, file.Text));
            var response = await probe.DraftFeaturePlan(profile, credential.ModelId, request, [.. context.Facts, .. facts], ct);
            if (response is not { State: TestState.Succeeded, Answer: { } result }) return PlanningProblem(response.State);
            if (result.Proposal is not { } proposal)
                return Results.Ok(new WizardDraft(result.Kind == "question" && !string.IsNullOrWhiteSpace(answer) ? "answer" : result.Kind,
                    result.Kind == "question" && !string.IsNullOrWhiteSpace(answer) ? "Prism still needs more detail. Update the original request and try again." : result.Message));
            var id = Guid.NewGuid();
            var branch = DotNetReactBootstrap.WizardFeatureBranch(id, proposal.Title);
            var snapshot = new WizardSnapshot(text, repo, basis, tracker.Version, board.Url, project.Version, credential.ModelId,
                context.Sources, github.Token?.CanWriteProjects == true, proposal, input.DesignId, TrackDuringExecution: true, Branch: branch);
            db.FeatureDeliveryPlans.Add(new() { Id = id, ProjectId = projectId, Snapshot = JsonSerializer.Serialize(snapshot), State = "Draft", UpdatedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new WizardDraft("proposal", result.Message, id, repo, basis, board.Url, branch, snapshot.CanWriteBoard, proposal));
        }
        catch (ContextLimitException) { return Results.Problem(statusCode: 422, title: "Too many approved decisions matched this feature. Narrow the request."); }
        finally { DraftSlot.Release(); }
    });

    /// <summary>Saves one exact edited plan and durably schedules isolated implementation.</summary>
    private static Task<IResult> QueueWizardPlan(Guid projectId, Guid planId, WizardExecute input, DevPrismDbContext db,
        IConfiguration configuration, GitHubRepoReader reader, DotNetReactBootstrap runner, IbmProfiles profiles, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || input.Proposal is null) return Invalid("approved", "Review and approve the plan before executing.");
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Id == planId, ct);
            if (row is null) return Results.NotFound();
            var approved = JsonSerializer.Serialize(input.Proposal);
            if (row.FeatureId is { } existing) return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, existing) : Conflict("A different version of this plan already ran.");
            var target = ReadWizardSnapshot(row);
            if (row.State == "Adopted" && target.BriefFeatureId is { } adopted)
                return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, adopted) : Conflict("A different version of this plan already ran.");
            if (row.State != "Draft") return Conflict("This proposal cannot be executed here.");
            if (clock.GetUtcNow() - row.UpdatedAt > TimeSpan.FromMinutes(30)) return Conflict("This plan expired. Use Review plan to refresh it.");
            var profile = profiles.Find(IbmProfiles.CodingAgents);
            if (profile is null) return Conflict("The IBM model is no longer available.");
            profile.PrepareTest(out var credential);
            if (credential is null || credential.ModelId != target.Model) return Conflict("The IBM profile changed. Refresh the plan.");
            if (!ValidProposal(input.Proposal, credential.ApiKey)) return Invalid("proposal", "Check the title, description and acceptance criteria for missing or invalid text.");
            if (WizardPlanStructureChanged(input.Proposal, target.Proposal)) return Invalid("proposal", "Only the reviewed title, description, criteria and assumptions may be edited.");
            if (target.BriefFeatureId is not null && approved != JsonSerializer.Serialize(target.Proposal))
                return Conflict("Implementation must use the accepted brief linked to the existing issue.");
            if (!await runner.IsFeatureRunnerReady(ct)) return Results.Problem(statusCode: 503, title: DotNetReactBootstrap.StartRunner);
            var main = await reader.CheckMain(target.Repo, ct);
            if (main.Status != "Ready") return Conflict($"GitHub main could not be verified ({main.Status}).");
            if (main.Commit != target.Base) return Conflict(DotNetReactBootstrap.MainMoved);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Re-read under the project lock so simultaneous submissions cannot both insert a feature.
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
                return Results.NotFound();
            await db.Entry(row).ReloadAsync(ct);
            if (db.Entry(row).State == EntityState.Detached) return Results.NotFound();
            if (row.FeatureId is { } concurrent) return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, concurrent) : Conflict("A different version of this plan already ran.");
            if (row.State == "Adopted" && target.BriefFeatureId is { } accepted)
                return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, accepted) : Conflict("A different version of this plan already ran.");
            if (!await WizardTargetCurrent(projectId, target, db, ct)) return Conflict("Project context changed. Refresh the plan and review again.");
            if (target.BriefFeatureId is { } briefId)
            {
                var brief = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == briefId, ct);
                if (brief is not { State: "BriefPublished" } || WizardView(brief).Publication?.IssueUrl is null)
                    return Conflict("This brief already has a delivery or its issue is no longer confirmed.");
                brief.Snapshot = row.Snapshot;
                brief.ApprovedPlan = approved;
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
    private static Task<IResult> ResumeWizardDelivery(Guid projectId, Guid featureId, WizardResume input, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, GitHubRepoReader reader, IbmProfiles profiles, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved || !GitHubRepoReader.ValidCommit(input.Base)) return Invalid("approved", "Confirm the approved base before resuming.");
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        if (row is null) return Results.NotFound();
        var target = ReadWizardSnapshot(row);
        if (target.Base != input.Base || !await WizardTargetCurrent(projectId, target, db, ct))
            return Conflict("The approved context changed. Review a fresh plan.");
        if (row.State == "Queued" || WizardImplementationStates.Contains(row.State)) return AcceptedWizard(projectId, featureId);
        if (row.State != "Interrupted" && !CanRetryWizard(WizardView(row))) return Conflict("This implementation needs a fresh plan or a verified result.");
        if (!await runner.IsFeatureRunnerReady(ct)) return Results.Problem(statusCode: 503, title: DotNetReactBootstrap.StartRunner);
        if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile || profile.PrepareTest(out var credential) != TestState.Ready
            || credential?.ModelId != target.Model) return Conflict("The saved OpenCode model changed. Review a fresh plan.");
        var main = await reader.CheckMain(target.Repo, ct);
        if (main.Status != "Ready") return Conflict($"GitHub main could not be verified ({main.Status}). Try again.");
        if (main.Commit != target.Base) return Conflict(DotNetReactBootstrap.MainMoved);
        var count = await db.FeatureDeliveryPlans.Where(item => item.ProjectId == projectId && item.Id == row.Id && item.State == row.State)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, "Queued").SetProperty(item => item.UpdatedAt, clock.GetUtcNow()), ct);
        return count == 1 ? AcceptedWizard(projectId, featureId) : Conflict("The delivery state changed. Refresh before continuing.");
    });

    private static bool CanRetryWizard(WizardDelivery view) => view.State == "Blocked" && view.Evidence?.Run.Status is
        "RunnerUnavailable" or "BaseUnavailable" or "RunnerFailed" or "NoImplementation" or "ChecksFailed";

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

    /// <summary>Reads the saved frame on demand; metadata is neither cached in delivery nor sent to IBM.</summary>
    private static Task<IResult> ReadWizardDesign(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        McpSessionState sessions, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        if (row is null || ReadWizardSnapshot(row).DesignId is not { } id) return Results.NotFound();
        if (await LoadWizardFrame(projectId, id, db, ct) is not { } source) return Results.NotFound();
        WizardDesign Result(string status, string[]? layers = null, byte[]? png = null, string? imageStatus = null) =>
            new(status, source.SourceUrl, clock.GetUtcNow(), layers, png, imageStatus);
        if (!sessions.Operation.Wait(0)) return McpOperations.Busy();
        try
        {
            var profile = await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct);
            if (!profile.Enabled || profile.Endpoint is null || sessions.Token(profile) is not { } token) return Results.Ok(Result("SignInRequired"));
            var result = await McpRemote.Check(profile, token, source, ct, figmaMetadata: true);
            var image = result.Layers is { Length: > 0 }
                ? await McpRemote.Check(profile, token, source, ct, figmaScreenshot: true) : null;
            if (profile != await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct)) return McpProfiles.Conflict();
            if (await LoadWizardFrame(projectId, id, db, ct) is null) return Results.NotFound();
            if (image?.Status is "SignInRequired" or "AccessDenied")
            {
                sessions.Set(profile, image.Status, null);
                return Results.Ok(Result(image.Status));
            }
            sessions.Set(profile, result.Status, result.Status is "SignInRequired" or "AccessDenied" ? null : token);
            return Results.Ok(Result(result.SourceStatus ?? result.Status, result.Layers, image?.Png, image?.SourceStatus ?? image?.Status));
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
                var review = await model.ReadFeatureReview(profile, expectedModel: null, diff,
                    string.Join('\n', view.Proposal.AcceptanceCriteria), checks, ct);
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
            var view = WizardView(row);
            if (view.Evidence is not { Run: { Status: "Passed", Branch: { } branch, Commit: { } head }, Diff: { } diff }
                || view.Base != input.Base || head != input.Head) return Conflict("The approved diff no longer matches the tested artifact.");
            if (row.State == "Published" && view.BoardStatus == "Done" && !input.SyncBoard) return Results.Ok(view);
            if (row.State is not ("ReadyToPublish" or "PublishPartial" or "PublishUnknown" or "Published")) return Conflict("There is no publishable result for this feature.");
            var target = ReadWizardSnapshot(row);
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            if (tracker is null || tracker.Version != target.TrackerVersion || !TryWizardBoard(tracker, out var board)
                || !await WizardTargetCurrent(projectId, target, db, ct)) return Conflict("The delivery target or approved context changed.");
            if (input.SyncBoard && (view.Publication?.PullRequest is not { } recorded || view.Publication.IssueUrl is null
                || recorded.Head != head || (await runner.ReadDeliveredPull(projectId, target.Repo, branch, recorded.Number, ct)).Pull is not { } currentPull
                || currentPull.Head != head || currentPull.State is not ("open" or "merged")))
                return Conflict("The linked pull request is no longer open or merged at the tested commit.");
            if (await runner.ReadFeatureDiff(projectId, target.Repo, target.Base, head, ct) != diff) return Conflict("The original tested diff could not be verified.");
            row.State = "Publishing";
            row.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            started = true;
            // The persisted checkpoint survives browser disconnect. The existing broker verifies refs and reconciles prior writes.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var token = deadline.Token;
            DotNetReactBootstrap.DeliveryResult result;
            if (input.SyncBoard)
            {
                await SaveWizardStage(db, row, "SyncingBoard", clock, token);
                var previous = view.Publication!;
                var update = await runner.PrepareFeatureTask(projectId, target.Repo, featureId, view.Proposal, board, github.Token,
                    "Done", token, expectedIssue: previous.IssueUrl);
                result = update with { BranchUrl = previous.BranchUrl, PullRequest = previous.PullRequest };
            }
            else
                result = await runner.Deliver(projectId, row.Id, new(target.Repo, target.Base), branch, head, board,
                    github.Token, token, view.Proposal, featureId, approvedBranch: WizardBranch(row.Id, target), setFeatureTodo: false,
                    progress: (stage, cancel) => SaveWizardStage(db, row, stage, clock, cancel), expectedIssue: view.Publication?.IssueUrl);
            result = result with { BranchUrl = result.BranchUrl ?? view.Publication?.BranchUrl, IssueUrl = result.IssueUrl ?? view.Publication?.IssueUrl,
                PullRequest = result.PullRequest ?? view.Publication?.PullRequest, BoardUrl = result.BoardUrl ?? view.Publication?.BoardUrl };
            var observedStatus = view.BoardStatus;
            // Keep provider receipts even if the follow-up read is interrupted. The mutation response alone is not the final board observation.
            row.Publication = JsonSerializer.Serialize(new WizardPublication(result, observedStatus));
            if (result.PullRequest is not null && result.Status != "MainMoved") await SaveWizardStage(db, row, "SyncingBoard", clock, token);
            if (result.IssueUrl is { } issue)
            {
                async Task<GitHubProjectsRemote.Card?> ReadCard()
                {
                    var observed = await GitHubProjectsEndpoints.ObserveSelection(projectId, tracker.Id, github, db, logs, token);
                    return observed.Observation?.Board?.Items.FirstOrDefault(item => !item.DetailsUnavailable
                        && string.Equals(item.Url, issue, StringComparison.OrdinalIgnoreCase));
                }

                // A PR-open workflow can move the card after our mutation. Verify the live projection and repair once
                // only if it actually reports the automatic In Progress state for this confirmed PR.
                if (result.PullRequest is not null && !input.SyncBoard && result.Status != "MainMoved")
                    await Task.Delay(TimeSpan.FromSeconds(2), token);
                var card = await ReadCard();
                if (!input.SyncBoard && result.Status != "MainMoved" && card?.Status == "In Progress" && result.PullRequest is not null
                    && github.Token is { CanWriteProjects: true } grant
                    && await WizardTargetCurrent(projectId, target, db, token))
                {
                    var synchronized = await runner.PrepareFeatureTask(projectId, target.Repo, featureId, view.Proposal, board,
                        grant, "Done", token, expectedIssue: issue);
                    if (synchronized.BoardColumn == "Done") card = await ReadCard();
                }
                if (card is not null) observedStatus = card.Status ?? "No status";
                else if (result.PullRequest is not null) observedStatus = null;
                if (card is not null) result = result with { BoardUrl = board.Url };
                if (result.PullRequest is not null && result.Status != "MainMoved")
                    result = result with { BoardColumn = observedStatus, Message = observedStatus == "Done"
                        ? "The pull request is confirmed and the issue is in Done."
                         : result.Status is "BoardUnconfirmed" or "BoardPermissionRequired"
                             ? $"The pull request is confirmed. {result.Message}"
                             : "The pull request is confirmed. The board still does not show Done. Retry board synchronization for the same issue." };
            }
            row.Publication = JsonSerializer.Serialize(new WizardPublication(result, observedStatus));
            row.State = result.Status switch
            {
                "MainMoved" => "NeedsNewPlan",
                "DeliveryUnconfirmed" or "PushUnconfirmed" or "IssueUnconfirmed" => "PublishUnknown",
                _ when result is { PullRequest: not null, IssueUrl: not null, BoardUrl: not null } && observedStatus == "Done" => "Published",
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
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, "PublishUnknown").SetProperty(item => item.UpdatedAt, clock.GetUtcNow()), recover.Token);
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
        && (await ProjectTrackerEndpoints.LoadActive(projectId, db, ct))?.Version == target.TrackerVersion
        && (target.DesignId is not { } design || await LoadWizardFrame(projectId, design, db, ct) is not null)
        && await PlanningSourcesCurrent(projectId, target.Sources, db, ct);

    private static IResult AcceptedWizard(Guid projectId, Guid featureId) =>
        Results.Accepted($"/api/v1/projects/{projectId:D}/features/{featureId:D}/delivery", new WizardAccepted(featureId));

    internal static WizardSnapshot ReadWizardSnapshot(FeatureDeliveryPlanRecord row) => JsonSerializer.Deserialize<WizardSnapshot>(row.Snapshot)!;

    /// <summary>Older approved plans keep their original branch name for retries and publication.</summary>
    internal static string WizardBranch(Guid id, WizardSnapshot snapshot) => snapshot.Branch ?? DotNetReactBootstrap.FeatureBranch(id, "Feature");

    private static WizardDelivery WizardView(FeatureDeliveryPlanRecord row)
    {
        var target = ReadWizardSnapshot(row);
        var publication = row.Publication is null ? null : JsonSerializer.Deserialize<WizardPublication>(row.Publication);
        return new(row.State, target.Repo, target.Base, target.Board, target.Request, JsonSerializer.Deserialize<PlanningProposal>(row.ApprovedPlan!)!,
            row.Evidence is null ? null : JsonSerializer.Deserialize<WizardEvidence>(row.Evidence), publication?.Result, publication?.BoardStatus, row.UpdatedAt, target.DesignId is not null, row.FeatureId);
    }

    internal sealed record WizardCapability(bool Enabled, string? Blocker = null, string? Reason = null);
    internal sealed record WizardInput(string? Request, bool AllowIbm, string? Answer = null, Guid? DesignId = null);
    internal sealed record WizardExecute(bool Approved, PlanningProposal? Proposal);
    internal sealed record WizardResume(bool Approved, string? Base);
    internal sealed record WizardPublish(bool Approved, string? Base, string? Head, bool SyncBoard = false);
    internal sealed record WizardMerge(bool Approved, int Number, string? Base, string? Head);
    internal sealed record WizardDraft(string Kind, string Message, Guid? PlanId = null, string? Repository = null, string? Base = null,
        string? Board = null, string? Branch = null, bool CanWriteBoard = false, PlanningProposal? Proposal = null);
    internal sealed record WizardAccepted(Guid FeatureId);
    internal sealed record WizardSnapshot(string Request, string Repo, string Base, Guid TrackerVersion, string Board, long ProjectVersion,
        string Model, PlanningSource[] Sources, bool CanWriteBoard, PlanningProposal Proposal, Guid? DesignId = null, bool TrackDuringExecution = false,
        Guid? BriefFeatureId = null, string? Branch = null);
    internal sealed record WizardEvidence(DotNetReactBootstrap.Result Run, string? Diff = null, FeatureReview? Review = null);
    internal sealed record WizardPublication(DotNetReactBootstrap.DeliveryResult Result, string? BoardStatus);
    internal sealed record WizardDelivery(string State, string Repository, string Base, string Board, string Request, PlanningProposal Proposal,
        WizardEvidence? Evidence, DotNetReactBootstrap.DeliveryResult? Publication, string? BoardStatus, DateTimeOffset UpdatedAt, bool HasDesign, Guid? FeatureId = null);
    internal sealed record WizardDesign(string Status, string Url, DateTimeOffset ObservedAt, string[]? Layers, byte[]? Png, string? ImageStatus);
    internal sealed record WizardBoardObservation(string Status, string Url, DateTimeOffset ObservedAt, string? Column = null);
}
