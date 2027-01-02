// Spec: Documentation V2.0/04-design-si-livrare.md. Durable implementation approval and retry for saved features.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Saves one exact edited plan and durably schedules isolated implementation.</summary>
    private static Task<IResult> QueueWizardPlan(Guid projectId, Guid planId, WizardExecute input, HttpContext context, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, IbmProfiles profiles, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || input.Proposal is null) return Invalid("approved", "Review and approve the plan before executing.");
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Id == planId, ct);
            if (row is null) return Results.NotFound();
            var approved = JsonSerializer.Serialize(input.Proposal);
            if (row.FeatureId is { } existing) return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, existing) : Conflict("A different version of this plan already ran.");
            var target = ReadWizardSnapshot(row);
            if (target.PenpotContext is not null && !context.User.IsInRole(WorkspaceAccess.Manager)) return Results.StatusCode(403);
            if (row.State == "Adopted" && target.BriefFeatureId is { } adopted)
                return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, adopted) : Conflict("A different version of this plan already ran.");
            if (row.State != "Draft") return Conflict("This proposal cannot be executed here.");
            if (clock.GetUtcNow() - row.UpdatedAt > TimeSpan.FromMinutes(30)) return Conflict("This plan expired. Use Review plan to refresh it.");
            var profile = profiles.Find(IbmProfiles.CodingAgents);
            if (profile is null) return Conflict("The IBM model is no longer available.");
            profile.PrepareTest(out var credential);
            if (credential is null || credential.ModelId != target.Model) return Conflict("The IBM profile changed. Refresh the plan.");
            if (target.ManualBrief ? !ValidManualBrief(input.Proposal, credential.ApiKey, target.ExistingRecordVersion is not null)
                : !ValidProposal(input.Proposal, credential.ApiKey))
                return Invalid("proposal", "Use valid brief text and single-line criteria without credentials.");
            if (WizardPlanStructureChanged(input.Proposal, target.Proposal)) return Invalid("proposal", "Only the reviewed title, description, criteria and assumptions may be edited.");
            if (target.BriefFeatureId is not null && approved != JsonSerializer.Serialize(target.Proposal))
                return Conflict("Implementation must use the accepted brief for this existing feature.");
            var project = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct);
            var managed = target.ManagedWorkspace is not null;
            if (!(managed ? ProjectEndpoints.ManagedSource(project)?.Workspace == target.ManagedWorkspace && runner.CanRunManaged(project)
                : runner.IsFeatureConfigured(projectId, target.Repo)) || !await runner.IsFeatureRunnerReady(ct, managed))
                return Results.Problem(statusCode: 503, title: DotNetReactBootstrap.StartRunner);
            if (managed)
            {
                var source = await runner.ReadManagedMain(project, target.Base, ct);
                if (source.Status != "Ready") return source.Status == "Changed" ? Conflict(DotNetReactBootstrap.MainMoved) : MainReadProblem(source.Status);
            }
            else if (await runner.CheckFeatureBase(target.Repo, target.Base, ct) is { } baseProblem) return Conflict(baseProblem.Message);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Re-read under the project lock so simultaneous submissions cannot both insert a feature.
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
                return Results.NotFound();
            await db.Entry(row).ReloadAsync(ct);
            if (db.Entry(row).State == EntityState.Detached) return Results.NotFound();
            if (row.FeatureId is { } concurrent) return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, concurrent) : Conflict("A different version of this plan already ran.");
            if (row.State == "Adopted" && target.BriefFeatureId is { } accepted)
                return SameApproval(row.ApprovedPlan, approved) ? AcceptedWizard(projectId, accepted) : Conflict("A different version of this plan already ran.");
            if (!await WizardTargetCurrent(projectId, target, db, ct) || !await CodeRulesCurrent(projectId, target, db, ct))
                return Conflict("Project context or Code rules changed. Refresh the plan and review again.");
            if (!await SpecsCurrent(projectId, target.SpecsRevision, db, ct)) return Conflict("Project Specs changed. Refresh the plan and review again.");
            if (managed) row.Snapshot = JsonSerializer.Serialize(target with { ApprovedBy = db.WorkspaceUserId });
            if (target.BriefFeatureId is { } briefId)
            {
                if (!await FeatureWorkIsOpen(projectId, briefId, db, ct)) return ClosedFeature();
                if (target.PenpotContext is { Design: not null } design)
                {
                    var locked = await db.Database.SqlQuery<Guid>($"""
                        SELECT id FROM features WHERE project_id = {projectId} AND id = {briefId}
                            AND design_operation_id IS NOT DISTINCT FROM {design.VisualOperation} AND done_at IS NULL AND archived_at IS NULL FOR UPDATE
                        """).ToArrayAsync(ct);
                    if (locked.Length != 1) return Conflict("The attached Penpot design changed. Return to the brief and review a fresh snapshot.");
                }
                var brief = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == briefId, ct);
                if (target is { ExistingRecordVersion: { } version, PreviousRevision: null })
                {
                    if (brief is not null || !await db.Features.AnyAsync(item => item.ProjectId == projectId && item.Id == briefId && item.Version == version, ct)
                        || await db.ChatPlanReceipts.AnyAsync(item => item.ProjectId == projectId && item.FeatureId == briefId, ct))
                        return Conflict("This feature changed or has another delivery. Open it again before implementing.");
                    row.FeatureId = briefId;
                    row.ApprovedPlan = approved;
                    row.State = "Queued";
                    row.UpdatedAt = clock.GetUtcNow();
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return AcceptedWizard(projectId, briefId);
                }
                if (brief is null || !CanRefreshExistingPlan(brief) || brief.UpdatedAt != target.PreviousRevision)
                    return Conflict("This feature's delivery changed. Open it again before preparing a new plan.");
                var previous = ReadWizardSnapshot(brief) with { BriefFeatureId = briefId };
                db.FeatureDeliveryPlans.Add(new() { Id = Guid.NewGuid(), ProjectId = projectId, Snapshot = JsonSerializer.Serialize(previous),
                    ApprovedPlan = brief.ApprovedPlan, Evidence = brief.Evidence, Publication = brief.Publication,
                    State = "Superseded", UpdatedAt = brief.UpdatedAt });
                brief.Snapshot = previous.DesignPreview is null ? row.Snapshot
                    : JsonSerializer.Serialize(target with { DesignPreview = previous.DesignPreview, ApprovedBy = managed ? db.WorkspaceUserId : null });
                brief.ApprovedPlan = approved;
                brief.Evidence = null;
                brief.Candidate = null;
                brief.State = "Queued";
                brief.UpdatedAt = clock.GetUtcNow();
                row.State = "Adopted";
                row.ApprovedPlan = approved;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return AcceptedWizard(projectId, briefId);
            }
            var key = FeatureKey(input.Proposal.Title);
            key = (key.Length == 0 ? "work-item" : key[..Math.Min(key.Length, 60)].TrimEnd('-')) + "-" + planId.ToString("N")[..12];
            if (FeatureEndpoints.Validate(projectId, new(key, input.Proposal.Title, input.Proposal.Description, input.Proposal.Kind), clock, out var feature) is { } error) return error;
            feature!.CreatedBy = db.WorkspaceUserId;
            db.Features.Add(feature);
            await FeatureTrackerSync.Queue(feature, db, clock, ct);
            row.FeatureId = feature!.Id;
            row.ApprovedPlan = approved;
            row.State = "Queued";
            row.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await db.DevelopmentUsage.Where(item => item.ProjectId == projectId && item.CorrelationId == planId
                && item.Operation == "Feature planning" && item.FeatureId == null)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.FeatureId, feature.Id), ct);
            await transaction.CommitAsync(ct);
            return AcceptedWizard(projectId, feature.Id);
        });

    /// <summary>Compares normalized approved content even if PostgreSQL has reformatted the JSON.</summary>
    private static bool SameApproval(string? stored, string proposed) => stored is not null
        && JsonSerializer.Serialize(JsonSerializer.Deserialize<PlanningProposal>(stored)) == proposed;

    /// <summary>Prevents client edits to the internal task graph and workflow kind.</summary>
    private static bool WizardPlanStructureChanged(PlanningProposal edited, PlanningProposal original) => edited.Kind != original.Kind
        || JsonSerializer.Serialize(edited.Tasks) != JsonSerializer.Serialize(original.Tasks);

    /// <summary>Requeues an interrupted local attempt without creating a second feature or publishing anything.</summary>
    private static Task<IResult> ResumeWizardDelivery(Guid projectId, Guid featureId, WizardResume input, HttpContext context, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, GitHubRepoReader reader, IbmProfiles profiles, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved || !GitHubRepoReader.ValidCommit(input.Base)) return Invalid("approved", "Confirm the approved base before resuming.");
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        if (row is null) return Results.NotFound();
        if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
        var target = ReadWizardSnapshot(row);
        if ((target.PenpotContext is not null || target.Revision is not null) && !context.User.IsInRole(WorkspaceAccess.Manager)) return Results.StatusCode(403);
        if (target.Base != input.Base) return Conflict("The approved base changed. Refresh this feature.");
        if (!await WizardTargetCurrent(projectId, target, db, ct) || !await CodeRulesCurrent(projectId, target, db, ct))
            return Conflict("Project context or Code rules changed. Review a fresh plan for this feature.");
        if (row.State == "Queued" || WizardImplementationStates.Contains(row.State)) return AcceptedWizard(projectId, featureId);
        if (row.State != "Interrupted" && !CanRetryWizard(WizardView(row))) return Conflict("This implementation needs a fresh plan or a verified result.");
        var managed = target.ManagedWorkspace is not null;
        var project = managed ? await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct) : null;
        if (project is not null && (ProjectEndpoints.ManagedSource(project)?.Workspace != target.ManagedWorkspace || !runner.CanRunManaged(project)))
            return RunnerProfileRequired();
        if (!await runner.IsFeatureRunnerReady(ct, managed)) return Results.Problem(statusCode: 503, title: DotNetReactBootstrap.StartRunner);
        if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile || profile.PrepareTest(out var credential) != TestState.Ready
            || credential?.ModelId != target.Model) return Conflict("The saved OpenCode model changed. Review a fresh plan.");
        var main = project is null ? await reader.CheckMain(target.Repo, ct) : await runner.ReadManagedMain(project, null, ct);
        if (main.Status != "Ready") return MainReadProblem(main.Status);
        if (main.Commit != target.Base)
        {
            await db.FeatureDeliveryPlans.Where(item => item.ProjectId == projectId && item.Id == row.Id && item.State == row.State && item.UpdatedAt == row.UpdatedAt)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, "NeedsNewPlan").SetProperty(item => item.UpdatedAt, clock.GetUtcNow()), ct);
            return Conflict(DotNetReactBootstrap.MainMoved);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockBriefProject(projectId, db, ct)) return Results.NotFound();
        if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
        if (!await SpecsCurrent(projectId, target.SpecsRevision, db, ct)) return Conflict("Project Specs changed. Review a fresh plan.");
        var snapshot = managed || target.Revision is not null ? JsonSerializer.Serialize(target with { ApprovedBy = db.WorkspaceUserId }) : row.Snapshot;
        var count = await db.FeatureDeliveryPlans.Where(item => item.ProjectId == projectId && item.Id == row.Id && item.State == row.State && item.UpdatedAt == row.UpdatedAt)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, "Queued").SetProperty(item => item.UpdatedAt, clock.GetUtcNow())
                .SetProperty(item => item.Snapshot, snapshot), ct);
        await transaction.CommitAsync(ct);
        return count == 1 ? AcceptedWizard(projectId, featureId) : Conflict("The delivery state changed. Refresh before continuing.");
    });

    private static bool CanRetryWizard(WizardDelivery view) => view.State == "Blocked" && view.Evidence?.Run.Status is
        "RunnerUnavailable" or "BaseUnavailable" or "RunnerFailed" or "NoImplementation" or "ChecksFailed" or "DiffUnavailable" or "BranchFailed" or "StaleBase" or "Unavailable";

    /// <summary>Checks local lifecycle independently of the delivery outcome.</summary>
    internal static Task<bool> FeatureWorkIsOpen(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct) =>
        db.Features.AnyAsync(item => item.ProjectId == projectId && item.Id == featureId && item.ArchivedAt == null && item.DoneAt == null, ct);

    private static IResult ClosedFeature() => Conflict("Restore or reopen this feature in Prism before starting or publishing work.");

    private static IResult AcceptedWizard(Guid projectId, Guid featureId) =>
        Results.Accepted($"/api/v1/projects/{projectId:D}/features/{featureId:D}/delivery", new WizardAccepted(featureId));

}
