// Spec: ADR-40. Add visual iterations to an existing feature without changing its delivery plan.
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
    private static void MapFeatureVisuals(RouteGroupBuilder project)
    {
        var visual = project.MapGroup("/features/{featureId:guid}/visual-design");
        visual.MapGet("", ReadFeatureVisual).Produces<FeatureVisual>().Produces(404);
        visual.MapPost("/generate", GenerateFeatureVisual).WorkstationOnly().Produces<CanvasLayout>().ProducesValidationProblem().ProducesProblem(409);
        visual.MapPost("/destination", CheckVisualDestination).WorkstationOnly().Produces<VisualDestination>().ProducesValidationProblem().ProducesProblem(409);
        visual.MapPost("/create", CreateFeatureVisual).WorkstationOnly().Produces<VisualFrame>().ProducesValidationProblem().ProducesProblem(409);
    }

    /// <summary>Reads the current visual iteration independently of any saved or approved delivery.</summary>
    private static Task<IResult> ReadFeatureVisual(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration config, CancellationToken ct) =>
        InProject(projectId, db, config, ct, async () =>
        {
            var item = await VisualFeature(projectId, featureId, db, ct);
            if (item is null) return Results.NotFound();
            var receipt = item.DesignOperationId is Guid operation ? await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(row =>
                row.ProjectId == projectId && row.Id == operation && row.State == "VisualConfirmed", ct) : null;
            var attempt = receipt is null ? null : ReadWizardSnapshot(receipt).VisualAttempt;
            var confirmed = attempt?.FeatureId == featureId && attempt.Result is not null ? attempt : null;
            return Results.Ok(new FeatureVisual(item.Version, item.LifecycleRevision ?? 0, item.DesignOperationId, confirmed?.Result, confirmed?.Layout));
        });

    /// <summary>Uses the saved description and criteria as context; optional notes affect only the mockup.</summary>
    private static Task<IResult> GenerateFeatureVisual(Guid projectId, Guid featureId, VisualDraftInput input, DevPrismDbContext db,
        IConfiguration config, IbmProfiles profiles, OpenCodeModelProbe model, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
        {
            if (!input.AllowIbm || input.Provider is not (SourceSelection.Penpot or SourceSelection.Figma))
                return Invalid("design", "Choose a design provider and approve sending this feature specification to IBM.");
            var item = await VisualFeature(projectId, featureId, db, ct);
            if (item is null) return Results.NotFound();
            if (!MatchesVisualRevision(item, input.Version, input.LifecycleRevision, input.PreviousOperation)) return VisualChanged();
            if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return PlanningProblem(TestState.KeyRequired);
            var readiness = profile.PrepareTest(out var credential);
            if (credential is null) return PlanningProblem(readiness);
            var approved = await db.FeatureDeliveryPlans.AsNoTracking().Where(row => row.ProjectId == projectId && row.FeatureId == featureId)
                .Select(row => row.ApprovedPlan).SingleOrDefaultAsync(ct);
            var proposal = approved is null ? null : JsonSerializer.Deserialize<PlanningProposal>(approved);
            var notes = input.Notes?.ReplaceLineEndings("\n").Trim() ?? "";
            if (notes.Length > 1000 || notes.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\t'))
                || new[] { item.Name, item.Description, notes }.Concat(proposal?.AcceptanceCriteria ?? []).Any(value => Sensitive(value, credential.ApiKey)))
                return Invalid("notes", "Use up to 1,000 characters of design notes and remove any credentials from the feature or notes.");
            var prompt = JsonSerializer.Serialize(new { title = item.Name, description = proposal?.Description ?? item.Description,
                criteria = proposal?.AcceptanceCriteria ?? [], notes });
            if (Sensitive(proposal?.Description ?? "", credential.ApiKey)) return Invalid("design", "Remove credentials from the feature description.");
            var result = await model.GenerateFeatureDesign(credential, prompt, visual: true, ct,
                new(projectId, "Visual design", Feature: featureId, Actor: db.WorkspaceUserId));
            return result is { State: TestState.Succeeded, Layout: { } layout } ? Results.Ok(layout) : DesignDraftProblem(result, true);
        });

    /// <summary>Resolves the precise drawing destination without creating a frame.</summary>
    private static Task<IResult> CheckVisualDestination(Guid projectId, Guid featureId, VisualTargetInput input, DevPrismDbContext db,
        IConfiguration config, PenpotLocalSession penpot, McpSessionState sessions, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
        {
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            if (input.Provider == SourceSelection.Penpot)
            {
                var found = await DiscoverProjectPenpot(projectId, db, penpot, ct);
                return Results.Ok(new VisualDestination(found.Status, found.Url, Name: found.PageName, FileName: found.FileName));
            }
            if (input.Provider != SourceSelection.Figma || FigmaCanvas.FileKey(input.Url) is not { } key)
                return Invalid("destination", "Paste an editable Figma Design file URL.");
            if (!sessions.Operation.Wait(0)) return McpOperations.Busy();
            try
            {
                var found = await ObserveFigma(projectId, key, null, Guid.Empty, null, db, sessions, ct, FigmaCanvas.LinkedNode(input.Url!));
                var url = found.PageId is { } page ? FigmaUrl(key, page) : null;
                return Results.Ok(new VisualDestination(found.Status, url, found.PageId, found.PageName));
            }
            finally { sessions.Operation.Release(); }
        });

    /// <summary>Persists the reviewed request before egress. A repeated operation may read back, but cannot create a second frame.</summary>
    private static Task<IResult> CreateFeatureVisual(Guid projectId, Guid featureId, VisualCreateInput input, DevPrismDbContext db,
        IConfiguration config, RatingCodingPilot pilot, PenpotLocalSession penpot, McpSessionState sessions, IbmProfiles profiles, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, config, ct, async () =>
        {
            IbmProfiles.ProbeCredential? credential = null;
            profiles.Find(IbmProfiles.CodingAgents)?.PrepareTest(out credential);
            if (!input.Approved || input.Operation == Guid.Empty || !ValidCanvas(input.Layout, credential?.ApiKey))
                return Invalid("design", "Approve a valid visual draft without credentials first.");
            PenpotCanvas.Target? penpotTarget = null;
            string? figmaKey = null;
            if (input.Provider == SourceSelection.Penpot && PenpotCanvas.TryTarget(input.Url, out penpotTarget) && penpotTarget is not null) { }
            else if (input.Provider == SourceSelection.Figma && FigmaCanvas.FileKey(input.Url) is { } key && FigmaCanvas.ValidNode(input.PageId)
                && FigmaCanvas.LinkedNode(input.Url!) == input.PageId) figmaKey = key;
            else return Invalid("destination", "Check and approve an exact destination before creating the frame.");
            if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is active. Try again when it finishes.");
            var figmaLocked = false;
            try
            {
                if (figmaKey is not null && !(figmaLocked = sessions.Operation.Wait(0))) return McpOperations.Busy();
                if (db.WorkspaceUserId is not Guid actor) return Results.Unauthorized();
                var item = await VisualFeature(projectId, featureId, db, ct);
                if (item is null) return Results.NotFound();
                var destination = penpotTarget?.Url ?? FigmaUrl(figmaKey!, input.PageId!);
                var receipt = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == input.Operation, ct);
                var attempt = new FeatureVisualAttempt(featureId, actor, input.Provider!, destination, input.PageId, input.Layout!,
                    input.Version, input.LifecycleRevision, input.PreviousOperation);
                var replay = receipt is not null;
                if (receipt is not null)
                {
                    if (receipt.State is not ("VisualWriteStarted" or "VisualConfirmed") || ReadWizardSnapshot(receipt).VisualAttempt is not { } saved
                        || JsonSerializer.Serialize(saved with { Result = null }) != JsonSerializer.Serialize(attempt))
                        return Conflict("This operation belongs to a different visual review.");
                    if (saved.Result is { } result) return Results.Ok(result);
                }
                if (!MatchesVisualRevision(item, input.Version, input.LifecycleRevision, input.PreviousOperation)) return VisualChanged();
                if (!replay)
                {
                    if (penpotTarget is not null)
                    {
                        var active = await DiscoverProjectPenpot(projectId, db, penpot, ct);
                        if (active.Status != "Ready") return PenpotDesignProblem(active.Status);
                        if (active.Url != destination) return PenpotDesignProblem("DifferentTarget");
                        var prior = await PenpotCanvas.Observe(penpotTarget, input.Operation, null, null, ct);
                        if (prior.Status != "FrameMissing") return VisualProviderProblem(prior.Status);
                    }
                    else
                    {
                        var active = await ObserveFigma(projectId, figmaKey!, input.PageId, input.Operation, null, db, sessions, ct);
                        if (active.Status != "FrameMissing") return VisualProviderProblem(active.Status);
                    }
                    var latest = await VisualFeature(projectId, featureId, db, ct);
                    if (latest is null || !MatchesVisualRevision(latest, input.Version, input.LifecycleRevision, input.PreviousOperation))
                        return VisualChanged();
                    var spec = new PlanningProposal(item.Kind, item.Name, item.Description, [], [], []);
                    var snapshot = new WizardSnapshot(item.Description, "", "", Guid.Empty, "", 0, "", [], false, spec, VisualAttempt: attempt);
                    receipt = new() { Id = input.Operation, ProjectId = projectId, State = "VisualWriteStarted",
                        Snapshot = JsonSerializer.Serialize(snapshot), UpdatedAt = DatabaseTime(clock) };
                    db.FeatureDeliveryPlans.Add(receipt);
                    await db.SaveChangesAsync(ct);
                }

                VisualFrame frame;
                if (penpotTarget is not null)
                {
                    var result = await PenpotCanvas.Observe(penpotTarget, input.Operation, null, replay ? null : input.Layout, CancellationToken.None);
                    if (result is { Status: "Confirmed", FrameId: { } created } && !replay)
                        result = await PenpotCanvas.Observe(penpotTarget, input.Operation, created, null, CancellationToken.None);
                    if (result is not { Status: "Confirmed", FrameId: { } id }) return VisualProviderProblem(result.Status);
                    frame = new(input.Provider!, penpotTarget.FrameUrl(id));
                }
                else
                {
                    var result = await ObserveFigma(projectId, figmaKey!, input.PageId, input.Operation, replay ? null : input.Layout, db, sessions, CancellationToken.None);
                    if (result is not { Status: "Confirmed", FrameId: { } id }) return VisualProviderProblem(result.Status);
                    frame = new(input.Provider!, FigmaUrl(figmaKey!, id));
                }
                using var save = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var token = save.Token;
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                var attached = await db.Features.Where(row => row.ProjectId == projectId && row.Id == featureId && row.Version == input.Version
                    && (row.LifecycleRevision ?? 0) == input.LifecycleRevision && row.DoneAt == null && row.ArchivedAt == null
                    && row.DesignOperationId == input.PreviousOperation).ExecuteUpdateAsync(update =>
                        update.SetProperty(row => row.DesignOperationId, input.Operation), token);
                if (attached != 1) return Conflict("The frame was created, but the feature changed. Review the current feature before attaching a new design.");
                receipt!.Snapshot = JsonSerializer.Serialize(ReadWizardSnapshot(receipt) with { VisualAttempt = attempt with { Result = frame } });
                await SaveWizardStage(db, receipt, "VisualConfirmed", clock, token);
                await transaction.CommitAsync(token);
                return Results.Ok(frame);
            }
            finally
            {
                if (figmaLocked) sessions.Operation.Release();
                pilot.Slot.Release();
            }
        });

    private static async Task<FigmaCanvas.Observation> ObserveFigma(Guid projectId, string key, string? page, Guid operation, CanvasLayout? layout,
        DevPrismDbContext db, McpSessionState sessions, CancellationToken ct, string? selectedNode = null)
    {
        var profile = await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct);
        if (!profile.Enabled || sessions.Token(profile) is not { } token) return new("SignInRequired");
        if (sessions.FigmaCooldown() is not null) return new("RateLimited");
        var result = await FigmaCanvas.Observe(key, page, operation, layout, token, ct, selectedNode);
        if (result.Status == "RateLimited") sessions.PauseFigma(result.RetryAfterSeconds);
        return result;
    }

    private static Task<FeatureRecord?> VisualFeature(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct) =>
        db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == featureId, ct);

    private static bool MatchesVisualRevision(FeatureRecord item, long version, long lifecycle, Guid? previous) =>
        item.ArchivedAt is null && item.DoneAt is null && item.Version == version && (item.LifecycleRevision ?? 0) == lifecycle
        && item.DesignOperationId == previous;

    private static string FigmaUrl(string key, string node) => $"https://www.figma.com/design/{key}?node-id={node.Replace(':', '-')}";

    private static IResult VisualChanged() => Conflict("The feature or its design changed. Refresh before generating or creating a new frame.");

    private static IResult VisualProviderProblem(string status) => Conflict(status switch
    {
        "SignInRequired" => "Connect Figma Remote MCP in Connectivity. A REST token or Desktop MCP connection does not grant canvas access.",
        "WriteToolUnavailable" => "The connected Figma session does not offer canvas writing. Check your plan and Remote MCP client access.",
        "AccessDenied" => "Figma rejected access to this file. Verify that the connected account can edit it.",
        "RateLimited" => "Figma limited the request. Wait before checking the destination again.",
        "PluginNotConnected" or "EditorRequired" => "Open the target page in Penpot and connect the Penpot MCP plugin there.",
        "DifferentTarget" or "MultipleSessions" => "Connect only the editor at the reviewed destination before checking the frame again.",
        _ => $"The canvas result was not confirmed ({status}). Check the destination; rechecking the same request will not create a duplicate.",
    });

    internal sealed record VisualDraftInput(bool AllowIbm, string? Provider, string? Notes, long Version, long LifecycleRevision, Guid? PreviousOperation);
    internal sealed record VisualTargetInput(string? Provider, string? Url);
    internal sealed record VisualDestination(string Status, string? Url = null, string? PageId = null, string? Name = null, string? FileName = null);
    internal sealed record VisualCreateInput(Guid Operation, bool Approved, string? Provider, string? Url, string? PageId, CanvasLayout? Layout,
        long Version, long LifecycleRevision, Guid? PreviousOperation);
    internal sealed record VisualFrame(string Provider, string Url);
    internal sealed record FeatureVisual(long Version, long LifecycleRevision, Guid? Operation, VisualFrame? Frame, CanvasLayout? Layout);
    internal sealed record FeatureVisualAttempt(Guid FeatureId, Guid Actor, string Provider, string Url, string? PageId, CanvasLayout Layout,
        long Version, long LifecycleRevision, Guid? PreviousOperation, VisualFrame? Result = null);
}
