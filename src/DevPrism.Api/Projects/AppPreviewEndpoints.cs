// Spec: 11_API_AND_EVENTS and ADR-26. Project-scoped controls for the local demo preview.
namespace DevPrism.Api.Projects;

using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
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
        preview.MapPost("/initialize", Initialize).Produces<DishRatingPreview.Status>().Produces(404)
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
        preview.MapGet("/starter.zip", DownloadStarter).Produces(200, contentType: "application/zip")
            .Produces(404).ProducesProblem(503);
    }

    /// <summary>Reads current Podman and HTTP readiness after verifying the workspace.</summary>
    private static Task<IResult> Get(Guid projectId, DishRatingPreview preview, GitHubAuthorization github, DotNetReactBootstrap runner, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, async project =>
        {
            if (preview.IsDemoProject(projectId)) return Results.Ok(await preview.Read(projectId, project.GitHubRepository, ct));
            var status = await preview.ReadStarter(project, ct);
            return Results.Ok(status with
            {
                RepositoryAuthorizationRequired = runner.CanRunManaged(project) && ProjectEndpoints.ManagedSource(project) is { } source
                    && ProjectEndpoints.ProvisionedRepositoryGrant(project, source.Repository, github) is null,
            });
        }, ct);

    /// <summary>Accepts an explicit start of the configured project preview.</summary>
    private static Task<IResult> Start(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, DotNetReactBootstrap runner,
        RatingCodingPilot pilot, CancellationToken ct) => ForProject(projectId, db, project => ProjectEndpoints.ManagedSource(project) is not null
            ? StartManaged(project, preview, runner, pilot, db, ct) : RequestLifecycle(projectId, preview, db, "start", ct), ct);

    /// <summary>Accepts an explicit stop of the configured project preview.</summary>
    private static Task<IResult> Stop(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        RequestLifecycle(projectId, preview, db, "stop", ct);

    /// <summary>Explicitly starts the existing fixed Podman machine for the configured project.</summary>
    private static Task<IResult> StartPodman(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        RequestLifecycle(projectId, preview, db, "podman/start", ct);

    private static async Task<IResult> RequestLifecycle(Guid id, DishRatingPreview preview, DevPrismDbContext db, string action, CancellationToken ct)
    {
        if (preview.IsDemoProject(id))
            return await ForProject(id, db, _ => Task.FromResult(Receipt(id, action == "podman/start"
                ? preview.RequestPodmanStart(id) : preview.Request(id, action == "start"))), ct);

        try
        {
            // Hold the row until admission so deletion cannot race a request holding an old project snapshot.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '3s'", ct);
            var project = await db.Projects.FromSqlInterpolated($"SELECT * FROM projects WHERE id = {id} FOR KEY SHARE")
                .AsNoTracking().ToListAsync(ct);
            if (project.Count == 0) return Results.NotFound();
            return Receipt(id, preview.RequestStarter(project[0], action));
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        { return Results.Problem(statusCode: 409, title: "Another project operation is in progress. Try again."); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        { return Results.Problem(statusCode: 503, title: "Local project data is unavailable."); }
    }

    /// <summary>Rebuilds the configured project's preview from its saved delivery repository.</summary>
    private static Task<IResult> Restart(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, DotNetReactBootstrap runner,
        RatingCodingPilot pilot, CancellationToken ct) => ForProject(projectId, db, project => ProjectEndpoints.ManagedSource(project) is not null
            ? StartManaged(project, preview, runner, pilot, db, ct)
            : Task.FromResult(Receipt(projectId, preview.RestartFromMain(projectId, project.GitHubRepository))), ct);

    private static async Task<IResult> StartManaged(ProjectRecord project, DishRatingPreview preview, DotNetReactBootstrap runner,
        RatingCodingPilot pilot, DevPrismDbContext db, CancellationToken ct)
    {
        if (!pilot.Slot.Wait(0)) return Receipt(project.Id, new("Busy", "Another local build is running. Try again when it finishes."));
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            return Receipt(project.Id, await runner.StartManagedPreview(project, preview, deadline.Token,
                stillCurrent: cancel => db.Projects.AsNoTracking().AnyAsync(row => row.Id == project.Id && row.Version == project.Version
                    && row.Provisioning == project.Provisioning, cancel)));
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or OperationCanceledException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return Receipt(project.Id, new("NotConfigured", "Prism could not verify or build this preview. Any running preview was kept.")); }
        finally { pilot.Slot.Release(); }
    }

    private static Task<IResult> Initialize(Guid projectId, DishRatingPreview preview, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, async project =>
        {
            if (preview.IsDemoProject(projectId) || !ProjectStarter.IsInitialized(project)
                && (project.StarterTemplate is not null || !ProjectStarter.Supports(project.BackendStack, project.FrontendStack)))
                return Results.Problem(statusCode: 409, title: "Starter initialization requires a .NET + React project without an existing preview source.");

            if (!ProjectStarter.IsInitialized(project))
            {
                db.Projects.Attach(project);
                project.StarterTemplate = ProjectStarter.DotNetReact;
                project.Version++;
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException)
                { return Results.Problem(statusCode: 409, title: "Project settings changed. Check preview status and retry."); }
                catch (DbUpdateException error) when (error.InnerException is NpgsqlException or TimeoutException)
                { return Results.Problem(statusCode: 503, title: "Local project data is unavailable."); }
            }
            return Results.Ok(await preview.ReadStarter(project, ct));
        }, ct);

    private static Task<IResult> DownloadStarter(Guid projectId, DevPrismDbContext db, CancellationToken ct) =>
        ForProject(projectId, db, project => Task.FromResult(ProjectStarter.IsInitialized(project)
            ? Results.File(ProjectStarter.Download(project.Slug, project.Name), "application/zip", project.Slug + "-starter.zip") : Results.NotFound()), ct);

    /// <summary>Maps operation admission to an accepted receipt or an actionable problem.</summary>
    private static IResult Receipt(Guid projectId, DishRatingPreview.Status status) => status.State switch
        {
            "NotConfigured" => Results.Problem(statusCode: 409, title: status.Message),
            "Busy" => Results.Problem(statusCode: 409, title: status.Message),
            "RepositoryAuthorization" => Results.Problem(statusCode: 409, title: status.Message,
                extensions: new Dictionary<string, object?> { ["code"] = status.State }),
            _ => Results.Accepted($"/api/v1/projects/{projectId}/app-preview", status),
        };

    /// <summary>Does not probe Podman for a failed or unknown project lookup.</summary>
    private static async Task<IResult> ForProject(Guid id, DevPrismDbContext db, Func<ProjectRecord, Task<IResult>> action, CancellationToken ct)
    {
        ProjectRecord? project;
        try
        {
            project = await WorkspaceAccess.Visible(db).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return Results.Problem(statusCode: 503, title: "Local project data is unavailable.");
        }
        return project is null ? Results.NotFound() : await action(project);
    }
}
