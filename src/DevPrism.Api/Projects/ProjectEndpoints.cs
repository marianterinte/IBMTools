// Spec: Documentation/dev-prism-ai-specs/11_API_AND_EVENTS.md (project boundaries).
namespace DevPrism.Api.Projects;

using System.Text.RegularExpressions;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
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
        projects.MapDelete("/{projectId:guid}", Delete).Produces(204).ProducesValidationProblem()
            .Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        projects.MapPost("/{projectId:guid}/cleanup/authorize-github", AuthorizeCleanupGitHub).WorkstationOnly()
            .Produces<CleanupAuthorization>().Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        projects.MapPost("/{projectId:guid}/cleanup/review", ReviewCleanup).WorkstationOnly()
            .Produces<CleanupReview>().Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        projects.MapPost("/{projectId:guid}/cleanup", ExecuteCleanup).WorkstationOnly()
            .Produces<CleanupReview>().Produces(204).Produces(403).Produces(404).ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        projects.MapPut("/{projectId:guid}/delivery-settings", SaveDelivery).Produces<ProjectSummary>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        projects.MapPost("", Create)
            .Produces<ProjectSummary>(201).Produces<ProjectSummary>().ProducesValidationProblem().ProducesProblem(403)
            .ProducesProblem(409).ProducesProblem(503);
        projects.MapGet("/setup", ReadSetup).WorkstationOnly().Produces<SetupOptions>().ProducesValidationProblem().Produces(403);
        projects.MapPost("/{projectId:guid}/setup/recheck", RecheckSetup).WorkstationOnly().Produces<ProjectSummary>()
            .Produces(404).ProducesProblem(409).ProducesProblem(503);
        projects.MapPost("/{projectId:guid}/setup/penpot-canvas", PreparePenpotCanvas).WorkstationOnly().Produces<ProjectSummary>()
            .Produces(404).ProducesProblem(409).ProducesProblem(503);
        projects.MapPost("/{projectId:guid}/setup/delivery", CompleteDeliverySetup).WorkstationOnly().Produces<DeliverySetupView>()
            .Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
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
            .SingleOrDefaultAsync(ct);
        return project is null ? Results.NotFound() : Results.Ok(Summarize(project, configuration,
            await db.ProjectMemberships.AnyAsync(row => row.ProjectId == projectId && row.UserId == db.WorkspaceUserId && row.CanManageProject, ct)));
    }

    /// <summary>Saves local stack preferences and a manual delivery target, without accessing GitHub.</summary>
    private static async Task<IResult> SaveDelivery(Guid projectId, DeliveryRequest input, DevPrismDbContext db,
        IConfiguration configuration, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return DatabaseUnavailable();
        var stack = new TechnologyStack(input.BackendStack, input.FrontendStack);
        var repository = GitHubRepoRef.DeliveryTarget(input.GitHubRepository);
        var errors = ValidateStack(stack);
        if (!string.IsNullOrWhiteSpace(input.GitHubRepository) && repository is null) errors["gitHubRepository"] = ["Enter owner/repo, a GitHub HTTPS repository link, or the configured local:alias."];
        if (errors.Count != 0) return Results.ValidationProblem(errors);
        try
        {
            var project = await WorkspaceAccess.Visible(db).SingleOrDefaultAsync(row => row.Id == projectId, ct);
            if (project is null) return Results.NotFound();
            if (project.Version != input.ExpectedVersion) return StaleDelivery();
            if (project.BackendStack != stack.Backend || project.FrontendStack != stack.Frontend || project.GitHubRepository != repository)
            {
                project.BackendStack = stack.Backend;
                project.FrontendStack = stack.Frontend;
                project.GitHubRepository = repository;
                project.Version++;
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(Summarize(project, configuration, true));
        }
        catch (DbUpdateConcurrencyException) { return StaleDelivery(); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException })
        { return DatabaseUnavailable(); }
    }

    private static IResult StaleDelivery() => Results.Problem(statusCode: 409, title: "Project settings changed. Reload before saving.");

    /// <summary>Creates a server-scoped project with validated identity and a unique operator slug.</summary>
    private static async Task<IResult> Create(
        ProjectRequest request, DevPrismDbContext db, IConfiguration configuration,
        TimeProvider clock, GitHubAuthorization github, PenpotLocalSession penpot, GrafanaLocalSession grafana, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return DatabaseUnavailable();
        var name = request.Name?.Trim();
        if (name is not { Length: > 0 and <= 160 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Enter a name with 1–160 characters."] });
        var slug = request.Slug?.Trim().ToLowerInvariant();
        if (slug is not { Length: > 0 and <= 80 } || !SlugPattern().IsMatch(slug))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["slug"] = ["Use up to 80 letters, numbers and single hyphens."] });

        var stack = new TechnologyStack(request.BackendStack, request.FrontendStack);
        var errors = ValidateStack(stack);
        if (request.InitializeStarter && !ProjectStarter.Supports(stack.Backend, stack.Frontend))
            errors["initializeStarter"] = ["Starter initialization requires .NET and React."];
        if (request.InitializeStarter && request.Operation == Guid.Empty)
            errors["operation"] = ["Use a valid operation ID."];
        if (errors.Count != 0) return Results.ValidationProblem(errors);

        var starter = request.InitializeStarter ? ProjectStarter.DotNetReact : null;
        if (request.Setup is { } setup)
            return await CreateWithSetup(request.Operation, name, slug, stack, starter, setup, db, configuration, clock, github, penpot, grafana, ct);

        if (starter is not null && request.Operation is Guid operation)
        {
            var prior = await db.Projects.AsNoTracking().SingleOrDefaultAsync(item => item.Id == operation && item.OwnerId == db.WorkspaceUserId, ct);
            if (prior is not null)
                return prior.Name == name && prior.Slug == slug && prior.StarterTemplate == starter && prior.Provisioning is null
                    ? Results.Ok(Summarize(prior, configuration, true)) : SetupConflict("This create request was already used for a different project.");
        }

        var row = new ProjectRecord
        {
            Id = starter is null ? Guid.NewGuid() : request.Operation ?? Guid.NewGuid(),
            OwnerId = db.WorkspaceUserId!.Value, Name = name, Slug = slug, CreatedAt = clock.GetUtcNow(),
            BackendStack = stack.Backend, FrontendStack = stack.Frontend, StarterTemplate = starter,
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
        catch (DbUpdateException error) when (starter is not null && error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return SetupConflict("This create request was already used. Open the project list before retrying.");
        }

        return Results.CreatedAtRoute("GetProject", new { projectId = row.Id },
            Summarize(row, configuration, true));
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
    internal sealed record ProjectRequest(string? Name, string? Slug, Guid? Operation = null, SetupInput? Setup = null,
        string? BackendStack = null, string? FrontendStack = null, bool InitializeStarter = false);

    private sealed record TechnologyStack(string? BackendSelection, string? FrontendSelection)
    {
        internal string? Backend => string.IsNullOrEmpty(BackendSelection) ? null : BackendSelection;
        internal string? Frontend => string.IsNullOrEmpty(FrontendSelection) ? null : FrontendSelection;
    }

    /// <summary>Both creation and Delivery settings accept the same technology choices.</summary>
    private static Dictionary<string, string[]> ValidateStack(TechnologyStack stack)
    {
        var errors = new Dictionary<string, string[]>();
        if (stack.Backend is not (null or ".NET" or "Node.js" or "Python" or "Java" or "Go")) errors["backendStack"] = ["Select a supported backend."];
        if (stack.Frontend is not (null or "React" or "Angular" or "Vue" or "Svelte")) errors["frontendStack"] = ["Select a supported frontend."];
        return errors;
    }

    /// <summary>Project metadata returned without its owner or any source credentials.</summary>
    internal sealed record ProjectSummary(Guid Id, string Slug, string Name, long Version, string? BackendStack = null,
        string? FrontendStack = null, string? GitHubRepository = null, bool DemoResetAvailable = false, bool CanManage = false,
        SetupLink[]? Integrations = null, string? StarterTemplate = null, bool CanDelete = false, DeliverySetupView? DeliverySetup = null);

    internal sealed record DeliveryRequest(long ExpectedVersion, string? BackendStack, string? FrontendStack, string? GitHubRepository);

    /// <summary>Bounded workspace list for a single operator.</summary>
    internal sealed record ProjectList(ProjectSummary[] Items);
}
