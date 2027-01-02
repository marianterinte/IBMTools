// Spec: 10_AGENT_ORCHESTRATION and feature-delivery-poc/03. Durable local execution for approved wizard plans.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static FeatureDeliveryRecords;
using static ProjectChatEndpoints;

/// <summary>Runs one isolated job at a time, independently of the browser connection.</summary>
internal sealed class FeatureWizardWorker(IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock,
    DotNetReactBootstrap runner, RatingCodingPilot pilot, IbmProfiles profiles, OpenCodeModelProbe model, ManagedDeliveryWorkspace workspaces,
    ILogger<FeatureWizardWorker> logger) : BackgroundService
{
    /// <summary>Recovers interrupted work before claiming new plans. Publishing is never resumed on startup.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(config.GetConnectionString("DevPrism"))) return;
        Guid? legacy = Guid.TryParse(config["Bootstrap:ProjectId"], out var projectId) && projectId != Guid.Empty
            && config["Bootstrap:Repository"] is { } repository && runner.IsFeatureConfigured(projectId, repository) ? projectId : null;
        var startedAt = clock.GetUtcNow();
        var recovered = new HashSet<Guid>();
        using var tick = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            try
            {
                var managed = workspaces.Projects();
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<DevPrismDbContext>();
                var candidates = managed.Length == 0 ? [] : await db.Projects.AsNoTracking()
                    .Where(row => managed.Contains(row.Id)).ToArrayAsync(stoppingToken);
                var allowed = candidates.Where(runner.CanRunManaged).Select(row => row.Id).ToList();
                if (legacy is Guid demo && !allowed.Contains(demo)) allowed.Add(demo);
                foreach (var id in allowed)
                {
                    if (recovered.Contains(id) || await Recover(id, startedAt, stoppingToken))
                    {
                        recovered.Add(id);
                        await RunNext(id, stoppingToken);
                    }
                }
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException)
            {
                logger.LogDebug("Feature worker is waiting for the delivery database.");
            }
        } while (await tick.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Closes abandoned work without discarding approvals queued by the current process.</summary>
    private async Task<bool> Recover(Guid projectId, DateTimeOffset startedAt, CancellationToken ct)
    {
        if (!pilot.Slot.Wait(0)) return false;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DevPrismDbContext>();
            var now = clock.GetUtcNow();
            await db.FeatureDeliveryPlans.Where(row => row.ProjectId == projectId && ((row.State == "Queued" && row.UpdatedAt < startedAt)
                || WizardImplementationStates.Contains(row.State) || WizardPublicationStates.Contains(row.State)))
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.State, row => row.State == "BoardUpdating" ? "Published"
                    : WizardPublicationStates.Contains(row.State) ? "PublishUnknown" : "Interrupted")
                    .SetProperty(row => row.UpdatedAt, now), ct);
            return true;
        }
        finally { pilot.Slot.Release(); }
    }

    /// <summary>Claims a queued job before running any model or sandbox work.</summary>
    private async Task RunNext(Guid projectId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DevPrismDbContext>();
        var job = await db.FeatureDeliveryPlans.Where(row => row.ProjectId == projectId && row.State == "Queued")
            .OrderBy(row => row.UpdatedAt).FirstOrDefaultAsync(ct);
        // An idle worker must not reserve the same slot used for publishing and review.
        if (job is null) return;
        if (!pilot.Slot.Wait(0)) return;
        try
        {
            await db.Entry(job).ReloadAsync(ct);
            if (db.Entry(job).State == EntityState.Detached || job.State != "Queued") return;
            // Do not start an approval that sat too long behind another local job.
            if (clock.GetUtcNow() - job.UpdatedAt > TimeSpan.FromMinutes(30))
            {
                job.State = "Interrupted";
                job.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                return;
            }
            await SaveWizardStage(db, job, "Implementing", clock, ct);
            WizardEvidence evidence;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Allow up to three bounded edit formats plus the two isolated checks and Git reads.
            deadline.CancelAfter(TimeSpan.FromMinutes(7));
            try { evidence = await Implement(job, db, deadline.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
            { evidence = new(new("RunnerFailed", "The local run reached its time limit. Review the last stage and retry the same feature. Nothing was published.")); }
            catch (Exception error) when (!ct.IsCancellationRequested && error is (IOException or InvalidOperationException
                or System.ComponentModel.Win32Exception or JsonException or HttpRequestException))
            { evidence = new(new("RunnerFailed", "The local runner could not complete. No publication was attempted by this run.")); }
            if (evidence.Run.Status is not ("Passed" or "MainMoved"))
                evidence = evidence with { Run = evidence.Run with { FailedStage = evidence.Run.FailedStage ?? job.State } };
            job.State = evidence.Run.Status == "Passed" ? "ReadyToPublish" : evidence.Run.Status == "MainMoved" ? "NeedsNewPlan" : "Blocked";
            job.Evidence = JsonSerializer.Serialize(evidence);
            job.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
        finally { pilot.Slot.Release(); }
    }

    /// <summary>Fetches and tests the frozen base and saves the actual bounded diff of the produced commit.</summary>
    private async Task<WizardEvidence> Implement(FeatureDeliveryPlanRecord job, DevPrismDbContext db, CancellationToken ct)
    {
        var target = ReadWizardSnapshot(job);
        ProjectRecord? managed = null;
        if (target.ManagedWorkspace is Guid workspace)
        {
            managed = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == job.ProjectId, ct);
            if (managed is null || ProjectEndpoints.ManagedSource(managed) is not { } source || source.Workspace != workspace
                || source.Repository != target.Repo || !runner.CanRunManaged(managed))
                return new(new("ContextChanged", "The project runner or approval changed. Review a fresh plan."));
        }
        if ((managed is not null || target.Revision is not null) && (target.ApprovedBy is not Guid actor
            || !await db.ProjectMemberships.AnyAsync(row => row.ProjectId == job.ProjectId && row.UserId == actor && row.CanManageProject, ct)))
            return new(new("ContextChanged", "Permission to run this approval changed."));
        if (job.FeatureId is Guid id && !await FeatureWorkIsOpen(job.ProjectId, id, db, ct))
            return new(new("ContextChanged", "Restore or reopen this feature before continuing implementation."));
        if (!await WizardTargetCurrent(job.ProjectId, target, db, ct) || !await CodeRulesCurrent(job.ProjectId, target, db, ct)
            || profiles.Find(IbmProfiles.CodingAgents) is not { } profile)
            return new(new("ContextChanged", "The project, design reference, decisions or model setup changed. Review a fresh plan."));
        var specs = await CurrentSpecs(db, job.ProjectId, ct);
        if (target.SpecsRevision != specs?.Revision)
            return new(new("ContextChanged", "Project Specs changed. Review a fresh plan."));
        var proposal = JsonSerializer.Deserialize<OpenCodeModelProbe.PlanningProposal>(job.ApprovedPlan!)!;
        var revision = target.Revision;
        var editBase = revision?.Head ?? target.Base;
        var candidate = job.Candidate is null ? null : JsonSerializer.Deserialize<DotNetReactBootstrap.CandidateEdit>(job.Candidate);
        if (candidate?.Matches(editBase, managed is not null, target.ReactModules, target.ManagedCodeStandard) != true) candidate = null;
        var priorRun = job.Evidence is null ? null : JsonSerializer.Deserialize<WizardEvidence>(job.Evidence)?.Run;
        var failedCheck = candidate is not null && priorRun is { Status: "ChecksFailed" } ? priorRun : null;
        var approvedDecisions = target.Sources.Where(source => source.Kind == "approved-decision").ToArray();
        var decisionIds = approvedDecisions.Select(source => source.Id).ToArray();
        var decisions = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == job.ProjectId && decisionIds.Contains(row.Id)
            && row.State == DecisionState.Approved).OrderBy(row => row.Key).Select(row => new { row.Id, row.Revision, row.Key, row.Statement }).ToArrayAsync(ct);
        if (approvedDecisions.Any(source => !decisions.Any(decision => decision.Id == source.Id && decision.Revision == source.Revision)))
            return new(new("ContextChanged", "An approved decision changed. Review a fresh plan."));
        async Task SaveCandidate(DotNetReactBootstrap.CandidateEdit next, CancellationToken token)
        {
            job.Candidate = JsonSerializer.Serialize(next);
            job.Evidence = null; // Diagnostics for the previous candidate must not be applied to this one on restart.
            await db.SaveChangesAsync(token);
        }
        // Implementation and recovery can read the pinned repo; only the separately approved publication can write to GitHub.
        var result = await runner.ImplementFeature(job.ProjectId, job.Id, new(target.Repo, target.Base), proposal, profile, target.Model, model, ct,
            approvedBranch: revision?.LocalBranch ?? WizardBranch(job.Id, target), progress: (stage, token) => SaveWizardStage(db, job, stage, clock, token),
            failedCheck: failedCheck, checkProfile: target.CheckProfile, designContext: target.PenpotContext,
            codeRules: target.CodeRules, decisions: [.. decisions.Select(decision => $"{decision.Key} (revision {decision.Revision}): {decision.Statement}"), .. SpecsGuidance(specs)],
            candidate: candidate, saveCandidate: SaveCandidate, usageFeatureId: job.FeatureId, managedProject: managed, revision: revision,
            reactModules: target.ReactModules, managedCodeStandard: target.ManagedCodeStandard);
        if (result.Result is not { Status: "Passed", Commit: { } head }) return new(result.Result);
        var diff = await runner.ReadFeatureDiff(job.ProjectId, target.Repo, target.Base, head, ct, managed);
        if (diff is null) return new(result.Result with { Status = "DiffUnavailable", Message = "The verified diff could not be loaded for approval." });
        job.Candidate = null;
        if (specs?.Document.Rules.Any(rule => rule.Kind == "apiContains") == true)
            await SaveWizardStage(db, job, "CheckingProjectSpecs", clock, ct);
        var protection = specs is null ? null : new SpecsChecks(specs.Revision, head,
            await runner.CheckSpecsCommit(job.ProjectId, target.Repo, head, managed, specs, ct), null);
        return new(result.Result, diff, Specs: protection);
    }
}
