// Spec: Documentation V2.0/04-design-si-livrare.md. Read-only reconciliation of an attempted publication.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Recovers confirmed identities on the original repository without pushing or creating GitHub records.</summary>
    private static Task<IResult> ReconcileWizardDelivery(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        DotNetReactBootstrap runner, RatingCodingPilot pilot, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is running.");
        try
        {
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            if (row is null) return Results.NotFound();
            var current = WizardView(row);
            if (current.State is not ("PublishUnknown" or "PublishPartial")
                && !(current.State == "NeedsNewPlan" && current.Publication?.BranchUrl is not null))
                return Conflict("There is no incomplete publication to verify.");
            if (current.Evidence?.Run is not { Status: "Passed", Commit: { } head })
                return Conflict("There is no incomplete publication to verify.");
            var target = ReadWizardSnapshot(row);
            var managed = await ReadManagedDeliveryProject(projectId, target, db, ct);
            if (target.ManagedWorkspace is not null && managed is null) return Conflict("The project's delivery workspace changed.");
            if (managed is not null && await runner.OpenManagedDelivery(managed, ct) is null) return MainReadProblem("RepositoryAuthorization");
            var issue = current.Publication?.IssueUrl ?? await db.FeatureTrackerSync.Where(item => item.ProjectId == projectId && item.FeatureId == featureId)
                .Select(item => item.IssueUrl).SingleOrDefaultAsync(ct);
            if (issue is null)
            {
                var linked = await LinkedGitHubIssues(projectId, featureId, db, ct);
                if (linked.Length > 1) return Conflict("This feature has multiple linked issues. Resolve the issue link before verifying publication.");
                issue = linked.SingleOrDefault();
            }
            var branch = WizardBranch(row.Id, target);
            var result = await runner.Deliver(projectId, row.Id, new(current.Repository, current.Base), branch, head, null, null, ct,
                current.Proposal, featureId, approvedBranch: branch, setFeatureTodo: false,
                expectedIssue: issue, publishCodeOnly: true, reconcileOnly: true, managed: managed, revision: target.Revision,
                 reactModules: target.ReactModules, managedCodeStandard: target.ManagedCodeStandard);
            var confirmedCurrent = result is { Status: "Delivered", PullRequest: { } pull, IssueUrl: not null } && pull.Head == head;
            result = result with { BranchUrl = result.BranchUrl ?? current.Publication?.BranchUrl,
                IssueUrl = result.IssueUrl ?? current.Publication?.IssueUrl, PullRequest = result.PullRequest ?? current.Publication?.PullRequest,
                BoardUrl = current.Publication?.BoardUrl };
            var saved = row.Publication is null ? null : JsonSerializer.Deserialize<WizardPublication>(row.Publication);
            row.Publication = JsonSerializer.Serialize(new WizardPublication(result, current.BoardStatus, saved?.BriefApproval, saved?.IssueAttempted == true));
            if (confirmedCurrent) row.State = "Published";
            row.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return Results.Ok(WizardView(row));
        }
        finally { pilot.Slot.Release(); }
    });

    /// <summary>Returns up to two distinct issue links so ambiguous associations are never selected implicitly.</summary>
    private static Task<string[]> LinkedGitHubIssues(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct) =>
        db.FeatureBoardLinks.AsNoTracking().Where(link => link.ProjectId == projectId && link.FeatureId == featureId
            && link.SourceUrl != null && link.SourceUrl.StartsWith("https://github.com/") && link.SourceUrl.Contains("/issues/"))
            .Select(link => link.SourceUrl!).Distinct().Take(2).ToArrayAsync(ct);
}
