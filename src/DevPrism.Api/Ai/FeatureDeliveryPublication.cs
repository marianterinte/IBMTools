// Spec: Documentation V2.0/04-design-si-livrare.md. Review, explicit publication and merging of the tested delivery.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Reviews the verified diff and evidence without granting approval to publish or merge.</summary>
    private static Task<IResult> ReviewWizardChanges(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        IbmProfiles profiles, OpenCodeModelProbe model, RatingCodingPilot pilot, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is running. Try again when it finishes.");
            try
            {
                var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
                if (row is null) return Results.NotFound();
                var view = WizardView(row);
                if (view.Evidence is not { Run: { Status: "Passed", Commit: { } head }, Diff: { } diff } evidence
                    || profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return Conflict("The tested diff or IBM profile is not available.");
                var target = ReadWizardSnapshot(row);
                var reviewCriteria = string.Join('\n', view.Proposal.AcceptanceCriteria);
                if (target.Revision is { } revision)
                    reviewCriteria += "\nApproved adjustment feedback: " + revision.Feedback;
                var checks = evidence.Run.Message + "\n" + string.Join('\n', (evidence.Run.Output ?? "").Split('\n')
                    .Where(line => line.StartsWith("Prism: ", StringComparison.Ordinal)));
                var project = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct);
            var specs = await CurrentSpecs(db, projectId, ct);
            var review = await model.ReadFeatureReview(profile, expectedModel: null, diff,
                reviewCriteria, checks, ct, [.. ProjectCode.Guidance(project), .. SpecsGuidance(specs)], new(projectId, "Code review", featureId));
                if (review.Answer is not { } answer)
                    return Conflict($"IBM review was not available ({review.State}). You can still review the tested diff in Prism.");
                row.Evidence = JsonSerializer.Serialize(evidence with { Review = new(head, answer.Message) });
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                return Results.Ok(WizardView(row));
            }
            finally { pilot.Slot.Release(); }
        });

    /// <summary>Approves publication only for the displayed target and independently tested head.</summary>
    private static Task<IResult> PublishWizardDelivery(Guid projectId, Guid featureId, WizardPublish input, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, RatingCodingPilot pilot, GitHubAuthorization github, ILoggerFactory logs,
        TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved || !GitHubRepoReader.ValidCommit(input.Head) || !GitHubRepoReader.ValidCommit(input.Base))
            return Invalid("approved", "Approve the exact tested changes before publishing.");
        if (!await pilot.Slot.WaitAsync(TimeSpan.FromSeconds(25), ct))
            return Results.Problem(statusCode: 503, title: "The runner is still busy. This request did not publish anything. Try again when the active run finishes.");
        var started = false;
        try
        {
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            if (row is null) return Results.NotFound();
            if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
            var view = WizardView(row);
            if (view.Evidence is not { Run: { Status: "Passed", Commit: { } head }, Diff: { } diff } evidence
                || view.Base != input.Base || head != input.Head) return Conflict("The approved diff no longer matches the tested artifact.");
            if (row.State == "Published" && !input.SyncBoard && !view.RevisionPendingPublication) return Results.Ok(view);
            if (row.State is not ("ReadyToPublish" or "PublishPartial" or "PublishUnknown" or "Published")) return Conflict("There is no publishable result for this feature.");
            var target = ReadWizardSnapshot(row);
            var branch = WizardBranch(row.Id, target);
            if (view.Evidence.Run.Branch != (target.Revision?.LocalBranch ?? branch)) return Conflict("The tested branch changed. Review delivery again.");
            if (input.SyncBoard && view.RevisionPendingPublication) return Conflict("Publish the revised commit before updating the board.");
            var managed = await ReadManagedDeliveryProject(projectId, target, db, ct);
            if (target.ManagedWorkspace is not null && managed is null) return Conflict("The project's delivery workspace changed.");
            if (managed is not null && await runner.OpenManagedDelivery(managed, ct) is null) return MainReadProblem("RepositoryAuthorization");
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            if (!await WizardTargetCurrent(projectId, target, db, ct)) return Conflict("The delivery target or approved context changed.");
            var sync = await db.FeatureTrackerSync.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            var expectedIssue = view.Publication?.IssueUrl ?? sync?.IssueUrl;
            if (!input.SyncBoard && expectedIssue is null)
            {
                var linkedIssues = await LinkedGitHubIssues(projectId, featureId, db, ct);
                if (linkedIssues.Length > 1) return Conflict("This feature has more than one linked GitHub issue. Keep one before publishing.");
                expectedIssue = linkedIssues.SingleOrDefault();
                if (expectedIssue is not null && !expectedIssue.StartsWith($"https://github.com/{target.Repo}/issues/", StringComparison.OrdinalIgnoreCase))
                    return Conflict("The linked issue is in a different GitHub repository. Review the issue link and delivery repository before publishing.");
            }
            GitHubProjectRef? board = tracker is not null && TryWizardBoard(tracker, out var activeBoard) ? activeBoard : null;
            var boardGrant = input.SyncBoard && board is not null ? await ProjectEndpoints.BoardGrant(projectId, board, db, github, ct) : null;
            if (input.SyncBoard)
            {
                if (tracker?.AutoSync == true) return Conflict("The active board follows the Prism feature status. Use Tracker sync to refresh it.");
                if (board is null) return Conflict("Select an active GitHub Projects board before syncing the issue.");
                if ((target.Board.Length == 0 || input.BoardUrl is not null) && input.BoardUrl != board.Url)
                    return Conflict("Review the current board destination before syncing the issue.");
                if (target.Board.Length > 0 && !string.Equals(target.Board, board.Url, StringComparison.OrdinalIgnoreCase))
                    return Conflict("The active board differs from the saved delivery board. Restore the original board before syncing.");
                if (view.Publication?.PullRequest is not { } recorded || view.Publication.IssueUrl is null || recorded.Head != head
                    || (await runner.ReadDeliveredPull(projectId, target.Repo, branch, recorded.Number, ct, managed: managed)).Pull is not { } currentPull
                    || currentPull.Head != head || currentPull.State is not ("open" or "merged"))
                    return Conflict("The linked pull request is no longer open or merged at the tested commit.");
                if (input.BoardColumn != (currentPull.State == "merged" ? "Done" : "In Review"))
                    return Conflict("The PR state or approved board column changed. Review the board update again.");
                if (boardGrant?.CanWriteProjects != true)
                    return Conflict("Authorize GitHub Projects write access before updating the board.");
                if (tracker != await ProjectTrackerEndpoints.LoadActive(projectId, db, ct))
                    return Conflict("The board changed during verification. Review the destination again.");
            }
            else if (expectedIssue is null && sync?.LeaseUntil > clock.GetUtcNow())
                return Conflict("Wait for Tracker sync to confirm the issue before publishing code.");
            if (expectedIssue is not null && !expectedIssue.StartsWith($"https://github.com/{target.Repo}/issues/", StringComparison.OrdinalIgnoreCase)
                || expectedIssue is null && sync is { IssueAttempted: true } && !string.Equals(sync.Repository, target.Repo, StringComparison.OrdinalIgnoreCase))
                return Conflict("The saved issue or attempt belongs to another repository. Review the delivery settings.");
            if (await runner.ReadFeatureDiff(projectId, target.Repo, target.Base, head, ct, managed) != diff) return Conflict("The original tested diff could not be verified.");
            await using (var admission = await db.Database.BeginTransactionAsync(ct))
            {
                if (!await LockBriefProject(projectId, db, ct)) return Results.NotFound();
                if (!input.SyncBoard && await SpecsDeliveryProblem(projectId, evidence, db, ct) is { } regression) return regression;
                if (input.SyncBoard && target.Board.Length == 0 && board is not null && tracker is not null)
                    row.Snapshot = JsonSerializer.Serialize(target with { Board = board.Url, TrackerVersion = tracker.Version });
                row.State = input.SyncBoard ? "BoardUpdating" : "Publishing";
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                await admission.CommitAsync(ct);
            }
            started = true;
            // The persisted checkpoint survives browser disconnect. The existing broker verifies refs and reconciles prior writes.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var token = deadline.Token;
            DotNetReactBootstrap.DeliveryResult result;
            var lastConfirmed = view.Publication ?? (expectedIssue is null ? null : new DotNetReactBootstrap.DeliveryResult(
                "IssueLinked", "The delivery uses the linked GitHub issue.", IssueUrl: expectedIssue));
            var issueAttempted = sync?.IssueAttempted == true || row.Publication is not null && JsonSerializer.Deserialize<WizardPublication>(row.Publication)?.IssueAttempted == true;

            // Preserve the attempted write even if its HTTP response or the local clone is lost.
            async Task RecordIssueAttempt(bool attempted, CancellationToken cancel)
            {
                issueAttempted = attempted;
                row.Publication = JsonSerializer.Serialize(new WizardPublication(lastConfirmed ?? new("IssueUnconfirmed", "Issue creation has not been confirmed."),
                    view.BoardStatus, IssueAttempted: attempted));
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(cancel);
            }

            // Persist each receipt before the next remote step can time out or the app can be restarted.
            async Task SaveReceipt(DotNetReactBootstrap.DeliveryResult receipt, CancellationToken cancel)
            {
                lastConfirmed = receipt with { IssueUrl = receipt.IssueUrl ?? lastConfirmed?.IssueUrl,
                    BoardUrl = lastConfirmed?.BoardUrl, PullRequest = receipt.PullRequest ?? lastConfirmed?.PullRequest };
                row.Publication = JsonSerializer.Serialize(new WizardPublication(lastConfirmed, view.BoardStatus, IssueAttempted: issueAttempted));
                if (receipt.PullRequest is not null && receipt.IssueUrl is not null) row.State = "Published";
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(cancel);
            }
            if (input.SyncBoard)
            {
                var previous = view.Publication!;
                var access = managed is null ? null : await runner.OpenManagedDelivery(managed, token);
                var update = managed is not null && access is null
                    ? new DotNetReactBootstrap.DeliveryResult("RepositoryAuthorization", "Authorize the project's repository in Prism before syncing.")
                    : await runner.PrepareFeatureTask(projectId, target.Repo, featureId, view.Proposal, board!, boardGrant,
                        input.BoardColumn!, token, expectedIssue: previous.IssueUrl, provisionedCredential: access?.Grant.Value);
                result = update with { BranchUrl = previous.BranchUrl, PullRequest = previous.PullRequest };
            }
            else
                result = await runner.Deliver(projectId, row.Id, new(target.Repo, target.Base), branch, head, board,
                    null, token, view.Proposal, featureId, approvedBranch: WizardBranch(row.Id, target), setFeatureTodo: false,
                     progress: (stage, cancel) => SaveWizardStage(db, row, stage, clock, cancel), expectedIssue: expectedIssue,
                    publishCodeOnly: true, checkpoint: SaveReceipt, issueAttempted: issueAttempted, recordIssueAttempt: RecordIssueAttempt, managed: managed,
                      revision: target.Revision, reactModules: target.ReactModules, managedCodeStandard: target.ManagedCodeStandard);
            var confirmedCurrent = result.PullRequest is { } confirmed && confirmed.Head == head && result.IssueUrl is not null;
            result = result with { BranchUrl = result.BranchUrl ?? view.Publication?.BranchUrl, IssueUrl = result.IssueUrl ?? view.Publication?.IssueUrl,
                PullRequest = result.PullRequest ?? view.Publication?.PullRequest, BoardUrl = result.BoardUrl ?? view.Publication?.BoardUrl };
            if (result.Status == "MainMoved" && (view.State is "PublishUnknown" or "PublishPartial"))
                result = result with { Status = "DeliveryUnconfirmed", Message = "Main advanced after an unconfirmed publication. Check the original branch, issue and pull request before preparing another plan." };
            var observedStatus = view.BoardStatus;
            // Keep provider receipts even if the follow-up read is interrupted. The mutation response alone is not the final board observation.
            row.Publication = JsonSerializer.Serialize(new WizardPublication(result, observedStatus, IssueAttempted: issueAttempted));
            await db.SaveChangesAsync(token);
            if (result.IssueUrl is { } issue && input.SyncBoard)
            {
                var observed = await GitHubProjectsEndpoints.ObserveSelection(projectId, tracker!.Id, github, db, logs, token);
                var card = observed.Observation?.Board?.Items.FirstOrDefault(item => !item.DetailsUnavailable
                    && string.Equals(item.Url, issue, StringComparison.OrdinalIgnoreCase));
                observedStatus = card is null ? null : card.Status ?? "No status";
                if (!string.Equals(observedStatus, input.BoardColumn, StringComparison.OrdinalIgnoreCase))
                    result = result with { Status = "BoardUnconfirmed", Message = result.Status == "IssueConfirmed"
                        ? "GitHub accepted the update, but the board read did not confirm the requested column." : result.Message };
            }
            row.Publication = JsonSerializer.Serialize(new WizardPublication(result, observedStatus, IssueAttempted: issueAttempted));
            row.State = result.Status switch
            {
                "MainMoved" when target.Revision?.Pull is null => "NeedsNewPlan",
                _ when confirmedCurrent => "Published",
                "DeliveryUnconfirmed" or "PushUnconfirmed" or "IssueUnconfirmed" or "PullUnconfirmed" => "PublishUnknown",
                _ => "PublishPartial",
            };
            row.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(token);
            return Results.Ok(WizardView(row));
        }
        finally
        {
            // If the provider outcome is unknown, surface it and require a reconciled retry instead of leaving a spinner.
            try
            {
                using var recover = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                if (started) await db.FeatureDeliveryPlans.Where(item => item.ProjectId == projectId && item.FeatureId == featureId && WizardPublicationStates.Contains(item.State))
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, input.SyncBoard ? "Published" : "PublishUnknown")
                        .SetProperty(item => item.UpdatedAt, clock.GetUtcNow()), recover.Token);
            }
            catch (Exception error) when (error is Npgsql.NpgsqlException or OperationCanceledException or TimeoutException) { }
            finally { pilot.Slot.Release(); }
        }
    });

    /// <summary>Merges only a confirmed PR at the exact tested and reviewed head, subject to GitHub policy.</summary>
    private static Task<IResult> MergeWizardDelivery(Guid projectId, Guid featureId, WizardMerge input, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, RatingCodingPilot pilot, DishRatingPreview preview, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || input.Number <= 0 || !GitHubRepoReader.ValidCommit(input.Head) || !GitHubRepoReader.ValidCommit(input.Base))
                return Invalid("approved", "Confirm the reviewed PR and commit IDs before merging.");
            if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is running. Try again when it finishes.");
            try
            {
                var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
                if (row is null) return Results.NotFound();
                if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
                var current = WizardView(row);
                if (current.RevisionPendingPublication || current.State is not ("Published" or "PublishPartial") || current.Publication?.PullRequest is not { } pull
                    || current.Evidence is not { Run: { Status: "Passed", Commit: { } tested }, Diff: { } diff } evidence
                    || pull.Number != input.Number || pull.Head != tested || pull.Head != input.Head
                    || pull.Base != current.Base || pull.Base != input.Base) return Conflict("Review the currently tested PR commit before merging.");
                if (pull.Merged) return Results.Ok(current);
                var target = ReadWizardSnapshot(row);
                var managed = await ReadManagedDeliveryProject(projectId, target, db, ct);
                if (!await WizardTargetCurrent(projectId, target, db, ct) || target.ManagedWorkspace is not null && managed is null)
                    return Conflict("The reviewed delivery context changed.");
                if (managed is not null && await runner.OpenManagedDelivery(managed, ct) is null) return MainReadProblem("RepositoryAuthorization");
                if (await runner.ReadFeatureDiff(projectId, current.Repository, current.Base, tested, ct, managed) != diff)
                    return Conflict("The original tested diff could not be verified.");
                await using var admission = await db.Database.BeginTransactionAsync(ct);
                if (!await LockBriefProject(projectId, db, ct)) return Results.NotFound();
                if (await SpecsDeliveryProblem(projectId, evidence, db, ct) is { } regression) return regression;
                DotNetReactBootstrap.PullRequest? merged;
                try { merged = await runner.MergeFeature(projectId, current.Repository, WizardBranch(row.Id, target), pull, ct, managed); }
                catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or IOException or OperationCanceledException or JsonException))
                { return Conflict("GitHub did not confirm the merge. Read the current PR before trying again."); }
                if (merged is not { Merged: true }) return Conflict("Merge was not confirmed. Check the PR head, main, and GitHub requirements.");
                row.Publication = JsonSerializer.Serialize(new WizardPublication(current.Publication! with { PullRequest = merged }, current.BoardStatus));
                row.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                await admission.CommitAsync(ct);
                if (managed is null) preview.RestartFromMain(projectId, current.Repository, afterMerge: true);
                return Results.Ok(WizardView(row));
            }
            finally { pilot.Slot.Release(); }
        });
}
