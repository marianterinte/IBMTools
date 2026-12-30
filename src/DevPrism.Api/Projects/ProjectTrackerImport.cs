// Spec: docs/workspace.md. Adopt issues from the active GitHub board.
namespace DevPrism.Api.Projects;

using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class ProjectTrackerEndpoints
{
    /// <summary>Imports a bounded, freshly observed set of GitHub issues without modifying GitHub.</summary>
    private static async Task<IResult> ImportGitHubIssues(Guid projectId, Guid version, DevPrismDbContext db, GitHubAuthorization auth,
        ILoggerFactory logs, TimeProvider clock, CancellationToken ct)
    {
        try
        {
            var active = await LoadActive(projectId, db, ct);
            if (active is not { Provider: SourceSelection.GitHub } || active.Version != version) return Stale();
            var read = await GitHubProjectsEndpoints.ObserveSelection(projectId, active.Id, auth, db, logs, ct);
            if (read.Error is not null) return read.Error;
            if (read.Observation?.Board is not { } board)
                return Results.Problem(statusCode: 502, title: "GitHub board could not be verified. No issues were imported.");

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
                return Results.NotFound();
            if (!await db.ProjectMemberships.AnyAsync(member => member.ProjectId == projectId
                && member.UserId == db.WorkspaceUserId && member.CanManageProject, ct)) return Results.NotFound();
            var locked = await db.ProjectTrackers.FromSql($"SELECT * FROM project_trackers WHERE project_id = {projectId} FOR SHARE")
                .AsNoTracking().ToArrayAsync(ct);
            if (locked is not [var tracker] || tracker.Version != version || tracker.SelectionId != active.Id) return Stale();

            var candidates = board.Items.Where(card => !card.DetailsUnavailable && card.Kind.Equals("Issue", StringComparison.OrdinalIgnoreCase)
                && card.Url is not null).ToArray();
            var urls = candidates.Select(card => card.Url!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var ids = candidates.Select(card => card.Id).ToArray();
            var links = await db.FeatureBoardLinks.AsNoTracking().Where(row => row.ProjectId == projectId
                && ((row.SelectionId == active.Id && ids.Contains(row.ItemId)) || (row.SourceUrl != null && urls.Contains(row.SourceUrl)))).ToArrayAsync(ct);
            var linked = links.Where(row => row.SelectionId == active.Id).Select(row => row.ItemId).ToHashSet(StringComparer.Ordinal);
            var delivered = await DeliveryIssueLinks(projectId, urls, db, ct);
            var byUrl = delivered.Concat(links.Where(row => row.SourceUrl is not null).Select(row => new DeliveredCard(row.FeatureId, row.SourceUrl!)))
                .ToLookup(row => row.IssueUrl, row => row.FeatureId, StringComparer.OrdinalIgnoreCase);
            var keys = candidates.Select(card => $"github-{active.Id:N}-{card.Id}").ToArray();
            var existingKeys = (await db.Features.AsNoTracking().Where(row => row.ProjectId == projectId && keys.Contains(row.Key))
                .Select(row => row.Key).ToArrayAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var imported = 0;
            var attached = 0;
            var skipped = 0;
            var importedByUrl = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            foreach (var card in candidates)
            {
                if (linked.Contains(card.Id)) continue;
                var matches = byUrl[card.Url!].Distinct().Take(2).ToArray();
                if (matches.Length > 1) { skipped++; continue; }
                Guid featureId;
                if (matches.Length == 1)
                {
                    featureId = matches[0];
                    attached++;
                }
                else if (importedByUrl.TryGetValue(card.Url!, out var importedId))
                {
                    featureId = importedId;
                    attached++;
                }
                else
                {
                    var key = $"github-{active.Id:N}-{card.Id}";
                    var title = card.Title.ReplaceLineEndings(" ").Trim();
                    if (existingKeys.Contains(key) || FeatureEndpoints.Validate(projectId, new(key, title[..Math.Min(160, title.Length)], ""),
                        clock, out var feature) is not null || feature is null) { skipped++; continue; }
                    db.Features.Add(feature);
                    featureId = feature.Id;
                    importedByUrl.Add(card.Url!, featureId);
                    imported++;
                }
                db.FeatureBoardLinks.Add(new() { Id = Guid.NewGuid(), ProjectId = projectId, FeatureId = featureId, SelectionId = active.Id,
                    ItemId = card.Id, Title = card.Title, SourceUrl = card.Url, ObservedAt = clock.GetUtcNow() });
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(new BoardImport(imported, attached, skipped, board.Truncated));
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation }) { return Stale(); }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    /// <summary>Matches exact issue identities recorded for Prism deliveries, regardless of when the issue was added to a board.</summary>
    private static Task<DeliveredCard[]> DeliveryIssueLinks(Guid projectId, string[] urls, DevPrismDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<DeliveredCard>($"""
            SELECT "FeatureId" AS "FeatureId", "Publication" -> 'Result' ->> 'IssueUrl' AS "IssueUrl"
            FROM feature_delivery_plans WHERE "ProjectId" = {projectId} AND "FeatureId" IS NOT NULL
                AND ("Publication" -> 'Result' ->> 'IssueUrl') = ANY({urls})
            UNION
            SELECT "FeatureId", "IssueUrl" FROM feature_tracker_sync WHERE "ProjectId" = {projectId} AND "IssueUrl" = ANY({urls})
            """).ToArrayAsync(ct);

    internal sealed record BoardImport(int Imported, int Linked, int Skipped, bool Truncated);
}
