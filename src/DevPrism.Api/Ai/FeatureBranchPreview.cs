// ADR-41. Run the exact tested local commit before publication or the verified PR head before merge.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static FeatureDeliveryRecords;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Separates status from explicit launches and stops of the review runtime.</summary>
    private static void MapFeatureBranchPreview(RouteGroupBuilder project)
    {
        var preview = project.MapGroup("/features/{featureId:guid}/delivery/branch-preview");
        preview.MapGet("", ReadBranchPreview).Produces<DishRatingPreview.Status>().Produces(404).ProducesProblem(503);
        preview.MapPost("/start", StartBranchPreview).WorkstationOnly().Produces<DishRatingPreview.Status>(202)
            .ProducesValidationProblem().Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        preview.MapPost("/stop", StopBranchPreview).WorkstationOnly().Produces<DishRatingPreview.Status>(202)
            .Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
    }

    private static Task<IResult> ReadBranchPreview(Guid projectId, Guid featureId, DevPrismDbContext db,
        IConfiguration config, DishRatingPreview preview, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
        await FeaturePreviewProject(projectId, featureId, db, ct) is { } project
            ? Results.Ok(await preview.ReadBranch(project, featureId, ct)) : Results.NotFound());

    private static Task<IResult> StopBranchPreview(Guid projectId, Guid featureId, DevPrismDbContext db,
        IConfiguration config, DishRatingPreview preview, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
        await WithBranchPreviewProjectLock(db, ct, async () =>
            await FeaturePreviewProject(projectId, featureId, db, ct, lockProject: true) is { } project
                ? BranchReceipt(preview.RequestBranch(project, featureId)) : Results.NotFound()));

    /// <summary>Accepts only the persisted tested head. A published delivery still requires an open PR at that head.</summary>
    private static Task<IResult> StartBranchPreview(Guid projectId, Guid featureId, TestedBranchPreview input, DevPrismDbContext db,
        IConfiguration config, DotNetReactBootstrap runner, DishRatingPreview preview, RatingCodingPilot pilot, CancellationToken ct) =>
        InProject(projectId, db, config, ct, async () =>
        {
            if (input.Number is <= 0 || !GitHubRepoReader.ValidCommit(input.Head))
                return Invalid("head", "Select the tested commit and, if published, its linked pull request.");
            if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is running. Try again when it finishes.");
            try { return await StartTestedBranchPreview(projectId, featureId, input, db, runner, preview, ct); }
            finally { pilot.Slot.Release(); }
        });

    private static async Task<IResult> StartTestedBranchPreview(Guid projectId, Guid featureId, TestedBranchPreview input,
        DevPrismDbContext db, DotNetReactBootstrap runner, DishRatingPreview preview, CancellationToken ct)
    {
        var project = await FeaturePreviewProject(projectId, featureId, db, ct);
        if (project is null) return Results.NotFound();
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        if (row is null) return Results.NotFound();
        if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
        var delivery = WizardView(row);
        var target = ReadWizardSnapshot(row);
        var publishedBranch = WizardBranch(row.Id, target);
        if (delivery is not { Evidence: { Run: { Status: "Passed", Branch: { } branch, Commit: { } tested }, Diff: not null } } || input.Head != tested
            || !DotNetReactBootstrap.ValidPublishBranch(branch) || branch != (target.Revision?.LocalBranch ?? publishedBranch)
            || !string.Equals(GitHubRepoRef.Parse(project.GitHubRepository), delivery.Repository, StringComparison.OrdinalIgnoreCase))
            return Conflict("Select the current tested commit on this project's configured repository.");
        var managed = target.ManagedWorkspace is not null;
        if (managed)
        {
            if (ProjectEndpoints.ManagedSource(project)?.Workspace != target.ManagedWorkspace || !runner.CanRunManaged(project)
                || !preview.CanBuildStarter(projectId))
                return Conflict("The managed delivery workspace or offline Podman profile is unavailable on this workstation.");
        }
        else if (!preview.CanRestartFromMain(projectId, delivery.Repository))
            return Conflict("Select the current tested commit on the configured demo repository.");

        var pull = delivery.Publication?.PullRequest;
        // A tested adjustment can still have its earlier PR attached; preview it locally until it is published.
        var local = pull is null || input.Number is null && delivery.RevisionPendingPublication && pull is { Merged: false }
            && pull.Head == target.Revision?.Head && pull.Head != tested;
        if (local)
        {
            if (input.Number is not null || delivery.State is not ("ReadyToPublish" or "PublishPartial" or "PublishUnknown"))
                return Conflict("There is no tested local delivery to preview.");
            if (!managed && !runner.IsFeatureConfigured(projectId, delivery.Repository))
                return Conflict("The configured local delivery clone is unavailable.");
        }
        else
        {
            if (delivery.State is not ("Published" or "PublishPartial") || pull is not { Merged: false }
                || pull.Number != input.Number || pull.Head != tested || pull.Url != $"https://github.com/{delivery.Repository}/pull/{pull.Number}")
                return Conflict("Select the tested commit of the linked open pull request.");
            if (!managed)
            {
                var remote = await runner.ReadDeliveredPull(projectId, delivery.Repository, publishedBranch, pull.Number, ct);
                if (remote.Pull is not { State: "open" } live || live.Number != pull.Number || live.Head != tested) return PreviewPullChanged();
            }
        }

        var previewBranch = local ? branch : publishedBranch;
        DishRatingPreview.PreparedStarter? prepared = null;
        if (managed)
        {
            var source = await runner.ReadManagedFeaturePreview(project, delivery.Repository, previewBranch, tested, input.Number, ct);
            if (source is not { Status: "Ready", Commit: { } commit, Excerpts: { } files } || commit != tested)
                return source.Status switch
                {
                    "RepositoryAuthorization" => MainReadProblem(source.Status),
                    "PullChanged" => PreviewPullChanged(),
                    "BranchChanged" => Conflict("The local branch no longer points to the tested commit. Refresh the feature delivery."),
                    _ => Conflict("The tested starter source could not be verified in this project's managed workspace."),
                };
            prepared = new(files.ToDictionary(file => file.Path, file => file.Text), commit);
        }

        // Check the project and the delivery again after the provider/object-store reads, before queuing Podman work.
        return await WithBranchPreviewProjectLock(db, ct, async () =>
        {
            if (await FeaturePreviewProject(projectId, featureId, db, ct, lockProject: true) is not { } current) return Results.NotFound();
            if (current.Version != project.Version || current.Provisioning != project.Provisioning
                || current.GitHubRepository != project.GitHubRepository || current.StarterTemplate != project.StarterTemplate)
                return Conflict("Project settings changed during verification. Refresh the feature before starting a preview.");
            if (!await db.FeatureDeliveryPlans.AnyAsync(item => item.ProjectId == projectId && item.Id == row.Id
                && item.FeatureId == featureId && item.UpdatedAt == row.UpdatedAt && item.State == row.State, ct))
                return Conflict("Delivery changed during verification. Refresh the feature before starting a preview.");
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            return BranchReceipt(prepared is null
                ? preview.RequestBranch(current, featureId, source: new(delivery.Repository, previewBranch, tested, local))
                : preview.RequestBranch(current, featureId, prepared: prepared));
        });
    }

    private static IResult PreviewPullChanged() =>
        Conflict("GitHub could not confirm this open pull request at the tested commit. Refresh the PR before starting a preview.");

    private static async Task<ProjectRecord?> FeaturePreviewProject(Guid projectId, Guid featureId, DevPrismDbContext db,
        CancellationToken ct, bool lockProject = false)
    {
        var project = lockProject
            ? (await db.Projects.FromSqlInterpolated($"SELECT * FROM projects WHERE id = {projectId} FOR SHARE").AsNoTracking().ToListAsync(ct)).SingleOrDefault()
            : await db.Projects.AsNoTracking().SingleOrDefaultAsync(item => item.Id == projectId, ct);
        return project is not null && await db.Features.AnyAsync(item => item.ProjectId == projectId && item.Id == featureId, ct)
            ? project : null;
    }

    private static async Task<IResult> WithBranchPreviewProjectLock(DevPrismDbContext db, CancellationToken ct, Func<Task<IResult>> action)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '3s'", ct);
            return await action();
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        { return Conflict("Another project operation is in progress. Try again."); }
    }

    private static IResult BranchReceipt(DishRatingPreview.Status status) => status.State is "NotConfigured" or "Busy"
        ? Conflict(status.Message) : Results.Accepted(value: status);

    internal sealed record TestedBranchPreview(int? Number, string? Head);
}
