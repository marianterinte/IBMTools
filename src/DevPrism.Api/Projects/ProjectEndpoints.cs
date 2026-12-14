// Spec: Documentation/dev-prism-ai-specs/11_API_AND_EVENTS.md (project boundaries).
namespace DevPrism.Api.Projects;

using System.Text.RegularExpressions;
using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Exposes only workspaces that belong to the local workspace.</summary>
internal static partial class ProjectEndpoints
{
    /// <summary>Registers the local project routes.</summary>
    public static void MapProjects(this RouteGroupBuilder api)
    {
        var projects = api.MapGroup("/projects");
        projects.MapGet("", List).Produces<ProjectList>().ProducesProblem(503);
        projects.MapGet("/{projectId:guid}", Get).WithName("GetProject")
            .Produces<ProjectSummary>().Produces(404).ProducesProblem(503);
        projects.MapPut("/{projectId:guid}/delivery-settings", SaveDelivery).Produces<ProjectSummary>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        projects.MapPost("", Create)
            .Produces<ProjectSummary>(201).ProducesValidationProblem().ProducesProblem(403)
            .ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Returns a bounded list of the local operator's projects.</summary>
    private static async Task<IResult> List(
        DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return DatabaseUnavailable();
        var items = await WorkspaceAccess.Visible(db).AsNoTracking()
            .OrderBy(row => row.Slug).Take(100)
            .Select(row => new ProjectSummary(row.Id, row.Slug, row.Name, row.Version)).ToArrayAsync(ct);
        return Results.Ok(new ProjectList(items));
    }

    /// <summary>Returns a project without disclosing a project owned by another identity.</summary>
    private static async Task<IResult> Get(
        Guid projectId, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return DatabaseUnavailable();
        var project = await WorkspaceAccess.Visible(db).AsNoTracking().Where(row => row.Id == projectId)
            .Select(row => new ProjectSummary(row.Id, row.Slug, row.Name, row.Version, row.BackendStack, row.FrontendStack, row.GitHubRepository)).SingleOrDefaultAsync(ct);
        return project is null ? Results.NotFound() : Results.Ok(project with
        {
            GitHubRepository = GitHubRepoRef.DeliveryTarget(project.GitHubRepository),
            DemoResetAvailable = DemoResetEndpoints.IsEnabled(projectId, configuration),
            CanManage = await db.ProjectMemberships.AnyAsync(row => row.ProjectId == projectId && row.UserId == db.WorkspaceUserId && row.CanManageProject, ct),
        });
    }

    /// <summary>Saves local stack preferences and a manual delivery target, without accessing GitHub.</summary>
    private static async Task<IResult> SaveDelivery(Guid projectId, DeliveryRequest input, DevPrismDbContext db,
        IConfiguration configuration, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return DatabaseUnavailable();
        var backend = string.IsNullOrEmpty(input.BackendStack) ? null : input.BackendStack;
        var frontend = string.IsNullOrEmpty(input.FrontendStack) ? null : input.FrontendStack;
        var repository = GitHubRepoRef.DeliveryTarget(input.GitHubRepository);
        var errors = new Dictionary<string, string[]>();
        if (backend is not (null or ".NET" or "Node.js" or "Python" or "Java" or "Go")) errors["backendStack"] = ["Select a supported backend."];
        if (frontend is not (null or "React" or "Angular" or "Vue" or "Svelte")) errors["frontendStack"] = ["Select a supported frontend."];
        if (!string.IsNullOrWhiteSpace(input.GitHubRepository) && repository is null) errors["gitHubRepository"] = ["Enter owner/repo, a GitHub HTTPS repository link, or the configured local:alias."];
        if (errors.Count != 0) return Results.ValidationProblem(errors);
        try
        {
            var project = await WorkspaceAccess.Visible(db).SingleOrDefaultAsync(row => row.Id == projectId, ct);
            if (project is null) return Results.NotFound();
            if (project.Version != input.ExpectedVersion) return StaleDelivery();
            if (project.BackendStack != backend || project.FrontendStack != frontend || project.GitHubRepository != repository)
            {
                project.BackendStack = backend;
                project.FrontendStack = frontend;
                project.GitHubRepository = repository;
                project.Version++;
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new ProjectSummary(project.Id, project.Slug, project.Name, project.Version, backend, frontend, repository,
                DemoResetEndpoints.IsEnabled(projectId, configuration), true));
        }
        catch (DbUpdateConcurrencyException) { return StaleDelivery(); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException })
        { return DatabaseUnavailable(); }
    }

    private static IResult StaleDelivery() => Results.Problem(statusCode: 409, title: "Project settings changed. Reload before saving.");

    /// <summary>Creates a server-scoped project with validated identity and a unique operator slug.</summary>
    private static async Task<IResult> Create(
        ProjectRequest request, DevPrismDbContext db, IConfiguration configuration,
        TimeProvider clock, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return DatabaseUnavailable();
        var name = request.Name?.Trim();
        if (name is not { Length: > 0 and <= 160 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Enter a name with 1–160 characters."] });
        var slug = request.Slug?.Trim().ToLowerInvariant();
        if (slug is not { Length: > 0 and <= 80 } || !SlugPattern().IsMatch(slug))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["slug"] = ["Use up to 80 letters, numbers and single hyphens."] });

        var row = new ProjectRecord
        {
            Id = Guid.NewGuid(), OwnerId = db.WorkspaceUserId!.Value, Name = name, Slug = slug, CreatedAt = clock.GetUtcNow(),
        };
        db.Projects.Add(row);
        db.ProjectMemberships.Add(new() { ProjectId = row.Id, UserId = row.OwnerId, CanManageProject = true });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_projects_owner_id_slug",
        })
        {
            return Results.Problem(statusCode: 409, title: "Project slug already exists");
        }

        return Results.CreatedAtRoute("GetProject", new { projectId = row.Id },
            new ProjectSummary(row.Id, row.Slug, row.Name, row.Version));
    }

    /// <summary>Prevents an unconfigured workspace from looking like an empty database.</summary>
    private static bool DatabaseConfigured(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"));

    /// <summary>Reports missing local setup without printing connection configuration.</summary>
    private static IResult DatabaseUnavailable() => Results.Problem(statusCode: 503, title: "Local database is not configured");

    /// <summary>Accepts ASCII slug segments separated by a single hyphen.</summary>
    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex SlugPattern();

    /// <summary>Client-supplied fields for creating a project.</summary>
    internal sealed record ProjectRequest(string? Name, string? Slug);

    /// <summary>Project metadata returned without its owner or any source credentials.</summary>
    internal sealed record ProjectSummary(Guid Id, string Slug, string Name, long Version, string? BackendStack = null,
        string? FrontendStack = null, string? GitHubRepository = null, bool DemoResetAvailable = false, bool CanManage = false);

    internal sealed record DeliveryRequest(long ExpectedVersion, string? BackendStack, string? FrontendStack, string? GitHubRepository);

    /// <summary>Bounded workspace list for a single operator.</summary>
    internal sealed record ProjectList(ProjectSummary[] Items);
}
