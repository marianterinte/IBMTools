// Spec: 05_DATA_MODEL, 11_API_AND_EVENTS and ADR-29. Atomic reset of local demo data only.
namespace DevPrism.Api.Projects;

using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Clears Prism work and conversations for one explicitly configured demo project.</summary>
internal static class DemoResetEndpoints
{
    /// <summary>Requires the packaged app's mutation boundary and an explicit confirmation.</summary>
    internal static void MapDemoReset(this RouteGroupBuilder api)
    {
        const string path = "/projects/{projectId:guid}/demo-reset";
        api.MapGet(path, Availability).Produces<ResetAvailability>().Produces(404).ProducesProblem(503);
        api.MapPost(path, Reset).Produces(204).ProducesValidationProblem().Produces(404)
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Restricts reset to one workstation-approved project.</summary>
    internal static bool IsEnabled(Guid projectId, IConfiguration configuration) => projectId != Guid.Empty
        && Guid.TryParse(configuration["DemoReset:ProjectId"], out var allowed) && allowed == projectId;

    /// <summary>Reads whether a configured demo is idle; the mutation must still recheck under lock.</summary>
    private static async Task<IResult> Availability(Guid projectId, IConfiguration configuration,
        DevPrismDbContext db, RatingCodingPilot pilot, CancellationToken ct)
    {
        if (!IsEnabled(projectId, configuration)) return Results.NotFound();
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"))) return Unavailable();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        try
        {
            if (!await db.Projects.AnyAsync(row => row.Id == projectId && row.OwnerId == LocalWorkspace.OperatorId, token))
                return Results.NotFound();
            var busy = pilot.Slot.CurrentCount == 0 || await HasActiveWork(projectId, db, token);
            return Results.Ok(new ResetAvailability(!busy, busy ? BusyReason : null));
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Unavailable();
        }
    }

    /// <summary>Deletes the project's dependent records in a single transaction, without provider access.</summary>
    private static async Task<IResult> Reset(Guid projectId, ResetRequest input, IConfiguration configuration,
        DevPrismDbContext db, RatingCodingPilot pilot, CancellationToken ct)
    {
        if (!IsEnabled(projectId, configuration)) return Results.NotFound();
        if (!input.Confirmed)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["confirmed"] = ["Confirm the demo reset first."] });
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"))) return Unavailable();
        if (!pilot.Slot.Wait(0)) return Busy();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            // Lock the project against new project-scoped inserts while the existing work is cleared.
            var owned = await db.Projects.FromSqlInterpolated($"""
                SELECT * FROM projects WHERE id = {projectId} AND owner_id = {LocalWorkspace.OperatorId} FOR UPDATE
                """).AsNoTracking().ToListAsync(token);
            if (owned.Count == 0) return Results.NotFound();

            // An existing draft can be queued without inserting a new row. Serialize that transition with reset.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT 1 FROM feature_delivery_plans WHERE "ProjectId" = {projectId} FOR UPDATE
                """, token);
            var plans = db.FeatureDeliveryPlans.Where(row => row.ProjectId == projectId);
            if (await HasActiveWork(projectId, db, token)) return Busy();

            // Receipts, decisions and board links restrict feature deletion. Sessions cascade to turns.
            await db.ChatPlanReceipts.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await db.Decisions.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await db.FeatureBoardLinks.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await plans.ExecuteDeleteAsync(token);
            await db.Features.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await db.ChatSessions.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.DeadlockDetected
            or PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.ForeignKeyViolation)
        {
            return Results.Problem(statusCode: 409, title: "Project data changed during the reset. Try again.");
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Unavailable();
        }
        finally { pilot.Slot.Release(); }
    }

    /// <summary>Checks the persisted work that must finish before resetting this project.</summary>
    private static async Task<bool> HasActiveWork(Guid projectId, DevPrismDbContext db, CancellationToken ct)
    {
        var implementation = ProjectChatEndpoints.WizardImplementationStates;
        var publication = ProjectChatEndpoints.WizardPublicationStates;
        return await db.FeatureDeliveryPlans.AnyAsync(row => row.ProjectId == projectId
            && (row.State == "Queued" || implementation.Contains(row.State) || publication.Contains(row.State)), ct)
            || await db.SyncRuns.AnyAsync(row => row.ProjectId == projectId
                && (row.State == SyncRunState.Queued || row.State == SyncRunState.Running), ct);
    }

    private const string BusyReason = "Wait for active sync or delivery work to finish before resetting.";
    internal sealed record ResetAvailability(bool Available, string? Reason);

    /// <summary>Lets active jobs finish before removing their local records.</summary>
    private static IResult Busy() => Results.Problem(statusCode: 409, title: BusyReason);

    /// <summary>Reports that no successful reset could be confirmed.</summary>
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Prism could not confirm the demo reset. Try again.");

    /// <summary>The user must explicitly confirm local deletion.</summary>
    internal sealed record ResetRequest(bool Confirmed);
}
