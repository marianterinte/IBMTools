// Spec: 11_API_AND_EVENTS and ADR-26. Project-scoped controls for the local demo preview.
namespace DevPrism.Api.Projects;

using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Exposes only the fixed preview lifecycle operations; requests carry no command or URL.</summary>
internal static class AppPreviewEndpoints
{
    /// <summary>Registers preview status and explicit lifecycle actions on the local API.</summary>
    internal static void MapAppPreview(this RouteGroupBuilder api)
    {
        var preview = api.MapGroup("/projects/{projectId:guid}/app-preview");
        preview.MapGet("", Get).Produces<DishRatingPreview.Status>().Produces(404).ProducesProblem(503);
        preview.MapPost("/start", Start).Produces<DishRatingPreview.Status>(202).Produces(404)
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
        preview.MapPost("/stop", Stop).Produces<DishRatingPreview.Status>(202).Produces(404)
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
        preview.MapPost("/podman/start", StartPodman).Produces<DishRatingPreview.Status>(202).Produces(404)
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
        preview.MapPost("/restart", Restart).Produces<DishRatingPreview.Status>(202).Produces(404)
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Reads current Podman and HTTP readiness after verifying the workspace.</summary>
    private static Task<IResult> Get(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, async project => Results.Ok(await preview.Read(projectId, project.GitHubRepository, ct)), ct);

    /// <summary>Accepts an explicit start of the configured project preview.</summary>
    private static Task<IResult> Start(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, _ => Task.FromResult(Receipt(projectId, preview.Request(projectId, true))), ct);

    /// <summary>Accepts an explicit stop of the configured project preview.</summary>
    private static Task<IResult> Stop(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, _ => Task.FromResult(Receipt(projectId, preview.Request(projectId, false))), ct);

    /// <summary>Explicitly starts the existing fixed Podman machine for the configured project.</summary>
    private static Task<IResult> StartPodman(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, _ => Task.FromResult(Receipt(projectId, preview.RequestPodmanStart(projectId))), ct);

    /// <summary>Rebuilds the configured project's preview from its saved delivery repository.</summary>
    private static Task<IResult> Restart(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, project => Task.FromResult(Receipt(projectId, preview.RestartFromMain(projectId, project.GitHubRepository))), ct);

    /// <summary>Maps operation admission to an accepted receipt or an actionable problem.</summary>
    private static IResult Receipt(Guid projectId, DishRatingPreview.Status status) => status.State switch
        {
            "NotConfigured" => Results.Problem(statusCode: 409, title: status.Message),
            "Busy" => Results.Problem(statusCode: 409, title: status.Message),
            _ => Results.Accepted($"/api/v1/projects/{projectId}/app-preview", status),
        };

    /// <summary>Does not probe Podman for a failed or unknown project lookup.</summary>
    private static async Task<IResult> ForProject(Guid id, DevPrismDbContext db, Func<ProjectRecord, Task<IResult>> action, CancellationToken ct)
    {
        ProjectRecord? project;
        try
        {
            project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.OwnerId == LocalWorkspace.OperatorId, ct);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return Results.Problem(statusCode: 503, title: "Local project data is unavailable.");
        }
        return project is null ? Results.NotFound() : await action(project);
    }
}
