// Spec: 05_DATA_MODEL and 11_API_AND_EVENTS. Confirmed deletion from the Prism feature registry only.
namespace DevPrism.Api.Features;

using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class FeatureEndpoints
{
    /// <summary>Deletes a reviewed work item and its Prism-only decisions and board links. Preserves conversations and approval receipts.</summary>
    /// <param name="projectId">The owning Prism project.</param>
    /// <param name="featureId">The selected feature or user story.</param>
    /// <param name="input">Explicit confirmation and the feature revision shown for review.</param>
    /// <param name="db">The configured Prism database.</param>
    /// <param name="configuration">The workspace configuration.</param>
    /// <param name="ct">The request cancellation token.</param>
    /// <returns>No content only when committed, or a validation, scope, conflict, or availability result.</returns>
    private static async Task<IResult> Delete(Guid projectId, Guid featureId, [FromBody] DeleteFeatureRequest input,
        DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!input.Confirmed || input.Version < 1)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["confirmation"] = ["Confirm deletion of the selected work item and include its version."]
            }, title: "Confirm deletion of the selected work item and include its version.");
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"))) return DeleteUnavailable();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            // Follow the project-first lock order used by reset and approvals. Lock the item against new FK references.
            var owned = await db.Database.SqlQuery<Guid>($"""
                SELECT id FROM projects WHERE id = {projectId} AND owner_id = {LocalWorkspace.OperatorId} FOR UPDATE
                """).ToArrayAsync(token);
            if (owned is not [_]) return Results.NotFound();
            var versions = await db.Database.SqlQuery<long>($"""
                SELECT version FROM features WHERE project_id = {projectId} AND id = {featureId} FOR UPDATE
                """).ToArrayAsync(token);
            if (versions is not [var version]) return Results.NotFound();
            if (version != input.Version) return Results.Problem(statusCode: 409, title: "This work item changed. Refresh it and review it again before deleting.");

            // Approval receipts and delivery plans prevent repeat execution. Deleting them while keeping chat could reopen an approval.
            if (await db.ChatPlanReceipts.AnyAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, token)
                || await db.FeatureDeliveryPlans.AnyAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, token))
                return Results.Problem(statusCode: 409, title: "This work item has a saved approval or delivery record. It cannot be deleted individually.");

            await db.Decisions.Where(row => row.ProjectId == projectId && row.FeatureId == featureId).ExecuteDeleteAsync(token);
            await db.FeatureBoardLinks.Where(row => row.ProjectId == projectId && row.FeatureId == featureId).ExecuteDeleteAsync(token);
            var deleted = await db.Features.Where(row => row.ProjectId == projectId && row.Id == featureId && row.Version == version)
                .ExecuteDeleteAsync(token);
            if (deleted != 1) return DeleteConflict();
            await transaction.CommitAsync(token);
            return Results.NoContent();
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.DeadlockDetected
            or PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.ForeignKeyViolation)
        {
            return DeleteConflict();
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return DeleteUnavailable();
        }
    }

    /// <summary>Reports a change in the work item's dependency set without reporting success.</summary>
    private static IResult DeleteConflict() => Results.Problem(statusCode: 409,
        title: "Prism data changed during deletion. Refresh and review the work item again.");

    /// <summary>Directs the operator to reconcile an unconfirmed database outcome by reading the registry.</summary>
    private static IResult DeleteUnavailable() => Results.Problem(statusCode: 503,
        title: "Prism could not confirm deletion. Refresh Features to check whether the item is still present before retrying.");

    internal sealed record DeleteFeatureRequest(bool Confirmed, long Version);
}
