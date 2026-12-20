namespace DevPrism.Api.Projects;

using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class ProjectEndpoints
{
    private static bool IsProtectedDemo(Guid id, IConfiguration config) =>
        new[] { "AppPreview", "DemoReset", "DemoAuth", "Monitoring", "Bootstrap", "CodingPilot", "RepositoryRun", "GitHubRun" }
            .Any(section => Guid.TryParse(config[$"{section}:ProjectId"], out var configured) && configured == id);

    private static async Task<IResult> Delete(Guid projectId, [FromBody] DeleteProjectRequest input, IConfiguration config,
        DevPrismDbContext db, RatingCodingPilot pilot, DishRatingPreview preview, CancellationToken ct)
    {
        if (!DatabaseConfigured(config)) return DatabaseUnavailable();
        if (IsProtectedDemo(projectId, config)) return DeleteConflict("This workstation demo project is protected from deletion.");
        if (!pilot.Slot.Wait(0)) return DeleteConflict("Wait for the active design or delivery operation to finish, then try again.");
        try { return await DeleteLocal(projectId, input, db, preview, ct); }
        finally { pilot.Slot.Release(); }
    }

    /// <summary>Removes only local state while the caller holds the delivery slot.</summary>
    private static async Task<IResult> DeleteLocal(Guid projectId, DeleteProjectRequest input, DevPrismDbContext db,
        DishRatingPreview preview, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '3s'", token);
            var rows = await db.Projects.FromSqlInterpolated($"SELECT * FROM projects WHERE id = {projectId} FOR UPDATE")
                .AsNoTracking().ToListAsync(token);
            if (rows.SingleOrDefault() is not { } project) return Results.NotFound();
            if (!await db.ProjectMemberships.AnyAsync(row => row.ProjectId == projectId && row.UserId == db.WorkspaceUserId && row.CanManageProject, token))
                return Results.Forbid();
            if (!string.Equals(input.Slug, project.Slug, StringComparison.Ordinal))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["slug"] = ["Type the exact project slug to confirm deletion."] });
            if (project.Version != input.ExpectedVersion)
                return DeleteConflict("Project settings changed. Reload the project before deleting it.");
            if (SetupInProgress.ContainsKey(projectId))
                return DeleteConflict("Wait for integration setup to finish before deleting this project.");

            // Block changes to existing jobs and new sync rows, which reference a connection instead of the project.
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM feature_delivery_plans WHERE \"ProjectId\" = {projectId} FOR UPDATE", token);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM connections WHERE project_id = {projectId} FOR UPDATE", token);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM sync_runs WHERE project_id = {projectId} FOR UPDATE", token);
            if (await DemoResetEndpoints.HasActiveWork(projectId, db, token))
                return DeleteConflict("Wait for active sync or delivery work to finish before deleting this project.");

            await DemoResetEndpoints.ClearWork(projectId, db, token);
            await db.ProjectTrackers.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await db.SyncRuns.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await db.Connections.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
            await db.Projects.Where(row => row.Id == projectId).ExecuteDeleteAsync(token);

            if (ProjectStarter.IsInitialized(project) && await preview.RemoveStarter(projectId, token) is { } issue)
                return DeleteConflict(issue);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure
            or PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.LockNotAvailable)
        { return DeleteConflict("Another operation changed this project. Try deleting it again."); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or OperationCanceledException)
        { return Results.Problem(statusCode: 503, title: "Prism could not confirm deletion. Check the project list before trying again."); }
    }

    private static IResult DeleteConflict(string message) => Results.Problem(statusCode: 409, title: message);

    internal sealed record DeleteProjectRequest(string? Slug, long ExpectedVersion);
}
