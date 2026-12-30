namespace DevPrism.Api.Projects;

using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static DevPrism.Api.Ai.FeatureDeliveryRecords;
using static DevPrism.Api.Ai.ProjectChatEndpoints;

internal sealed class FeatureTrackerWorker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock,
    GitHubAuthorization github, DotNetReactBootstrap runner, RatingCodingPilot pilot, ILogger<FeatureTrackerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"))) return;
        using var tick = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await tick.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await RunNext(scope.ServiceProvider.GetRequiredService<DevPrismDbContext>(), stoppingToken);
            }
            catch (Exception error) when (error is NpgsqlException or DbUpdateException or TimeoutException or JsonException)
            { logger.LogDebug("Tracker sync is waiting for the database ({ErrorType}).", error.GetType().Name); }
        }
    }

    private async Task RunNext(DevPrismDbContext db, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var pending = db.FeatureTrackerSync.Where(row => row.NextAttemptAt <= now && (row.LeaseUntil == null || row.LeaseUntil < now));
        var job = await pending.AsNoTracking().OrderBy(row => row.NextAttemptAt).FirstOrDefaultAsync(ct);
        if (job is null) return;
        var key = db.FeatureTrackerSync.Where(row => row.ProjectId == job.ProjectId && row.FeatureId == job.FeatureId);
        var lease = new DateTimeOffset(now.Ticks - now.Ticks % 10, TimeSpan.Zero).AddMinutes(2);
        if (await pending.Where(row => row.ProjectId == job.ProjectId && row.FeatureId == job.FeatureId && row.RequestId == job.RequestId)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.LeaseUntil, lease), ct) == 0) return;
        try
        {
            var result = await Process(job, key, db, ct);
            if (result.Outcome != "Synced") logger.LogInformation("Tracker sync for {FeatureId}: {Outcome}.", job.FeatureId, result.Outcome);
            var attempts = job.Attempts + 1;
            var permanent = result.Outcome is "Synced" or "TargetChanged" or "SensitiveInput" or "AmbiguousLink";
            DateTimeOffset? next = permanent ? null : clock.GetUtcNow().AddSeconds(Math.Min(300, 4 * (1 << Math.Min(attempts, 7))));
            if (result.Card is { } card && !await SaveLink(job, card, db, ct))
            {
                result = new("AmbiguousLink");
                next = null;
            }
            await key.Where(row => row.RequestId == job.RequestId).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Outcome, result.Outcome).SetProperty(row => row.Attempts, attempts)
                .SetProperty(row => row.NextAttemptAt, next), ct);
        }
        finally
        {
            await key.Where(row => row.LeaseUntil == lease).ExecuteUpdateAsync(set => set.SetProperty(row => row.LeaseUntil, (DateTimeOffset?)null), ct);
        }
    }

    private async Task<GitHubProjectsRemote.SyncResult> Process(FeatureTrackerSyncRecord job,
        IQueryable<FeatureTrackerSyncRecord> key, DevPrismDbContext db, CancellationToken ct)
    {
        var tracker = await ProjectTrackerEndpoints.LoadActive(job.ProjectId, db, ct);
        if (tracker is not { AutoSync: true } || tracker.Version != job.TrackerVersion || !ProjectChatEndpoints.TryWizardBoard(tracker, out var board))
            return new("TargetChanged");
        var feature = await db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == job.ProjectId && row.Id == job.FeatureId, ct);
        if (feature is null || feature.ArchivedAt is not null) return new("TargetChanged");
        if (await ProjectEndpoints.BoardGrant(job.ProjectId, board, db, github, ct) is not { CanWriteProjects: true } grant) return new("BoardAuthorization");
        var links = await db.FeatureBoardLinks.AsNoTracking().Where(row => row.ProjectId == job.ProjectId && row.FeatureId == job.FeatureId)
            .Select(row => new { row.SelectionId, row.ItemId, row.SourceUrl }).ToArrayAsync(ct);
        var linked = links.Where(row => row.SelectionId == tracker.Id).Take(2).ToArray();
        if (linked.Length > 1) return new("AmbiguousLink");
        var delivery = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == job.ProjectId && row.FeatureId == job.FeatureId, ct);
        var publication = delivery?.Publication is { } json ? JsonSerializer.Deserialize<WizardPublication>(json) : null;
        if (delivery is not null && WizardPublicationStates.Contains(delivery.State)) return new("DeliveryBusy");
        var issues = links.Select(row => row.SourceUrl).Append(job.IssueUrl).Append(publication?.Result.IssueUrl)
            .Where(url => GitHubProjectsRemote.TryIssue(url, out _, out _)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (linked.Length == 0 && issues.Length > 1) return new("AmbiguousLink");
        if (linked.Length == 0 && issues is [var issue] && await db.FeatureBoardLinks.AnyAsync(row => row.ProjectId == job.ProjectId
            && row.SelectionId == tracker.Id && row.FeatureId != job.FeatureId && row.SourceUrl == issue, ct)) return new("AmbiguousLink");

        async Task<bool> Current(CancellationToken token) => await key.AnyAsync(row => row.RequestId == job.RequestId, token)
            && await db.Features.AnyAsync(row => row.ProjectId == job.ProjectId && row.Id == job.FeatureId && row.ArchivedAt == null, token)
            && await ProjectTrackerEndpoints.LoadActive(job.ProjectId, db, token) == tracker
            && await ProjectEndpoints.BoardGrant(job.ProjectId, board, db, github, token) == grant;

        async Task<GitHubProjectsRemote.DotNetIssue> ResolveIssue(CancellationToken token)
        {
            if (issues is [var existing])
            {
                await RecordIssue(existing!, token);
                return new("IssueConfirmed", existing);
            }
            // The existing code/brief publisher can also create the issue. Share its write slot and re-read its receipt.
            if (!pilot.Slot.Wait(0)) return new("DeliveryBusy");
            try { return await CreateOrReconcileIssue(token); }
            finally { pilot.Slot.Release(); }
        }

        Task<int> RecordIssue(string url, CancellationToken token) => key.ExecuteUpdateAsync(set => set.SetProperty(row => row.IssueUrl, url), token);

        async Task<GitHubProjectsRemote.DotNetIssue> CreateOrReconcileIssue(CancellationToken token)
        {
            var currentDelivery = await db.FeatureDeliveryPlans.AsNoTracking()
                .SingleOrDefaultAsync(row => row.ProjectId == job.ProjectId && row.FeatureId == job.FeatureId, token);
            var currentPublication = currentDelivery?.Publication is { } saved ? JsonSerializer.Deserialize<WizardPublication>(saved) : null;
            if (currentPublication?.Result.IssueUrl is { } existing && GitHubProjectsRemote.TryIssue(existing, out _, out _))
            {
                await RecordIssue(existing, token);
                return new("IssueConfirmed", existing);
            }
            if (currentDelivery is not null && WizardPublicationStates.Contains(currentDelivery.State)) return new("DeliveryBusy");
            var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == job.ProjectId, token);
            if (job.Repository is not { } repo || !string.Equals(GitHubRepoRef.Parse(project.GitHubRepository), repo, StringComparison.OrdinalIgnoreCase))
                return new("RepositorySettings");
            var provisioned = ProjectEndpoints.IsProvisionedRepository(project, repo);
            var repoGrant = ProjectEndpoints.ProvisionedRepositoryGrant(project, repo, github);
            if (provisioned && (repoGrant is null || await GitHubRepositoryProvisioning.VerifiedNode(repo, job.ProjectId, repoGrant, token) is null))
                return new("RepositoryAuthorization");
            if (!provisioned && !runner.IsFeatureConfigured(job.ProjectId, repo)) return new("RepositorySettings");
            async Task RecordAttempt(bool attempted, CancellationToken cancel)
            {
                if (await key.ExecuteUpdateAsync(set => set.SetProperty(row => row.IssueAttempted, attempted), cancel) == 0)
                    throw new InvalidOperationException("The sync request no longer exists.");
            }
            async Task<bool> CanCreate(CancellationToken cancel) => (repoGrant is null || github.SetupGrantFor(repo.Split('/')[0]) == repoGrant)
                && await db.Projects.AnyAsync(row => row.Id == job.ProjectId && row.Version == project.Version, cancel)
                && await db.Features.AnyAsync(row => row.ProjectId == job.ProjectId && row.Id == job.FeatureId && row.Version == feature.Version, cancel)
                && !await db.FeatureBoardLinks.AnyAsync(row => row.ProjectId == job.ProjectId && row.FeatureId == job.FeatureId
                    && (row.SelectionId == tracker.Id || row.SourceUrl != null && row.SourceUrl.Contains("/issues/")), cancel)
                && await Current(cancel);
            var proposal = currentDelivery?.ApprovedPlan is null ? new OpenCodeModelProbe.PlanningProposal(feature.Kind, feature.Name,
                string.IsNullOrWhiteSpace(feature.Description) ? feature.Name : feature.Description, [], [], []) : BoardProposal(feature, currentDelivery);
            var issueAttempted = job.IssueAttempted || currentPublication?.IssueAttempted == true
                || currentPublication?.Result.Status is "BriefWriteStarted" or "IssueUnconfirmed"
                || currentDelivery is { State: "BriefPending", Publication: null };
            var result = await runner.EnsureTrackerIssue(job.ProjectId, repo, job.FeatureId, proposal, repoGrant?.Value, grant.Value,
                issueAttempted, RecordAttempt, CanCreate, token);
            if (result.Url is not null)
                await RecordIssue(result.Url, token);
            return result;
        }

        return await GitHubProjectsRemote.SyncCard(board, grant, job.Column, linked.SingleOrDefault()?.ItemId, ResolveIssue, Current, ct);
    }

    private async Task<bool> SaveLink(FeatureTrackerSyncRecord job, GitHubProjectsRemote.Card card, DevPrismDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {job.ProjectId} FOR UPDATE").ToArrayAsync(ct) is not [_]) return true;
        var tracker = await ProjectTrackerEndpoints.LoadActive(job.ProjectId, db, ct);
        if (tracker?.Version != job.TrackerVersion || !await db.Features.AnyAsync(row => row.ProjectId == job.ProjectId && row.Id == job.FeatureId, ct)) return true;
        var link = await db.FeatureBoardLinks.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == job.ProjectId
            && row.SelectionId == tracker.Id && row.ItemId == card.Id, ct);
        if (link is null)
        {
            db.FeatureBoardLinks.Add(new() { Id = Guid.NewGuid(), ProjectId = job.ProjectId, FeatureId = job.FeatureId,
                SelectionId = tracker.Id, ItemId = card.Id, SourceUrl = card.Url, Title = card.Title, ObservedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(ct);
        }
        else if (link.FeatureId != job.FeatureId) return false;
        if (GitHubProjectsRemote.TryIssue(card.Url, out _, out _))
            await db.FeatureTrackerSync.Where(row => row.ProjectId == job.ProjectId && row.FeatureId == job.FeatureId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.IssueUrl, card.Url), ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
