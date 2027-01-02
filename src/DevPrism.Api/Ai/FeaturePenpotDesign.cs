// Spec: ADR-33, INV-04 and INV-05. Approved Penpot canvas creation and readback anchored to a feature brief.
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
    /// <summary>Shows the destination for review without editing Penpot or calling IBM.</summary>
    private static Task<IResult> DiscoverPenpotDestination(Guid projectId, string? fileUrl, bool? direct, DevPrismDbContext db, IConfiguration configuration,
        PenpotLocalSession penpot, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
        {
            if (direct == true)
            {
                var saved = await ProjectEndpoints.DirectPenpotTarget(projectId, fileUrl, db, penpot.Token, ct);
                if (saved.Status != "NoPenpotDesignFile") return Results.Ok(new PenpotCanvas.Destination(saved.Status,
                    saved.Target?.Url, saved.FileName, saved.PageName, Direct: true));
            }
            var found = await DiscoverProjectPenpot(projectId, db, penpot, ct);
            if (fileUrl is not null && found.Status == "Ready" &&
                (!SourceSelection.TryPenpotLink(fileUrl, out var expected, out _, out _)
                    || !SourceSelection.TryPenpotLink(found.Url, out var actual, out _, out _) || actual != expected))
                return Results.Ok(new PenpotCanvas.Destination("DifferentTarget"));
            return Results.Ok(found);
        });

    private static async Task<PenpotCanvas.Destination> DiscoverProjectPenpot(Guid projectId, DevPrismDbContext db, PenpotLocalSession penpot, CancellationToken ct)
    {
        var destination = await PenpotCanvas.Discover(penpot, ct);
        return destination.Status == "Ready" && PenpotCanvas.TryTarget(destination.Url, out var target) && target is not null
            && !await ProjectEndpoints.AllowsPenpotTarget(projectId, target, db, penpot, ct) ? new("OutsideDesignSpace") : destination;
    }

    private static async Task<PenpotCanvas.LibraryObservation> ReadDesignLibrary(Guid projectId, string url, DevPrismDbContext db,
        PenpotLocalSession penpot, string key, CancellationToken ct)
    {
        var destination = await DiscoverProjectPenpot(projectId, db, penpot, ct);
        if (destination.Status != "Ready") return new(destination.Status);
        if (!PenpotCanvas.TryTarget(url, out var target) || target is null || target.Url != destination.Url) return new("DifferentTarget");
        return await PenpotCanvas.ReadLibrary(target, key, ct);
    }

    /// <summary>Creates one reviewed frame, or reconciles a previous attempt using the same operation marker.</summary>
    private static Task<IResult> CreatePenpotDesign(Guid projectId, PenpotCreateInput input, DevPrismDbContext db,
        IConfiguration configuration, RatingCodingPilot pilot, PenpotLocalSession penpot, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var proposal = ApprovedDesignBrief(input.Brief?.Title, input.Brief?.Description, input.Brief?.Criteria);
        if (!input.Approved || input.RequestId == Guid.Empty || proposal is null || !ValidCanvas(input.Layout))
            return Invalid("design", "Approve the complete specification and a valid visual draft before writing to Penpot.");
        if (input.Direct && !PenpotLocal.SupportsDirectCanvas(input.Layout!)) return PenpotDesignProblem("PenpotLibraryRequiresEditor");
        if (!PenpotCanvas.TryTarget(input.TargetUrl, out var target) || target is null)
            return Invalid("destination", "Detect and review the connected Penpot destination first.");
        // Share the delivery gate so demo reset cannot remove an operation while Penpot is saving it.
        if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is active. Try again when it finishes.");
        try
        {
            var actor = db.WorkspaceUserId;
            if (actor is null) return Results.Unauthorized();
            var layout = input.Layout!;
            var pat = penpot.Token;
            PenpotLocal.DirectCanvas? directTarget = null;
            var approved = JsonSerializer.Serialize(proposal);
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == input.RequestId, ct);
            var existing = row is not null;
            if (row is not null)
            {
                if (row.State is not ("DesignWriteStarted" or "DesignConfirmed") || ReadWizardSnapshot(row).PenpotAttempt is not { } previous
                    || previous.Actor != actor || previous.TargetUrl != target.Url || previous.Direct != input.Direct || previous.RevisionFeatureId != input.FeatureId
                    || previous.RevisionAt != input.ExpectedRevision || !SameApproval(row.ApprovedPlan, approved)
                    || JsonSerializer.Serialize(previous.Layout) != JsonSerializer.Serialize(layout))
                    return Conflict("This operation ID belongs to a different review.");
                if (previous.FrameId is Guid frame) return Results.Ok(new PenpotCreated(row.Id, target.FrameUrl(frame), frame));
            }
            if (input.Direct)
            {
                directTarget = await ProjectEndpoints.DirectPenpotTarget(projectId, target.Url, db, pat, ct);
                if (directTarget is not { Status: "Ready", Target: { } actual }) return PenpotDesignProblem(directTarget.Status);
                if (actual != target || pat != penpot.Token) return PenpotDesignProblem("DifferentTarget");
            }
            if (!existing)
            {
                // Recheck the displayed destination before recording a write attempt.
                if (input.SelectionId is not null) return Conflict("Choose the destination through the Penpot MCP plugin, then start a new review.");
                if (input.FeatureId is Guid featureId)
                {
                    var brief = input.AttachSuggestionDesign ? await OpenUnpublishedDesignBrief(projectId, featureId, db, ct)
                        : await EditableDesignBrief(projectId, featureId, input.ExpectedRevision, db, ct);
                    if (brief is null || input.AttachSuggestionDesign && (brief.UpdatedAt != input.ExpectedRevision
                        || !SameApproval(brief.ApprovedPlan, approved) || ReadWizardSnapshot(brief) is not { BriefDesign: null, DesignPreview: null }
                        || !await IsSuggestionBrief(projectId, featureId, db, ct)))
                        return Conflict("The brief changed or delivery has begun. Open the current feature before creating another frame.");
                }
                else if (input.AttachSuggestionDesign) return Invalid("design", "Select the saved suggestion brief before creating its frame.");
                if (!input.Direct)
                {
                    var destination = await DiscoverProjectPenpot(projectId, db, penpot, ct);
                    if (destination.Status != "Ready") return PenpotDesignProblem(destination.Status);
                    if (destination.Url != target.Url) return PenpotDesignProblem("DifferentTarget");
                    var checkedTarget = await PenpotCanvas.Observe(target, input.RequestId, null, null, ct);
                    if (checkedTarget.Status != "FrameMissing") return PenpotDesignProblem(checkedTarget.Status);
                }
                var version = await db.Projects.Where(item => item.Id == projectId).Select(item => item.Version).SingleAsync(ct);
                var snapshot = new WizardSnapshot(proposal.Description, "", "", Guid.Empty, "", version, "", [], false, proposal,
                    PenpotAttempt: new(actor.Value, target.Url, layout, Direct: input.Direct, RevisionFeatureId: input.FeatureId, RevisionAt: input.ExpectedRevision));
                row = new FeatureDeliveryPlanRecord { ProjectId = projectId, Id = input.RequestId, State = "DesignWriteStarted",
                    Snapshot = JsonSerializer.Serialize(snapshot), ApprovedPlan = approved, UpdatedAt = DatabaseTime(clock) };
                db.FeatureDeliveryPlans.Add(row);
                await db.SaveChangesAsync(ct);
            }

            // Once admitted, finish readback even if the browser navigates away. A replay only reads the existing marker.
            var result = directTarget is null
                ? await PenpotCanvas.Observe(target, row!.Id, null, existing ? null : layout, CancellationToken.None, proposal.Title)
                : await PenpotLocal.SaveDirectFrame(directTarget, row!.Id, layout, proposal.Title, pat!, existing, CancellationToken.None);
            if (directTarget is null && result is { Status: "Confirmed", FrameId: { } created } && !existing)
                result = await PenpotCanvas.Observe(target, row!.Id, created, null, CancellationToken.None);
            if (result.Status == "LibraryChanged") return PenpotDesignProblem(result.Status);
            if (result.Status is "SignInRequired" or "NotAccessible") return PenpotDesignProblem(result.Status);
            if (result is not { Status: "Confirmed", FrameId: { } confirmed })
                return Conflict($"Penpot creation was not confirmed ({result.Status}). Keep the same destination and retry to check for the existing frame. Prism will not create a second frame for this operation.");
            var saved = ReadWizardSnapshot(row!);
            row.Snapshot = JsonSerializer.Serialize(saved with { PenpotAttempt = saved.PenpotAttempt! with { FrameId = confirmed, ConfirmedLayout = result.Layout } });
            using var saveDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await SaveWizardStage(db, row, "DesignConfirmed", clock, saveDeadline.Token);
            return Results.Ok(new PenpotCreated(row.Id, target.FrameUrl(confirmed), confirmed));
        }
        finally { pilot.Slot.Release(); }
    });

    /// <summary>Reports missing or mismatched plugin sessions without displaying the provider's raw output.</summary>
    private static IResult PenpotDesignProblem(string status) => status switch
    {
        "DifferentTarget" => Conflict("The connected Penpot page does not match the reviewed destination. Open the linked page, connect the plugin there and try again."),
        "OutsideDesignSpace" => Conflict("Open a file in this Prism project's Penpot design space and connect the plugin there."),
        "PluginNotConnected" or "EditorRequired" => Conflict("Open the target page in Penpot and connect the Penpot MCP plugin there."),
        "MultipleSessions" => Conflict("More than one Penpot MCP session is connected. Leave only the target tab connected and retry."),
        "ConnectPenpotAccount" => Conflict("Connect the local Penpot account in Connectivity to resolve the editor link."),
        "SignInRequired" => Conflict("Penpot no longer accepts the saved token. Check the Penpot account in Connectivity."),
        "NotAccessible" or "PenpotEditRequired" => Conflict("The saved Penpot account cannot edit the design file. Check its permissions in Penpot."),
        "NoPenpotDesignFile" => Conflict("Choose or prepare the project's design file in Connectivity → Penpot."),
        "PenpotLibraryRequiresEditor" => Conflict("This preview uses linked Penpot components, images or tokens. Connect the editor to preserve them, or regenerate for direct saving."),
        "TeamUnverified" => Conflict("Prism could not verify the Penpot team for the connected file. Check the account's access in Connectivity."),
        "FrameMissing" => Conflict("The linked Penpot frame was not found on this page. Check its link or implement from the specification alone."),
        "UnsupportedLayout" or "UnverifiedResponse" => Conflict("Prism could not verify the frame data through Penpot MCP. Check the editor or choose the specification alone."),
        "SensitiveDesign" => Invalid("design", "The Penpot frame contains sensitive content. Remove it before including the design."),
        "LibraryChanged" => Conflict("A Penpot asset or token changed. Regenerate the preview against the reviewed destination before creating the frame."),
        "Confirmed" or "FrameIncomplete" => Conflict("A frame for this operation already exists. Check the file before starting a new review."),
        _ => Results.Problem(statusCode: 503, title: $"Penpot MCP could not verify the selected session ({status}). Start the local MCP server and connect the plugin in the destination tab."),
    };

    internal sealed record PenpotCreateInput(Guid RequestId, bool Approved, FeatureSpecification? Brief, CanvasLayout? Layout, string? TargetUrl,
        Guid? SelectionId = null, Guid? FeatureId = null, DateTimeOffset? ExpectedRevision = null, bool Direct = false, bool AttachSuggestionDesign = false);
    internal sealed record PenpotCreated(Guid DesignOperationId, string Url, Guid FrameId);
    internal sealed record PenpotAttempt(Guid Actor, string TargetUrl, CanvasLayout Layout, Guid? FrameId = null, Guid? SavedFeatureId = null,
        bool Direct = false, Guid? RevisionFeatureId = null, DateTimeOffset? RevisionAt = null, CanvasLayout? ConfirmedLayout = null);
    internal sealed record ReviewedPenpotContext(string Url, CanvasLayout? Layout, DateTimeOffset ObservedAt, long? Revision = null,
        PenpotCanvas.DesignData? Design = null, Guid? VisualOperation = null);

    /// <summary>Uses the most recent exact Penpot choice, falling back to a prior iteration or brief.</summary>
    private static (string Url, Guid Frame, Guid? Marker)? ImplementationPenpotFrame(WizardSnapshot? visual, WizardSnapshot? brief, Guid? operation)
    {
        var attempt = visual?.VisualAttempt;
        (string Url, Guid Frame, Guid? Marker)? iteration = attempt is { Provider: SourceSelection.Penpot, Result.Url: var url }
            && SourceSelection.TryPenpotBoard(url, out var frame) ? (url, frame, attempt.Direct ? null : attempt.CanvasOperation) : null;
        var reference = ReadLink(visual?.BriefDesign);
        // Saving a local preview does not change which confirmed link takes precedence.
        var linkOperation = visual?.VisualPreviewBaseOperation ?? operation;
        return attempt?.CanvasOperation == linkOperation ? iteration ?? reference ?? ReadLink(brief?.BriefDesign)
            : reference ?? iteration ?? ReadLink(brief?.BriefDesign);

        static (string Url, Guid Frame, Guid? Marker)? ReadLink(BriefDesignReference? link)
        {
            if (link is not { Provider: SourceSelection.Penpot } || !TryBriefDesign(link.Provider, link.ScopeKey, out var source)) return null;
            if (link.FrameId is Guid saved && SourceSelection.TryPenpotLink(source.SourceUrl, out _, out var page, out _) && page is not null
                && !SourceSelection.TryPenpotBoard(source.SourceUrl, out _))
                return ($"{source.SourceUrl}&board-id={saved:D}", saved, link.Direct ? null : link.OperationId);
            return SourceSelection.TryPenpotBoard(source.SourceUrl, out var attached) ? (source.SourceUrl, attached, null) : null;
        }
    }
}
