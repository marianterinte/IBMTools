namespace DevPrism.Api.Projects;

using DevPrism.Api.Ai;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class FeatureTrackerSync
{
    internal static async Task Queue(FeatureRecord feature, DevPrismDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var active = await ProjectTrackerEndpoints.LoadActive(feature.ProjectId, db, ct);
        if (active is not { AutoSync: true } || !ProjectChatEndpoints.TryWizardBoard(active, out _)) return;
        var repository = GitHubRepoRef.Parse(await db.Projects.Where(row => row.Id == feature.ProjectId)
            .Select(row => row.GitHubRepository).SingleAsync(ct));
        var job = await db.FeatureTrackerSync.SingleOrDefaultAsync(row => row.ProjectId == feature.ProjectId && row.FeatureId == feature.Id, ct);
        if (job is null)
        {
            job = new() { ProjectId = feature.ProjectId, FeatureId = feature.Id };
            db.FeatureTrackerSync.Add(job);
        }
        // An unconfirmed create belongs to its original repository until it can be reconciled there.
        if (!job.IssueAttempted || job.IssueUrl is not null) job.Repository = repository;
        job.TrackerVersion = active.Version;
        job.RequestId = Guid.NewGuid();
        job.Column = feature.DoneAt is null ? "Todo" : "Done";
        job.Outcome = "Pending";
        job.NextAttemptAt = clock.GetUtcNow();
        job.Attempts = 0;
    }

    internal static async Task<IResult> Read(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            var job = await db.FeatureTrackerSync.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, ct);
            if (job is null)
                return await db.Features.AnyAsync(row => row.ProjectId == projectId && row.Id == featureId, ct)
                    ? Results.Ok(new Receipt("NotRequested")) : Results.NotFound();
            var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
            var current = tracker is { AutoSync: true } && tracker.Version == job.TrackerVersion;
            return Results.Ok(new Receipt(current ? job.Outcome : "Paused", job.Column, job.IssueUrl, current && job.NextAttemptAt is not null));
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    internal static async Task<IResult> Request(Guid projectId, Guid featureId, DevPrismDbContext db, TimeProvider clock,
        IConfiguration configuration, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
                return Results.NotFound();
            var feature = await db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == featureId, ct);
            if (feature is null) return Results.NotFound();
            if (feature.ArchivedAt is not null || await ProjectTrackerEndpoints.LoadActive(projectId, db, ct) is not { AutoSync: true })
                return Results.Conflict();
            await Queue(feature, db, clock, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Accepted();
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    private static bool Configured(IConfiguration config) => !string.IsNullOrWhiteSpace(config.GetConnectionString("DevPrism"));
    private static bool DatabaseError(Exception error) => error is Npgsql.NpgsqlException or TimeoutException or DbUpdateException;
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Tracker sync data is unavailable");

    internal sealed record Receipt(string Outcome, string? Column = null, string? IssueUrl = null, bool WillRetry = false);
}
