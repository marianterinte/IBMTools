// ADR-41. Run the exact tested local commit before publication or the verified PR head before merge.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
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
        await FeatureExists(projectId, featureId, db, ct) ? Results.Ok(await preview.ReadBranch(projectId, featureId, ct)) : Results.NotFound());

    private static Task<IResult> StopBranchPreview(Guid projectId, Guid featureId, DevPrismDbContext db,
        IConfiguration config, DishRatingPreview preview, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
        await FeatureExists(projectId, featureId, db, ct) ? BranchReceipt(preview.RequestBranch(projectId, featureId, null)) : Results.NotFound());

    /// <summary>Accepts only the persisted tested head. A published delivery still requires an open PR at that head.</summary>
    private static Task<IResult> StartBranchPreview(Guid projectId, Guid featureId, TestedBranchPreview input, DevPrismDbContext db,
        IConfiguration config, DotNetReactBootstrap runner, DishRatingPreview preview, CancellationToken ct) =>
        InProject(projectId, db, config, ct, async () =>
        {
            if (input.Number is <= 0 || !GitHubRepoReader.ValidCommit(input.Head))
                return Invalid("head", "Select the tested commit and, if published, its linked pull request.");
            var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            if (row is null) return Results.NotFound();
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            var delivery = WizardView(row);
            if (delivery is not { Evidence: { Run: { Status: "Passed", Branch: { } branch, Commit: { } tested }, Diff: not null } } || input.Head != tested
                || !DotNetReactBootstrap.ValidPublishBranch(branch) || !preview.CanRestartFromMain(projectId, delivery.Repository)
                || !string.Equals(await Repository(projectId, db, ct), delivery.Repository, StringComparison.OrdinalIgnoreCase))
                return Conflict("Select the current tested commit on the configured demo repository.");
            var local = delivery.Publication?.PullRequest is null;
            if (local)
            {
                if (input.Number is not null || delivery.State is not ("ReadyToPublish" or "PublishPartial" or "PublishUnknown"))
                    return Conflict("There is no tested local delivery to preview.");
                if (branch != WizardBranch(row.Id, ReadWizardSnapshot(row)))
                    return Conflict("The tested branch differs from the saved feature plan.");
                if (!runner.IsFeatureConfigured(projectId, delivery.Repository))
                    return Conflict("The configured local delivery clone is unavailable.");
            }
            else
            {
                if (delivery.State is not ("Published" or "PublishPartial") || delivery.Publication?.PullRequest is not { Merged: false } pr
                    || pr.Number != input.Number || pr.Head != tested)
                    return Conflict("Select the tested commit of the linked open pull request.");
                var remote = await runner.ReadDeliveredPull(projectId, delivery.Repository, branch, pr.Number, ct);
                if (remote.Pull is not { State: "open" } live || live.Head != tested)
                    return Conflict("GitHub could not confirm this open pull request at the tested commit. Refresh the PR before starting a preview.");
            }
            if (!await db.FeatureDeliveryPlans.AnyAsync(item => item.ProjectId == projectId && item.Id == row.Id
                && item.FeatureId == featureId && item.UpdatedAt == row.UpdatedAt, ct))
                return Conflict("Delivery changed during verification. Refresh the feature before starting a preview.");
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            return BranchReceipt(preview.RequestBranch(projectId, featureId, new(delivery.Repository, branch, tested, local)));
        });

    private static Task<bool> FeatureExists(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct) =>
        db.Features.AnyAsync(item => item.ProjectId == projectId && item.Id == featureId, ct);

    private static IResult BranchReceipt(DishRatingPreview.Status status) => status.State is "NotConfigured" or "Busy"
        ? Conflict(status.Message) : Results.Accepted(value: status);

    internal sealed record TestedBranchPreview(int? Number, string? Head);
}
