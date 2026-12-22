// Spec: ADR-42 and 11_API_AND_EVENTS. Journals explicitly approved starter publication and local runner setup.
namespace DevPrism.Api.Projects;

using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class ProjectEndpoints
{
    private const string SetupBusy = "Another local build or delivery is running. Retry setup when it finishes.";
    private sealed record DeliveryCheckpoint(string Repository, string RepositoryNode, Guid Workspace, string Basis, string? Commit = null, bool Published = false);
    internal sealed record DeliverySource(string Repository, string RepositoryNode, Guid Workspace, string Commit);
    internal sealed record DeliverySetupView(string Status, string Repository, string? Commit = null, string? Message = null);
    internal sealed record DeliverySetupApproval(long Version, string Repository, bool Approved);

    internal static DeliverySource? ManagedSource(ProjectRecord project) => SetupRepository(project) is { } repo
        && Journal(project)?.Delivery is { Published: true, Commit: { } commit } checkpoint
        && checkpoint.Repository == repo && ProjectStarter.IsInitialized(project)
        ? new(repo, checkpoint.RepositoryNode, checkpoint.Workspace, commit) : null;

    private static string? SetupRepository(ProjectRecord project) => ProjectStarter.Supports(project.BackendStack, project.FrontendStack)
        && GitHubRepoRef.Parse(project.GitHubRepository) is { } repo && IsProvisionedRepository(project, repo) ? repo : null;

    internal static DeliverySetupView? DeliverySetupFor(ProjectRecord project) => SetupRepository(project) is not { } repo ? null
        : ManagedSource(project) is { } source ? new("CodePublished", repo, source.Commit)
        : new(Journal(project)?.Delivery?.Commit is null ? "SetupRequired" : "VerifyPublication", repo);

    /// <summary>Resumes one explicitly approved setup. A checkpoint is durable before any code is sent to GitHub.</summary>
    private static async Task<IResult> CompleteDeliverySetup(Guid projectId, DeliverySetupApproval approval, DevPrismDbContext db,
        IConfiguration config, RatingCodingPilot pilot, DotNetReactBootstrap runner, ManagedDeliveryWorkspace workspace,
        DishRatingPreview preview, CancellationToken ct)
    {
        if (!approval.Approved) return SetupConflict("Review and confirm the initial code publication and preview startup.");
        if (IsProtectedDemo(projectId, config)) return SetupConflict("This project uses the workstation's existing demo runner.");
        if (!pilot.Slot.Wait(0)) return SetupConflict(SetupBusy);
        try
        {
            var project = await WorkspaceAccess.Visible(db).SingleOrDefaultAsync(row => row.Id == projectId, ct);
            if (project is null) return Results.NotFound();
            if (SetupRepository(project) is not { } repo || project.Version != approval.Version || approval.Repository != repo)
                return SetupConflict("Review the current project and its Prism-created private repository before resuming setup.");
            var journal = Journal(project)!;
            var record = journal.Delivery;
            IResult State(string status, string message, string? commit = null) => Results.Ok(new DeliverySetupView(status, repo, commit, message));
            if (record is { Published: true, Commit: { } published })
            {
                if (!runner.CanRunManaged(project)) return State("OtherWorkstation", "The runner workspace is on the workstation that prepared this project.", published);
                return State("CodePublished", "Initial code is confirmed. Open App preview to check the runtime.", published);
            }
            if (workspace.GrantFor(repo) is not { } grant
                || await GitHubRepositoryProvisioning.VerifiedNode(repo, projectId, grant, ct) is not { } node
                || workspace.GrantFor(repo) != grant)
                return State("RepositoryAuthorization", "Authorize access to this private repository in Prism, then resume setup.");
            if (record is not null && (record.Repository != repo || record.RepositoryNode != node))
                return State("RepositoryChanged", "The repository identity changed. No code was published.");
            if (!await runner.IsFeatureRunnerReady(ct, managed: true) || !preview.CanBuildStarter(projectId))
                return State("RunnerUnavailable", "Start the local rootless Podman stack and check its .NET and React images, then retry.");

            using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
            work.CancelAfter(TimeSpan.FromMinutes(3));
            var token = work.Token;
            // Reserve the workspace identity before touching disk, so a crash during prepare can be retried safely.
            if (record is null)
            {
                record = new(repo, node, Guid.NewGuid(), "");
                await Save(record, token);
            }
            var target = await workspace.Prepare(projectId, repo, record.Workspace, token);
            if (target is null) return State("WorkspaceUnavailable", "Prism could not open the isolated workspace for this project.");
            var access = new ManagedDeliveryWorkspace.Access(target, projectId, node, grant);
            var current = await workspace.FetchMain(access, null, token);
            if (current is null) return State("MainUnavailable", "Prism could not verify the repository's main branch. No code was published.");
            var files = ProjectStarter.Source(project);
            // Keep GitHub's initial README (including operator edits); the setup only adds application files.
            files.Remove("README.md");
            if (record.Commit != current)
            {
                var tree = await workspace.Local(target, ["ls-tree", "-r", "--name-only", current], token, 4096);
                if (tree != new RatingCodingPilot.CommandResult(0, "README.md") || (record.Basis.Length > 0 && current != record.Basis))
                    return State("RepositoryChanged", "Main is no longer the reviewed README-only baseline. Prism did not overwrite any files.");
                if (record.Commit is null)
                {
                    var check = await runner.VerifyManagedSource(files, token);
                    if (check.Status != "Passed") return State(check.Status, check.Message);
                    var tested = await runner.SaveManagedBaseline(target, current, record.Workspace, files, token);
                    if (tested is null) return State("WorkspaceUnavailable", "The tested starter commit could not be saved.");
                    record = record with { Basis = current, Commit = tested };
                    await Save(record, token);
                }
            }
            var commit = record.Commit!;
            var exact = await workspace.ReadFiles(target, commit, files.Keys, token);
            if (exact is null || files.Any(file => exact[file.Key] != file.Value))
                return State("SourceChanged", "The recorded commit no longer matches the tested starter. Nothing was overwritten.");

            // Recheck local target and the approval under the project lock, then use a compare-and-swap on the remote ref.
            using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var cancel = finish.Token;
            await using var transaction = await db.Database.BeginTransactionAsync(cancel);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '3s'", cancel);
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(cancel) is not [_])
                return Results.NotFound();
            await db.Entry(project).ReloadAsync(cancel);
            if (project.Version != approval.Version || SetupRepository(project) != repo || Journal(project)?.Delivery != record
                || !await db.ProjectMemberships.AnyAsync(item => item.ProjectId == projectId && item.UserId == db.WorkspaceUserId && item.CanManageProject, cancel))
                return SetupConflict("Project setup changed. Reload and review it again.");
            if (!await workspace.IsVerified(access, cancel)) return State("RepositoryAuthorization", "GitHub authorization changed. Reconnect it in Prism.");
            var observed = await workspace.Resolve(access, ManagedDeliveryWorkspace.Main, cancel);
            if (observed != commit && (observed != record.Basis || !await workspace.Publish(access, ManagedDeliveryWorkspace.Main, commit, record.Basis, cancel)))
                return State("VerifyPublication", "GitHub did not confirm the starter on main. Resume to check the exact commit before retrying.");
            project.StarterTemplate = ProjectStarter.DotNetReact;
            project.Version++;
            await Save(record with { Published = true }, cancel);
            await transaction.CommitAsync(cancel);
            var launched = preview.RequestPreparedStarter(project, exact, commit);
            return State("CodePublished", launched.State == "Starting" ? "Initial code and runner are ready. App preview is building the verified commit."
                : "Initial code is published. Open App preview to verify or start the runtime.", commit);

            async Task Save(DeliveryCheckpoint checkpoint, CancellationToken cancel)
            {
                journal = journal with { Delivery = checkpoint };
                project.Provisioning = JsonSerializer.Serialize(journal);
                await db.SaveChangesAsync(cancel);
            }
        }
        catch (Exception error) when (error is NpgsqlException or DbUpdateException or TimeoutException or OperationCanceledException
            or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return Results.Problem(statusCode: 503, title: "Setup was not fully confirmed. Reopen the project and resume; the existing project and confirmed steps are kept."); }
        finally { pilot.Slot.Release(); }
    }
}
