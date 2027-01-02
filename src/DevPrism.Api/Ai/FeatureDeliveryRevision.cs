// Spec: Documentation V2.0/04-design-si-livrare.md and ADR-08. Queue an explicitly requested adjustment to the currently tested delivery.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Archives the tested artifact and accepts feedback for local implementation only, preserving its linked PR and issue.</summary>
    private static Task<IResult> QueueWizardRevision(Guid projectId, Guid featureId, WizardRevise input,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap runner, RatingCodingPilot pilot, IbmProfiles profiles, GitHubRepoReader reader,
        TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var feedback = input.Feedback?.Trim();
        if (!input.Approved || !GitHubRepoReader.ValidCommit(input.Base) || !GitHubRepoReader.ValidCommit(input.Head))
            return Invalid("approved", "Approve an adjustment to the exact tested commit.");
        if (feedback is not { Length: > 0 and <= 2200 } || feedback.Any(ch => char.IsControl(ch) && ch is not ('\t' or '\r' or '\n'))
            || Sensitive(feedback)) return Invalid("feedback", "Enter adjustment feedback up to 2,200 characters without credentials.");
        // This is the same slot used by the local worker, Publish, Reconcile and Merge.
        if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is running. Try again when it finishes.");
        try
        {
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            if (row is null) return Results.NotFound();
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            var target = ReadWizardSnapshot(row);
            if (target.Base == input.Base && target.Revision is { } queued && queued.Head == input.Head && queued.Feedback == feedback
                && (row.State == "Queued" || WizardImplementationStates.Contains(row.State))) return AcceptedWizard(projectId, featureId);
            var view = WizardView(row);
            var replace = view.CanReplaceRevision ? target.Revision : null;
            var historyId = Guid.NewGuid();
            var evidence = view.Evidence;
            if (replace is not null)
            {
                var source = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId
                    && item.Id == replace.SourceEvidenceId && item.FeatureId == null && item.State == "Superseded", ct);
                if (source is null || ReadWizardSnapshot(source).BriefFeatureId != featureId) return Conflict("The prior tested delivery could not be recovered.");
                evidence = WizardView(source).Evidence;
            }
            if (!(view.CanRequestRevision || replace is not null) || view.Base != input.Base
                || evidence is not { Run: { Status: "Passed", Commit: { } head }, Diff: { } diff } || head != input.Head)
                return Conflict("Review the current tested changes before requesting an adjustment.");
            if (!await WizardTargetCurrent(projectId, target, db, ct) || !await CodeRulesCurrent(projectId, target, db, ct))
                return Conflict("The approved delivery context changed. The tested changes were not adjusted.");
            var managed = await ReadManagedDeliveryProject(projectId, target, db, ct);
            if (!(target.ManagedWorkspace is null ? runner.IsFeatureConfigured(projectId, target.Repo) : managed is not null && runner.CanRunManaged(managed)))
                return RunnerProfileRequired();
            if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile || profile.PrepareTest(out var credential) != TestState.Ready
                || credential?.ModelId != target.Model) return Conflict("The saved OpenCode model is no longer available.");
            if (Sensitive(feedback, credential.ApiKey)) return Invalid("feedback", "Remove credentials from the adjustment feedback.");
            if (!await runner.IsFeatureRunnerReady(ct, managed is not null)) return Results.Problem(statusCode: 503, title: DotNetReactBootstrap.StartRunner);
            if (managed is not null && await runner.OpenManagedDelivery(managed, ct) is null) return MainReadProblem("RepositoryAuthorization");
            if (await runner.ReadFeatureDiff(projectId, target.Repo, target.Base, head, ct, managed) != diff)
                return Conflict("The original tested diff could not be verified on this workstation.");
            var pull = view.Publication?.PullRequest;
            if (pull is not null && ((await runner.ReadDeliveredPull(projectId, target.Repo, WizardBranch(row.Id, target), pull.Number, ct, verifyMain: true, managed: managed)).Pull
                is not { State: "open" } live || live.Head != head || live.Base != target.Base || live.CurrentMain != target.Base))
                return Conflict("GitHub could not confirm the same open PR, tested head and main commit. Read the current PR before requesting an adjustment.");
            if (pull is null)
            {
                var main = managed is null ? await reader.CheckMain(target.Repo, ct) : await runner.ReadManagedMain(managed, null, ct);
                if (main.Status != "Ready") return MainReadProblem(main.Status);
                if (main.Commit != target.Base) return Conflict(DotNetReactBootstrap.MainMoved);
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await LockBriefProject(projectId, db, ct)) return Results.NotFound();
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            if (!await WizardTargetCurrent(projectId, target, db, ct) || !await CodeRulesCurrent(projectId, target, db, ct))
                return Conflict("The approved delivery context changed while checking the tested changes.");
            var snapshot = JsonSerializer.Serialize(target with
            {
                Revision = new(Guid.NewGuid(), head, feedback, pull, replace?.SourceEvidenceId ?? historyId), ApprovedBy = db.WorkspaceUserId,
                ReactModules = managed is not null, ManagedCodeStandard = managed is not null, SpecsRevision = (await CurrentSpecs(db, projectId, ct))?.Revision,
            });
            var updated = await db.FeatureDeliveryPlans.Where(item => item.ProjectId == projectId && item.Id == row.Id
                && item.State == row.State && item.UpdatedAt == row.UpdatedAt)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Snapshot, snapshot).SetProperty(item => item.State, "Queued")
                    .SetProperty(item => item.Evidence, (string?)null).SetProperty(item => item.Candidate, (string?)null)
                    .SetProperty(item => item.UpdatedAt, clock.GetUtcNow()), ct);
            if (updated != 1) return Conflict("The delivery state changed. Refresh before requesting an adjustment.");
            db.FeatureDeliveryPlans.Add(new()
            {
                Id = historyId, ProjectId = projectId, State = "Superseded", UpdatedAt = row.UpdatedAt,
                Snapshot = JsonSerializer.Serialize(target with { BriefFeatureId = featureId, Branch = WizardBranch(row.Id, target) }), ApprovedPlan = row.ApprovedPlan,
                Evidence = row.Evidence, Publication = row.Publication,
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return AcceptedWizard(projectId, featureId);
        }
        finally { pilot.Slot.Release(); }
    });
}
