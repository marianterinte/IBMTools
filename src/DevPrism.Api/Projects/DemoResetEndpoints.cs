// Spec: Documentation V2.0/05-pornire-si-operare.md. Local reset and explicitly reviewed GitHub cleanup.
namespace DevPrism.Api.Projects;

using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Clears Prism work and conversations for one explicitly configured demo project.</summary>
internal static partial class DemoResetEndpoints
{
    /// <summary>Requires the packaged app's mutation boundary and an explicit confirmation.</summary>
    internal static void MapDemoReset(this RouteGroupBuilder api)
    {
        const string path = "/projects/{projectId:guid}/demo-reset";
        api.MapGet(path, Availability).Produces<ResetAvailability>().Produces(404).ProducesProblem(503);
        api.MapGet(path + "/github-review", ReviewGitHubReset).WorkstationOnly().Produces<GitHubResetReview>()
            .Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        api.MapPost(path + "/github", ResetGitHubAndLocal).WorkstationOnly().Produces<GitHubResetResult>()
            .Produces(403).Produces(404).ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        api.MapPost(path, Reset).Produces(204).ProducesValidationProblem().Produces(404)
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Restricts reset to one workstation-approved project.</summary>
    internal static bool IsEnabled(Guid projectId, IConfiguration configuration) => projectId != Guid.Empty
        && Guid.TryParse(configuration["DemoReset:ProjectId"], out var allowed) && allowed == projectId;

    /// <summary>Reads whether a configured demo is idle; the mutation must still recheck under lock.</summary>
    private static async Task<IResult> Availability(Guid projectId, HttpContext context, IConfiguration configuration,
        DevPrismDbContext db, RatingCodingPilot pilot, CancellationToken ct)
    {
        if (!IsEnabled(projectId, configuration)) return Results.NotFound();
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"))) return Unavailable();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        try
        {
            if (!await WorkspaceAccess.Visible(db).AnyAsync(row => row.Id == projectId, token))
                return Results.NotFound();
            var busy = pilot.Slot.CurrentCount == 0 || await HasActiveWork(projectId, db, token);
            return Results.Ok(new ResetAvailability(!busy, busy ? BusyReason : null,
                context.CanManageProject() && context.User.IsInRole(WorkspaceAccess.Manager) && ReadTarget(configuration) is not null));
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
        try { return await ClearLocal(projectId, db, token); }
        finally { pilot.Slot.Release(); }
    }

    /// <summary>Commits local cleanup only after all requested prerequisites have been confirmed.</summary>
    private static async Task<IResult> ClearLocal(Guid projectId, DevPrismDbContext db, CancellationToken token, string? reviewedLocal = null,
        ResetTarget? reviewedTarget = null)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            // Lock the project against new project-scoped inserts while the existing work is cleared.
            var owned = await db.Projects.FromSqlInterpolated($"""
                SELECT * FROM projects WHERE id = {projectId} FOR UPDATE
                """).AsNoTracking().ToListAsync(token);
            if (owned.Count == 0) return Results.NotFound();

            // An existing draft can be queued without inserting a new row. Serialize that transition with reset.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT 1 FROM feature_delivery_plans WHERE "ProjectId" = {projectId} FOR UPDATE
                """, token);
            if (await HasActiveWork(projectId, db, token)) return Busy();
            if (reviewedTarget is not null)
            {
                // Block new feature comments, reviews, turns and sync rows via their foreign keys while verifying and deleting.
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT project_id FROM project_trackers WHERE project_id = {projectId} FOR UPDATE", token);
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM connections WHERE project_id = {projectId} FOR UPDATE", token);
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM features WHERE project_id = {projectId} FOR UPDATE", token);
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM project_chat_sessions WHERE project_id = {projectId} FOR UPDATE", token);
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM decision_versions WHERE project_id = {projectId} FOR UPDATE", token);
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM sync_runs WHERE project_id = {projectId} FOR UPDATE", token);
                if (!await MatchesTarget(projectId, reviewedTarget, db, token) || reviewedLocal != await LocalRevision(projectId, db, token))
                    return Results.Problem(statusCode: 409, title: "The local workspace changed during the reset. Review it again.");
            }

            await ClearWork(projectId, db, token);
            if (reviewedTarget is not null) await db.SyncRuns.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.DeadlockDetected
            or PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.ForeignKeyViolation)
        {
            return Results.Problem(statusCode: 409, title: "Project data changed during the reset. Try again.");
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException
            || error is OperationCanceledException or DbUpdateException)
        {
            return Unavailable();
        }
    }

    /// <summary>Removes local work within the caller's transaction, preserving project settings.</summary>
    internal static async Task ClearWork(Guid projectId, DevPrismDbContext db, CancellationToken ct)
    {
        // Receipts, decisions and board links restrict feature deletion. Sessions cascade to turns.
        await db.ChatPlanReceipts.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.Decisions.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.FeatureBoardLinks.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.FeatureDeliveryPlans.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.FeatureSuggestionRuns.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.FeatureSuggestionChoices.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.FeatureSuggestionContexts.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.Features.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.ChatSessions.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(ct);
    }

    /// <summary>Checks persisted work that must finish before local cleanup.</summary>
    internal static async Task<bool> HasActiveWork(Guid projectId, DevPrismDbContext db, CancellationToken ct)
    {
        var implementation = FeatureDeliveryRecords.WizardImplementationStates;
        var publication = FeatureDeliveryRecords.WizardPublicationStates;
        return await db.FeatureDeliveryPlans.AnyAsync(row => row.ProjectId == projectId
             && (row.State == "Queued" || implementation.Contains(row.State) || publication.Contains(row.State)), ct)
            || await db.SyncRuns.AnyAsync(row => row.ProjectId == projectId
                && (row.State == SyncRunState.Queued || row.State == SyncRunState.Running), ct);
    }

    private const string BusyReason = "Wait for active sync or delivery work to finish before resetting.";
    internal sealed record ResetAvailability(bool Available, string? Reason, bool GitHubConfigured = false);

    /// <summary>Lets active jobs finish before removing their local records.</summary>
    private static IResult Busy() => Results.Problem(statusCode: 409, title: BusyReason);

    /// <summary>Reports that no successful reset could be confirmed.</summary>
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Prism could not confirm the demo reset. Try again.");

    /// <summary>The user must explicitly confirm local deletion.</summary>
    internal sealed record ResetRequest(bool Confirmed);
}
