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
    }

    /// <summary>Reads current Podman and HTTP readiness after verifying the workspace.</summary>
    private static Task<IResult> Get(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, async () => Results.Ok(await preview.Read(projectId, ct)), ct);

    /// <summary>Accepts an explicit start of the configured project preview.</summary>
    private static Task<IResult> Start(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, () => Task.FromResult(Change(projectId, preview, true)), ct);

    /// <summary>Accepts an explicit stop of the configured project preview.</summary>
    private static Task<IResult> Stop(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, () => Task.FromResult(Change(projectId, preview, false)), ct);

    /// <summary>Maps operation admission to an accepted receipt or an actionable problem.</summary>
    private static IResult Change(Guid projectId, DishRatingPreview preview, bool start)
    {
        var status = preview.Request(projectId, start);
        return status.State switch
        {
            "NotConfigured" => Results.Problem(statusCode: 409, title: status.Message),
            "Busy" => Results.Problem(statusCode: 409, title: status.Message),
            _ => Results.Accepted($"/api/v1/projects/{projectId}/app-preview", status),
        };
    }

    /// <summary>Does not probe Podman for a failed or unknown project lookup.</summary>
    private static async Task<IResult> ForProject(Guid id, DevPrismDbContext db, Func<Task<IResult>> action, CancellationToken ct)
    {
        try
        {
            if (!await db.Projects.AnyAsync(project => project.Id == id && project.OwnerId == LocalWorkspace.OperatorId, ct))
                return Results.NotFound();
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return Results.Problem(statusCode: 503, title: "Local project data is unavailable.");
        }
        return await action();
    }
}
