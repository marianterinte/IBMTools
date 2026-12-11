// Spec: 10_AGENT_ORCHESTRATION and feature-delivery-poc/03. Durable local execution for approved wizard plans.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static ProjectChatEndpoints;

/// <summary>Runs one isolated job at a time, independently of the browser connection.</summary>
internal sealed class FeatureWizardWorker(IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock,
    DotNetReactBootstrap runner, RatingCodingPilot pilot, IbmProfiles profiles, OpenCodeModelProbe model, GitHubAuthorization github,
    ILogger<FeatureWizardWorker> logger) : BackgroundService
{
    /// <summary>Recovers interrupted work before claiming new plans. Publishing is never resumed on startup.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(config.GetConnectionString("DevPrism"))
            || !Guid.TryParse(config["Bootstrap:ProjectId"], out var projectId) || projectId == Guid.Empty
            || config["Bootstrap:Repository"] is not { } repository || !runner.IsFeatureConfigured(projectId, repository)) return;
        var startedAt = clock.GetUtcNow();
        var recovered = false;
        using var tick = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            try
            {
                if (!recovered)
                {
                    recovered = await Recover(projectId, startedAt, stoppingToken);
                }
                if (recovered) await RunNext(projectId, stoppingToken);
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException)
            {
                recovered = false;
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
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.State, row => WizardPublicationStates.Contains(row.State) ? "PublishUnknown" : "Interrupted")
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
            deadline.CancelAfter(TimeSpan.FromMinutes(4));
            try { evidence = await Implement(job, db, deadline.Token); }
            catch (Exception error) when (!ct.IsCancellationRequested && error is (OperationCanceledException or IOException or InvalidOperationException
                or System.ComponentModel.Win32Exception or JsonException or HttpRequestException))
            { evidence = new(new("RunnerFailed", "The runner could not complete. Confirmed GitHub task details are shown below.")); }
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
        if (!await WizardTargetCurrent(job.ProjectId, target, db, ct) || profiles.Find(IbmProfiles.CodingAgents) is not { } profile)
            return new(new("ContextChanged", "The project, tracker, decisions or model changed. Review a fresh plan."));
        if (!await runner.IsFeatureRunnerReady(ct)) return new(new("RunnerUnavailable", DotNetReactBootstrap.StartRunner));
        var proposal = JsonSerializer.Deserialize<OpenCodeModelProbe.PlanningProposal>(job.ApprovedPlan!)!;
        var priorRun = job.Evidence is null ? null : JsonSerializer.Deserialize<WizardEvidence>(job.Evidence)?.Run;
        var failedCheck = priorRun is { Status: "ChecksFailed" } ? priorRun : null;
        var tracker = await ProjectTrackerEndpoints.LoadActive(job.ProjectId, db, ct);
        if (failedCheck is null && target.TrackDuringExecution && tracker?.Version == target.TrackerVersion && TryWizardBoard(tracker, out var board))
        {
            await SaveWizardStage(db, job, "PreparingTask", clock, ct);
            var grant = target.CanWriteBoard ? github.Token : null;
            var previous = job.Publication is null ? null : JsonSerializer.Deserialize<WizardPublication>(job.Publication);
            var task = await runner.PrepareFeatureTask(job.ProjectId, target.Repo, job.FeatureId!.Value, proposal, board, grant, "Todo", ct,
                expectedIssue: previous?.Result.IssueUrl);
            task = task with { IssueUrl = task.IssueUrl ?? previous?.Result.IssueUrl, BoardUrl = task.BoardUrl ?? previous?.Result.BoardUrl };
            job.Publication = JsonSerializer.Serialize(new WizardPublication(task, task.BoardColumn));
            if (task.IssueUrl is { } issue && grant?.CanWriteProjects == true && await WizardTargetCurrent(job.ProjectId, target, db, ct))
            {
                await SaveWizardStage(db, job, "StartingTask", clock, ct);
                var started = await runner.PrepareFeatureTask(job.ProjectId, target.Repo, job.FeatureId.Value, proposal, board, github.Token,
                    "In Progress", ct, expectedIssue: issue);
                var trackedTask = started with { IssueUrl = started.IssueUrl ?? task.IssueUrl, BoardUrl = started.BoardUrl ?? task.BoardUrl };
                job.Publication = JsonSerializer.Serialize(new WizardPublication(trackedTask, started.BoardColumn ?? task.BoardColumn));
            }
            await SaveWizardStage(db, job, "Implementing", clock, ct);
        }
        var result = await runner.ImplementFeature(job.ProjectId, job.Id, new(target.Repo, target.Base), proposal, profile, target.Model, model, ct,
            approvedBranch: WizardBranch(job.Id, target), progress: (stage, token) => SaveWizardStage(db, job, stage, clock, token), failedCheck: failedCheck);
        if (result.Result is not { Status: "Passed", Commit: { } head }) return new(result.Result);
        var diff = await runner.ReadFeatureDiff(job.ProjectId, target.Repo, target.Base, head, ct);
        return diff is null ? new(result.Result with { Status = "DiffUnavailable", Message = "The verified diff could not be loaded for approval." })
            : new(result.Result, diff);
    }
}
