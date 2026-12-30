// Spec: docs/workspace.md. Local lifecycle and approved tracker updates without changing delivery receipts.
namespace DevPrism.Api.Features;

using DevPrism.Api.Ai;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class FeatureEndpoints
{
    /// <summary>Updates one reviewed work item while preserving its evidence and its Done state across archive and restore.</summary>
    private static async Task<IResult> ChangeLifecycle(Guid projectId, Guid featureId, LifecycleRequest input,
        DevPrismDbContext db, RatingCodingPilot pilot, TimeProvider clock, IConfiguration configuration, CancellationToken ct)
    {
        if (!input.Confirmed || input.Version < 1 || input.LifecycleRevision is null or < 0
            || input.Action is not ("archive" or "restore" or "done" or "reopen"))
            return Invalid("action", "Confirm the work item revision and a supported lifecycle action.");
        if (!DatabaseConfigured(configuration)) return Unavailable();
        var closing = input.Action is "archive" or "done";
        if (closing && !pilot.Slot.Wait(0)) return LifecycleConflict("A delivery operation is running. Try again when it finishes.");
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Wizard approval and reset take the project lock first; closing also shares the delivery slot.
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_]
                || !await OwnsProject(db, projectId, ct)) return Results.NotFound();
            var item = await db.Features.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == featureId, ct);
            if (item is null) return Results.NotFound();
            if (item.Version != input.Version || (item.LifecycleRevision ?? 0) != input.LifecycleRevision)
                return LifecycleConflict("This work item changed. Refresh and try again.");
            var implementation = FeatureDeliveryRecords.WizardImplementationStates;
            var publication = FeatureDeliveryRecords.WizardPublicationStates;
            if (closing && await db.FeatureDeliveryPlans.AnyAsync(row => row.ProjectId == projectId && row.FeatureId == featureId
                && (row.State == "Queued" || implementation.Contains(row.State) || publication.Contains(row.State)), ct))
                return LifecycleConflict("Wait for this feature's queued or running delivery to finish before changing its status.");
            switch (input.Action)
            {
                case "archive" when item.ArchivedAt is null: item.ArchivedAt = clock.GetUtcNow(); break;
                case "restore" when item.ArchivedAt is not null: item.ArchivedAt = null; break;
                case "done" when item.ArchivedAt is null && item.DoneAt is null: item.DoneAt = clock.GetUtcNow(); break;
                case "reopen" when item.ArchivedAt is null && item.DoneAt is not null: item.DoneAt = null; break;
                default: return LifecycleConflict("This action is not available for the current status. Refresh the work item.");
            }
            // Archiving and restoring must not invalidate the version of the specification used in a tested plan.
            item.LifecycleRevision = (item.LifecycleRevision ?? 0) + 1;
            if (input.Action is "done" or "reopen" or "restore") await FeatureTrackerSync.Queue(item, db, clock, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(ToSummary(item));
        }
        catch (DbUpdateConcurrencyException) { return LifecycleConflict("This work item changed. Refresh and try again."); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException })
        { return Unavailable(); }
        finally { if (closing) pilot.Slot.Release(); }
    }

    private static IResult LifecycleConflict(string title) => Results.Problem(statusCode: 409, title: title);

    internal sealed record LifecycleRequest(string? Action, bool Confirmed, long Version, long? LifecycleRevision);
}
