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
        visual.MapPost("/reference", AttachVisualReference).Produces<VisualFrame>().ProducesValidationProblem().Produces(404).ProducesProblem(409);
        visual.MapPost("/preview", SaveVisualPreview).WorkstationOnly().Produces(204).ProducesValidationProblem().Produces(404).ProducesProblem(409);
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
            var snapshot = await ReadVisualSnapshot(item, db, ct);
            var attempt = snapshot?.VisualAttempt;
            var confirmed = attempt?.FeatureId == featureId && attempt.Result is not null ? attempt : null;
            var deliveryRow = await db.FeatureDeliveryPlans.AsNoTracking()
                .SingleOrDefaultAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, ct);
            var deliverySnapshot = deliveryRow is null ? null : ReadWizardSnapshot(deliveryRow);
            var preview = snapshot?.DesignPreview ?? deliverySnapshot?.DesignPreview;
            var reference = snapshot?.BriefFeatureId == featureId && snapshot.BriefDesign is { } link
                && TryBriefDesign(link.Provider, link.ScopeKey, out var selection) ? new VisualFrame(selection.Provider, selection.SourceUrl) : null;
            return Results.Ok(new FeatureVisual(item.Version, item.LifecycleRevision ?? 0, item.DesignOperationId, confirmed?.Result,
                confirmed?.Layout ?? preview, reference, ImplementationPenpotFrame(snapshot, deliverySnapshot, item.DesignOperationId)?.Url,
                confirmed is not null ? snapshot?.DesignPreview : null));
        });

    /// <summary>Saves a local preview without replacing a confirmed frame or changing the delivery.</summary>
    private static Task<IResult> SaveVisualPreview(Guid projectId, Guid featureId, VisualPreviewInput input, DevPrismDbContext db,
        IConfiguration config, IbmProfiles profiles, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
        {
            IbmProfiles.ProbeCredential? credential = null;
            profiles.Find(IbmProfiles.CodingAgents)?.PrepareTest(out credential);
            if (!ValidCanvas(input.Layout, credential?.ApiKey)) return Invalid("design", "Review a valid visual draft without credentials before saving.");
            var item = await VisualFeature(projectId, featureId, db, ct);
            if (item is null) return Results.NotFound();
            if (!MatchesVisualRevision(item, input.Version, input.LifecycleRevision, input.PreviousOperation)) return VisualChanged();

            var prior = await ReadVisualSnapshot(item, db, ct);
            var operation = Guid.NewGuid();
            var proposal = new PlanningProposal(item.Kind, item.Name, item.Description, [], [], []);
            var snapshot = new WizardSnapshot(item.Description, "", "", Guid.Empty, "", 0, "", [], false, proposal,
                BriefFeatureId: featureId, BriefDesign: prior?.BriefDesign, VisualAttempt: prior?.VisualAttempt,
                DesignPreview: input.Layout, VisualPreviewBaseOperation: prior?.VisualPreviewBaseOperation ?? item.DesignOperationId);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await SetVisualOperation(item, operation, db, ct) != 1) return VisualChanged();
            db.FeatureDeliveryPlans.Add(new() { Id = operation, ProjectId = projectId, State = "VisualPreview",
                Snapshot = JsonSerializer.Serialize(snapshot), UpdatedAt = DatabaseTime(clock) });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });

    /// <summary>Attaches one local reference to the current feature revision without calling either design provider.</summary>
    private static Task<IResult> AttachVisualReference(Guid projectId, Guid featureId, VisualReferenceInput input, DevPrismDbContext db,
        IConfiguration config, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
        {
            var item = await VisualFeature(projectId, featureId, db, ct);
            if (item is null) return Results.NotFound();
            if (!MatchesVisualRevision(item, input.Version, input.LifecycleRevision, input.PreviousOperation)) return VisualChanged();
            SourceSelection? selection;
            if (input.SelectionId is Guid selectionId && input.Provider is null && input.Url is null)
            {
                var row = await SourceSelectionEndpoints.SavedSelections(db, projectId).AsNoTracking().SingleOrDefaultAsync(source => source.Id == selectionId, ct);
                if (row is null || !TryBriefDesign(row.Provider, row.ScopeKey, out selection)) return Results.NotFound();
            }
            else if (input.SelectionId is not null || input.Provider is not (SourceSelection.Figma or SourceSelection.Penpot)
                || !SourceSelection.TryParse(input.Provider, input.Url, out selection))
                return Invalid("design", "Select a saved design or enter a valid Figma or local Penpot file link.");

            var operation = Guid.NewGuid();
            var prior = await ReadVisualSnapshot(item, db, ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await SetVisualOperation(item, operation, db, ct) != 1) return VisualChanged();
            var proposal = new PlanningProposal(item.Kind, item.Name, item.Description, [], [], []);
            var snapshot = new WizardSnapshot(item.Description, "", "", Guid.Empty, "", 0, "", [], false, proposal,
                BriefFeatureId: featureId, BriefDesign: new(selection.Provider, selection.ScopeKey), VisualAttempt: prior?.VisualAttempt,
                DesignPreview: prior?.DesignPreview);
            db.FeatureDeliveryPlans.Add(new() { Id = operation, ProjectId = projectId, State = "VisualReference",
                Snapshot = JsonSerializer.Serialize(snapshot), UpdatedAt = DatabaseTime(clock) });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new VisualFrame(selection.Provider, selection.SourceUrl));
        });

    /// <summary>Uses the saved description and criteria as context; optional notes affect only the mockup.</summary>
    private static Task<IResult> GenerateFeatureVisual(Guid projectId, Guid featureId, VisualDraftInput input, DevPrismDbContext db,
        IConfiguration config, IbmProfiles profiles, OpenCodeModelProbe model, GitHubRepoReader repos,
        DotNetReactBootstrap runner, GitHubAuthorization github, PenpotLocalSession penpot, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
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
            if (Sensitive(proposal?.Description ?? "", credential.ApiKey)) return Invalid("design", "Remove credentials from the feature description.");
            var request = new { title = item.Name, description = proposal?.Description ?? item.Description, criteria = proposal?.AcceptanceCriteria ?? [], notes };
            var context = await ReadFeatureDesignContext(projectId, $"{request.title}\n{request.description}\n{notes}", db, repos, runner, github, credential.ApiKey, ct, featureId);
            if (context is null) return VisualChanged();
            PenpotCanvas.LibraryObservation? library = null;
            if (input.Provider == SourceSelection.Penpot && input.PenpotUrl is not null)
            {
                library = await ReadDesignLibrary(projectId, input.PenpotUrl, db, penpot, credential.ApiKey, ct);
                if (library.Status != "Ready") return PenpotDesignProblem(library.Status);
            }
            if (await VisualFeature(projectId, featureId, db, ct) is not { } latest
                || !MatchesVisualRevision(latest, input.Version, input.LifecycleRevision, input.PreviousOperation)) return VisualChanged();
            var prompt = JsonSerializer.Serialize(new { request, context, penpotLibrary = library }, DesignPromptJson);
            var result = await model.GenerateFeatureDesign(credential, prompt, visual: true, ct,
                new(projectId, "Visual design", Feature: featureId, Actor: db.WorkspaceUserId), context.Pattern, library);
            return result is { State: TestState.Succeeded, Layout: { } layout } ? Results.Ok(layout) : DesignDraftProblem(result, true);
        });

    /// <summary>Resolves the precise drawing destination without creating a frame.</summary>
    private static Task<IResult> CheckVisualDestination(Guid projectId, Guid featureId, VisualTargetInput input, DevPrismDbContext db,
        IConfiguration config, PenpotLocalSession penpot, McpSessionState sessions, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
        {
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            if (input.Provider == SourceSelection.Penpot)
            {
                var hasSelection = !string.IsNullOrWhiteSpace(input.Url);
                if (hasSelection && !SourceSelection.TryPenpotLink(input.Url, out _, out _, out _))
                    return Invalid("destination", "Select a local Penpot file link.");
                if (input.Direct)
                {
                    var saved = await ProjectEndpoints.DirectPenpotTarget(projectId, input.Url, db, penpot.Token, ct);
                    if (saved.Status is not ("DifferentTarget" or "NoPenpotDesignFile"))
                        return Results.Ok(new VisualDestination(saved.Status, saved.Target?.Url, Name: saved.PageName, FileName: saved.FileName, Direct: true));
                }
                var found = await DiscoverProjectPenpot(projectId, db, penpot, ct);
                if (hasSelection && found.Status == "Ready"
                    && SourceSelection.TryPenpotLink(input.Url, out var expectedFile, out var expectedPage, out _)
                    && (!SourceSelection.TryPenpotLink(found.Url, out var actualFile, out var actualPage, out _)
                        || expectedFile != actualFile || expectedPage is Guid page && page != actualPage))
                    return Results.Ok(new VisualDestination("DifferentTarget"));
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
            if (input.Direct && (input.Provider != SourceSelection.Penpot || !PenpotLocal.SupportsDirectCanvas(input.Layout!)))
                return PenpotDesignProblem("PenpotLibraryRequiresEditor");
            PenpotCanvas.Target? penpotTarget = null;
            string? figmaKey = null;
            if (input.Provider == SourceSelection.Penpot && PenpotCanvas.TryTarget(input.Url, out penpotTarget) && penpotTarget is not null) { }
            else if (input.Provider == SourceSelection.Figma && FigmaCanvas.FileKey(input.Url) is { } key && FigmaCanvas.ValidNode(input.PageId)
                && FigmaCanvas.LinkedNode(input.Url!) == input.PageId && input.Layout!.Layers.All(layer => layer.AssetId is null && layer.ColorToken is null)) figmaKey = key;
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
                var pat = penpot.Token;
                PenpotLocal.DirectCanvas? directTarget = null;
                var receipt = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == input.Operation, ct);
                var attempt = new FeatureVisualAttempt(featureId, actor, input.Provider!, destination, input.PageId, input.Layout!,
                    input.Version, input.LifecycleRevision, input.PreviousOperation, Direct: input.Direct);
                var replay = receipt is not null;
                if (receipt is not null)
                {
                    if (receipt.State is not ("VisualWriteStarted" or "VisualConfirmed") || ReadWizardSnapshot(receipt).VisualAttempt is not { } saved
                         || JsonSerializer.Serialize(saved with { Result = null, CanvasOperation = null }) != JsonSerializer.Serialize(attempt))
                        return Conflict("This operation belongs to a different visual review.");
                    if (saved.Result is { } result) return Results.Ok(result);
                }
                if (!MatchesVisualRevision(item, input.Version, input.LifecycleRevision, input.PreviousOperation)) return VisualChanged();
                if (input.Direct)
                {
                    directTarget = await ProjectEndpoints.DirectPenpotTarget(projectId, destination, db, pat, ct);
                    if (directTarget is not { Status: "Ready", Target: { } actual }) return PenpotDesignProblem(directTarget.Status);
                    if (actual != penpotTarget || pat != penpot.Token) return PenpotDesignProblem("DifferentTarget");
                }
                if (!replay)
                {
                    if (penpotTarget is not null && directTarget is null)
                    {
                        var active = await DiscoverProjectPenpot(projectId, db, penpot, ct);
                        if (active.Status != "Ready") return PenpotDesignProblem(active.Status);
                        if (active.Url != destination) return PenpotDesignProblem("DifferentTarget");
                        var existingFrame = await PenpotCanvas.Observe(penpotTarget, input.Operation, null, null, ct);
                        if (existingFrame.Status != "FrameMissing") return VisualProviderProblem(existingFrame.Status);
                    }
                    else if (figmaKey is not null)
                    {
                        var active = await ObserveFigma(projectId, figmaKey!, input.PageId, input.Operation, null, db, sessions, ct);
                        if (active.Status != "FrameMissing") return VisualProviderProblem(active.Status);
                    }
                    var latest = await VisualFeature(projectId, featureId, db, ct);
                    if (latest is null || !MatchesVisualRevision(latest, input.Version, input.LifecycleRevision, input.PreviousOperation))
                        return VisualChanged();
                    var spec = new PlanningProposal(item.Kind, item.Name, item.Description, [], [], []);
                    var previousDesign = await ReadVisualSnapshot(item, db, ct);
                    var snapshot = new WizardSnapshot(item.Description, "", "", Guid.Empty, "", 0, "", [], false, spec,
                        BriefFeatureId: featureId, BriefDesign: previousDesign?.BriefDesign, VisualAttempt: attempt);
                    receipt = new() { Id = input.Operation, ProjectId = projectId, State = "VisualWriteStarted",
                        Snapshot = JsonSerializer.Serialize(snapshot), UpdatedAt = DatabaseTime(clock) };
                    db.FeatureDeliveryPlans.Add(receipt);
                    await db.SaveChangesAsync(ct);
                }

                VisualFrame frame;
                if (penpotTarget is not null)
                {
                    var title = Sensitive(item.Name, credential?.ApiKey) ? null : item.Name;
                    var result = directTarget is null
                        ? await PenpotCanvas.Observe(penpotTarget, input.Operation, null, replay ? null : input.Layout, CancellationToken.None, title)
                        : await PenpotLocal.SaveDirectFrame(directTarget, input.Operation, input.Layout!, title, pat!, replay, CancellationToken.None);
                    if (directTarget is null && result is { Status: "Confirmed", FrameId: { } created } && !replay)
                        result = await PenpotCanvas.Observe(penpotTarget, input.Operation, created, null, CancellationToken.None);
                    if (result.Status is "LibraryChanged" or "NotAccessible" or "SignInRequired") return PenpotDesignProblem(result.Status);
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
                var attached = await SetVisualOperation(item, input.Operation, db, token);
                if (attached != 1) return Conflict("The frame was created, but the feature changed. Review the current feature before attaching a new design.");
                receipt!.Snapshot = JsonSerializer.Serialize(ReadWizardSnapshot(receipt) with { VisualAttempt = attempt with { Result = frame, CanvasOperation = input.Operation } });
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

    /// <summary>Reads the latest saved visual state independently of the delivery plan.</summary>
    private static async Task<WizardSnapshot?> ReadVisualSnapshot(FeatureRecord item, DevPrismDbContext db, CancellationToken ct)
    {
        if (item.DesignOperationId is not Guid operation) return null;
        var receipt = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == item.ProjectId && row.Id == operation
            && (row.State == "VisualConfirmed" || row.State == "VisualReference" || row.State == "VisualPreview"), ct);
        if (receipt is null) return null;
        var snapshot = ReadWizardSnapshot(receipt);
        // Old confirmed operations stored the marker in the receipt ID, not in the visual attempt.
        return receipt.State == "VisualConfirmed" && snapshot.VisualAttempt is { CanvasOperation: null } attempt
            ? snapshot with { VisualAttempt = attempt with { CanvasOperation = receipt.Id } } : snapshot;
    }

    private static bool MatchesVisualRevision(FeatureRecord item, long version, long lifecycle, Guid? previous) =>
        item.ArchivedAt is null && item.DoneAt is null && item.Version == version && (item.LifecycleRevision ?? 0) == lifecycle
        && item.DesignOperationId == previous;

    private static Task<int> SetVisualOperation(FeatureRecord item, Guid operation, DevPrismDbContext db, CancellationToken ct) =>
        db.Features.Where(row => row.ProjectId == item.ProjectId && row.Id == item.Id && row.Version == item.Version
            && (row.LifecycleRevision ?? 0) == (item.LifecycleRevision ?? 0) && row.DoneAt == null && row.ArchivedAt == null
            && row.DesignOperationId == item.DesignOperationId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.DesignOperationId, operation), ct);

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

    internal sealed record VisualDraftInput(bool AllowIbm, string? Provider, string? Notes, long Version, long LifecycleRevision, Guid? PreviousOperation, string? PenpotUrl = null);
    internal sealed record VisualTargetInput(string? Provider, string? Url, bool Direct = false);
    internal sealed record VisualDestination(string Status, string? Url = null, string? PageId = null, string? Name = null, string? FileName = null, bool Direct = false);
    internal sealed record VisualCreateInput(Guid Operation, bool Approved, string? Provider, string? Url, string? PageId, CanvasLayout? Layout,
        long Version, long LifecycleRevision, Guid? PreviousOperation, bool Direct = false);
    internal sealed record VisualFrame(string Provider, string Url);
    internal sealed record FeatureVisual(long Version, long LifecycleRevision, Guid? Operation, VisualFrame? Frame, CanvasLayout? Layout, VisualFrame? Reference = null,
        string? ImplementationPenpotUrl = null, CanvasLayout? SavedPreview = null);
    internal sealed record VisualPreviewInput(long Version, long LifecycleRevision, Guid? PreviousOperation, CanvasLayout? Layout);
    internal sealed record VisualReferenceInput(long Version, long LifecycleRevision, Guid? PreviousOperation, Guid? SelectionId, string? Provider, string? Url);
    internal sealed record FeatureVisualAttempt(Guid FeatureId, Guid Actor, string Provider, string Url, string? PageId, CanvasLayout Layout,
        long Version, long LifecycleRevision, Guid? PreviousOperation, VisualFrame? Result = null, Guid? CanvasOperation = null, bool Direct = false);
}
