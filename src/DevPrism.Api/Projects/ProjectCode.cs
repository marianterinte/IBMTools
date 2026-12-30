// Spec: Documentation V2.0/04-design-si-livrare.md. Repository browsing and project coding preferences.
namespace DevPrism.Api.Projects;

using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class ProjectCode
{
    private static readonly Preset[] Presets =
    [
        new("clean-code", "Clean code", "Prefer small, clearly named changes. Reuse existing components and extract distinct UI sections into focused components where the runner permits. Keep React entry points small and avoid duplication."),
        new("layered", "Layered architecture", "Follow the repository’s existing layer boundaries. Keep UI rendering, domain behavior and data access separate where the current scope allows."),
        new("compatibility", "Compatibility first", "Preserve existing public contracts and workflows. Call out compatibility risks and avoid unrelated changes."),
        new("review", "Regression-focused review", "Focus code review on correctness, edge cases, failure handling and missing regression coverage before style.")
    ];
    private static readonly Rules DefaultRules = new(Presets.Select(preset => preset.Id).ToArray(),
        "Use the repository's existing conventions and dependencies. Keep the change within the approved scope. Add or update focused tests for changed behavior and report which checks ran, their results, and any remaining gaps. Ask for clarification when a requirement is ambiguous.");

    internal static void MapProjectCode(this RouteGroupBuilder api)
    {
        var code = api.MapGroup("/projects/{projectId:guid}/code");
        code.MapGet("/rules", ReadRules).Produces<RulesView>().Produces(404);
        code.MapPut("/rules", SaveRules).Produces<RulesView>().Produces(404).ProducesValidationProblem().ProducesProblem(409);
        code.MapGet("/repository", Browse).Produces<RepositoryView>().Produces(404).ProducesValidationProblem().ProducesProblem(409);
        code.MapGet("/repository/branches", ReadBranches).Produces<GitHubRepoReader.BranchList>().Produces(404);
        code.MapPost("/repository/branches/delete-review", ReviewBranchDeletion).WorkstationOnly()
            .Produces<BranchDeleteReview>().Produces(403).Produces(404).ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        code.MapPost("/repository/branches/delete", DeleteBranches).WorkstationOnly()
            .Produces<BranchDeleteResult>().Produces(403).Produces(404).ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        code.MapPost("/repository/folders", CreateFolder).WorkstationOnly().Produces<FolderCommit>().Produces(403).Produces(404)
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
    }

    private static async Task<IResult> ReadRules(Guid projectId, DevPrismDbContext db, CancellationToken ct) =>
        await WorkspaceAccess.Visible(db).AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectId, ct) is { } project
            ? Results.Ok(View(project)) : Results.NotFound();

    private static async Task<IResult> SaveRules(Guid projectId, RulesInput input, DevPrismDbContext db, CancellationToken ct)
    {
        var custom = input.Instructions?.ReplaceLineEndings("\n").Trim() ?? "";
        if (input.Presets is null || input.Presets.Length > Presets.Length || input.Presets.Distinct().Count() != input.Presets.Length
            || input.Presets.Any(id => !Presets.Any(preset => preset.Id == id)) || custom.Length > 2400
            || custom.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\t')) || OpenCodeModelProbe.Sensitive(custom, null))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["rules"] = ["Choose supported presets and enter up to 2,400 characters without credentials."] });
        var project = await WorkspaceAccess.Visible(db).SingleOrDefaultAsync(row => row.Id == projectId, ct);
        if (project is null) return Results.NotFound();
        if ((project.CodeRulesRevision ?? 0) != input.Revision) return StaleRules();
        var previous = Read(project);
        var selected = Presets.Where(preset => input.Presets.Contains(preset.Id)).Select(preset => preset.Id).ToArray();
        if (custom != previous.Instructions || !selected.SequenceEqual(previous.Presets))
        {
            project.CodeRules = JsonSerializer.Serialize(new Rules(selected, custom));
            project.CodeRulesRevision = input.Revision + 1;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return StaleRules(); }
        }
        return Results.Ok(View(project));
    }

    private static IResult StaleRules() => Results.Problem(statusCode: 409, title: "Project settings changed. Reload the rules before saving again.");

    private static async Task<IResult> Browse(Guid projectId, string? branch, string? commit, string? path, DevPrismDbContext db,
        GitHubRepoReader reader, GitHubAuthorization github, DotNetReactBootstrap runner, CancellationToken ct)
    {
        if ((branch is not null && !GitHubRepoReader.ValidBranch(branch)) || (commit is not null && !GitHubRepoReader.ValidCommit(commit))
            || path?.Length > 240 || (path is not null && commit is null))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["selection"] = ["Open a file from a verified repository snapshot."] });
        var project = await WorkspaceAccess.Visible(db).AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectId, ct);
        if (project is null) return Results.NotFound();
        if (GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo) return Results.Ok(new RepositoryView(null, new("RepositoryRequired")));
        var result = await ReadRepository(project, repo, github, (token, cancel) => reader.Browse(repo, branch, commit, path, cancel, token),
            value => value.Status, () => new GitHubRepoReader.Observation("RepositoryAuthorization"), ct);
        if (!await CurrentRepository(project, db, ct))
            return Results.Problem(statusCode: 409, title: "The configured repository changed. Refresh the repository view.");
        return Results.Ok(new RepositoryView(repo, result, runner.IsFeatureConfigured(projectId, repo)));
    }

    /// <summary>Uses the same project-approved repository as the source browser.</summary>
    private static async Task<IResult> ReadBranches(Guid projectId, DevPrismDbContext db, GitHubRepoReader reader, GitHubAuthorization github, CancellationToken ct)
    {
        var project = await WorkspaceAccess.Visible(db).AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectId, ct);
        if (project is null) return Results.NotFound();
        if (GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo) return Results.Ok(new GitHubRepoReader.BranchList("RepositoryRequired", null, []));
        var result = await ReadRepository(project, repo, github, (token, cancel) => reader.ListBranches(repo, cancel, token),
            value => value.Status, () => new GitHubRepoReader.BranchList("RepositoryAuthorization", null, []), ct);
        return await CurrentRepository(project, db, ct)
            ? Results.Ok(result) : FolderConflict("The configured repository changed. Refresh the repository view.");
    }

    /// <summary>Reuses setup OAuth only for the exact, still-verified provisioned repository.</summary>
    internal static async Task<T> ReadRepository<T>(ProjectRecord project, string repo, GitHubAuthorization github,
        Func<string?, CancellationToken, Task<T>> read, Func<T, string> status, Func<T> authorizationRequired, CancellationToken ct)
    {
        if (!ProjectEndpoints.IsProvisionedRepository(project, repo)) return await read(null, ct);
        if (ProjectEndpoints.ProvisionedRepositoryGrant(project, repo, github) is not { } grant)
        {
            var result = await read(null, ct);
            return status(result) is "AccessRequired" or "Unavailable" ? authorizationRequired() : result;
        }
        var identity = await GitHubRepositoryProvisioning.VerifiedNode(repo, project.Id, grant, ct);
        var expected = ProjectEndpoints.ManagedSource(project)?.RepositoryNode;
        if (identity is null || (expected is not null && identity != expected)
            || ProjectEndpoints.ProvisionedRepositoryGrant(project, repo, github) != grant) return authorizationRequired();
        var authorized = await read(grant.Value, ct);
        return ProjectEndpoints.ProvisionedRepositoryGrant(project, repo, github) == grant && status(authorized) != "AccessRequired"
            ? authorized : authorizationRequired();
    }

    private static Task<bool> CurrentRepository(ProjectRecord project, DevPrismDbContext db, CancellationToken ct) =>
        WorkspaceAccess.Visible(db).AnyAsync(row => row.Id == project.Id && row.GitHubRepository == project.GitHubRepository
            && row.Provisioning == project.Provisioning, ct);

    private static RulesView View(ProjectRecord project)
    {
        var rules = Read(project);
        return new(project.CodeRulesRevision ?? 0, rules.Presets, rules.Instructions, Presets);
    }

    /// <summary>Compiles bounded preferences; they cannot grant extra files, tools or permission to publish.</summary>
    internal static string[] Guidance(ProjectRecord project)
    {
        var rules = Read(project);
        var guidance = Presets.Where(preset => rules.Presets.Contains(preset.Id)).Select(preset => preset.Instruction);
        return (rules.Instructions.Length == 0 ? guidance : guidance.Append(rules.Instructions)).ToArray();
    }

    private static Rules Read(ProjectRecord project) => project.CodeRules is { } json ? JsonSerializer.Deserialize<Rules>(json) ?? DefaultRules : DefaultRules;

    private sealed record Rules(string[] Presets, string Instructions);
    internal sealed record RulesInput(long Revision, string[]? Presets, string? Instructions);
    internal sealed record Preset(string Id, string Label, string Instruction);
    internal sealed record RulesView(long Revision, string[] Presets, string Instructions, Preset[] Options);
    internal sealed record RepositoryView(string? Repository, GitHubRepoReader.Observation Snapshot, bool FolderWritesConfigured = false);
}
