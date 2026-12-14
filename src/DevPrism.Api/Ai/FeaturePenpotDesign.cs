// Spec: ADR-33, INV-04 and INV-05. Approved Penpot canvas creation and readback anchored to a feature brief.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Creates one reviewed frame, or reconciles a previous attempt using the same operation marker.</summary>
    private static Task<IResult> CreatePenpotDesign(Guid projectId, PenpotCreateInput input, DevPrismDbContext db,
        IConfiguration configuration, RatingCodingPilot pilot, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var proposal = ApprovedDesignBrief(input.Brief?.Title, input.Brief?.Description, input.Brief?.Criteria);
        if (!input.Approved || input.RequestId == Guid.Empty || proposal is null || !ValidCanvas(input.Layout))
            return Invalid("design", "Approve the complete specification and a valid visual draft before writing to Penpot.");
        if (!PenpotCanvas.ValidSession(input.SessionId) || !PenpotCanvas.TryTarget(input.TargetUrl, out var target) || target is null)
            return Invalid("destination", "Use the full local Penpot editor link (file, page and team) and the connected plugin session ID.");
        // Share the delivery gate so demo reset cannot remove an operation while Penpot is saving it.
        if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is active. Try again when it finishes.");
        try
        {
            var actor = db.WorkspaceUserId;
            if (actor is null) return Results.Unauthorized();
            var layout = input.Layout!;
            var approved = JsonSerializer.Serialize(proposal);
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == input.RequestId, ct);
            var existing = row is not null;
            if (row is not null)
            {
                if (row.State is not ("DesignWriteStarted" or "DesignConfirmed") || ReadWizardSnapshot(row).PenpotAttempt is not { } previous
                    || previous.Actor != actor || previous.TargetUrl != target.Url || !SameApproval(row.ApprovedPlan, approved)
                    || JsonSerializer.Serialize(previous.Layout) != JsonSerializer.Serialize(layout))
                    return Conflict("This operation ID belongs to a different review.");
                if (previous.FrameId is Guid frame) return Results.Ok(new PenpotCreated(row.Id, target.FrameUrl(frame), frame));
            }
            else
            {
                // Probe the exact file/page before recording an attempt. A missing plugin or wrong tab can be corrected safely.
                var checkedTarget = await PenpotCanvas.Observe(target, input.SessionId!, input.RequestId, null, null, ct);
                if (checkedTarget.Status != "FrameMissing") return PenpotDesignProblem(checkedTarget.Status);
                var version = await db.Projects.Where(item => item.Id == projectId).Select(item => item.Version).SingleAsync(ct);
                var snapshot = new WizardSnapshot(proposal.Description, "", "", Guid.Empty, "", version, "", [], false, proposal,
                    PenpotAttempt: new(actor.Value, target.Url, layout));
                row = new FeatureDeliveryPlanRecord { ProjectId = projectId, Id = input.RequestId, State = "DesignWriteStarted",
                    Snapshot = JsonSerializer.Serialize(snapshot), ApprovedPlan = approved, UpdatedAt = DatabaseTime(clock) };
                db.FeatureDeliveryPlans.Add(row);
                await db.SaveChangesAsync(ct);
            }

            // Once admitted, finish readback even if the browser navigates away. A replay only reads the existing marker.
            var result = await PenpotCanvas.Observe(target, input.SessionId!, row.Id, null, existing ? null : layout, CancellationToken.None);
            if (result is { Status: "Confirmed", FrameId: { } created } && !existing)
                result = await PenpotCanvas.Observe(target, input.SessionId!, row.Id, created, null, CancellationToken.None);
            if (result is not { Status: "Confirmed", FrameId: { } confirmed })
                return Conflict($"Penpot creation was not confirmed ({result.Status}). Keep the same destination and retry to check for the existing frame. Prism will not create a second frame for this operation.");
            var saved = ReadWizardSnapshot(row);
            row.Snapshot = JsonSerializer.Serialize(saved with { PenpotAttempt = saved.PenpotAttempt! with { FrameId = confirmed } });
            using var saveDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await SaveWizardStage(db, row, "DesignConfirmed", clock, saveDeadline.Token);
            return Results.Ok(new PenpotCreated(row.Id, target.FrameUrl(confirmed), confirmed));
        }
        finally { pilot.Slot.Release(); }
    });

    /// <summary>Reports missing or mismatched plugin sessions without displaying the provider's raw output.</summary>
    private static IResult PenpotDesignProblem(string status) => status switch
    {
        "DifferentTarget" => Conflict("The Penpot plugin session is open on a different file or page. Open the exact destination and reconnect the plugin."),
        "FrameMissing" => Conflict("The confirmed Penpot frame is no longer on this page. Restore it or implement from the specification alone."),
        "UnsupportedLayout" or "UnverifiedResponse" => Conflict("Prism could not verify the frame layout. Use up to 28 text and rectangle layers with solid fills, or implement from the specification alone."),
        "Confirmed" or "FrameIncomplete" => Conflict("A frame for this operation already exists. Check the file before starting a new review."),
        _ => Results.Problem(statusCode: 503, title: $"Penpot MCP could not verify the selected session ({status}). Start the local MCP server and connect the plugin in the destination tab."),
    };

    internal sealed record PenpotCreateInput(Guid RequestId, bool Approved, FeatureSpecification? Brief, CanvasLayout? Layout, string? TargetUrl, string? SessionId);
    internal sealed record PenpotCreated(Guid DesignOperationId, string Url, Guid FrameId);
    internal sealed record PenpotAttempt(Guid Actor, string TargetUrl, CanvasLayout Layout, Guid? FrameId = null, Guid? SavedFeatureId = null);
    internal sealed record ReviewedPenpotContext(string Url, CanvasLayout Layout, DateTimeOffset ObservedAt, long? Revision = null);
}
