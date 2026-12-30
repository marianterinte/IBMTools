// Spec: 05_DATA_MODEL, 06_CONNECTORS_AND_SYNC and 11_API_AND_EVENTS. Project tracker settings and a bounded board read.
namespace DevPrism.Api.Projects;

using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Chooses one tracker from saved links without modifying the provider or promoting a read permission.</summary>
internal static partial class ProjectTrackerEndpoints
{
    /// <summary>Registers local active settings and an explicit, read-only board request.</summary>
    internal static void MapProjectTrackers(this RouteGroupBuilder api)
    {
        var tracker = api.MapGroup("/projects/{projectId:guid}/tracker");
        tracker.MapGet("", Get).Produces<Settings>().Produces(404).ProducesProblem(503);
        tracker.MapGet("/github-access", ReadGitHubAccess).Produces<GitHubAccess>().Produces(404).ProducesProblem(503);
        tracker.MapGet("/{version:guid}/board/revision", BoardRevision).Produces<BoardCheckpoint>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        tracker.MapPut("", Save).Produces<Settings>().ProducesValidationProblem().Produces(404)
            .ProducesProblem(409).ProducesProblem(503);
        tracker.MapPost("/{version:guid}/board/read", Read).AllowProjectMember().Produces<GitHubProjectsRemote.Observation>()
            .Produces<GitHubProjectsRemote.Observation>(401).Produces<GitHubProjectsRemote.Observation>(403)
            .Produces<GitHubProjectsRemote.Observation>(404).ProducesProblem(409).Produces<GitHubProjectsRemote.Observation>(429)
            .Produces<GitHubProjectsRemote.Observation>(500).ProducesProblem(501).Produces<GitHubProjectsRemote.Observation>(502)
            .ProducesProblem(503).Produces<GitHubProjectsRemote.Observation>(504);
        tracker.MapPost("/{version:guid}/board/import", ImportGitHubIssues).Produces<BoardImport>()
            .Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(502).ProducesProblem(503);
        tracker.MapPut("/{version:guid}/board/items/{itemId:long}/status", MoveCard).Produces<GitHubBoardStatus.Result>()
            .ProducesValidationProblem().Produces(401).Produces(403).Produces(404).ProducesProblem(409)
            .Produces<GitHubBoardStatus.Result>(409).Produces<GitHubBoardStatus.Result>(429)
            .Produces<GitHubBoardStatus.Result>(502).ProducesProblem(503);
        tracker.MapPost("/{version:guid}/board/status-options", AddBoardStatuses).Produces<GitHubBoardStatus.SetupResult>()
            .ProducesValidationProblem().Produces(401).Produces<GitHubBoardStatus.SetupResult>(403).Produces(404)
            .Produces<GitHubBoardStatus.SetupResult>(409).Produces<GitHubBoardStatus.SetupResult>(429)
            .Produces<GitHubBoardStatus.SetupResult>(502).ProducesProblem(503);
    }

    /// <summary>Reports whether the active GitHub tracker has an eligible local grant, without calling GitHub.</summary>
    private static async Task<IResult> ReadGitHubAccess(Guid projectId, HttpContext context, DevPrismDbContext db, IConfiguration configuration,
        GitHubAuthorization auth, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            var active = await LoadActive(projectId, db, ct);
            var grant = active?.Provider == SourceSelection.GitHub && SourceSelection.TryRead(SourceSelection.GitHub, active.ScopeKey, out var source)
                && GitHubProjectRef.TryParse(new Uri(source.SourceUrl), out var board)
                ? await ProjectEndpoints.BoardGrant(projectId, board, db, auth, ct) : null;
            return Results.Ok(new GitHubAccess(grant is not null, context.CanManageProject() && grant?.CanWriteProjects == true));
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    /// <summary>Lets an open board detect local delivery changes without polling GitHub on every tick.</summary>
    private static async Task<IResult> BoardRevision(Guid projectId, Guid version, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            if ((await LoadActive(projectId, db, ct))?.Version != version) return Stale();
            var revision = await db.Database.SqlQuery<string>($"""
                SELECT md5(COALESCE(string_agg(checkpoint, ',' ORDER BY checkpoint), '')) AS "Value"
                FROM (
                    SELECT concat_ws('|', "FeatureId"::text, "Publication" -> 'Result' ->> 'IssueUrl',
                        "Publication" -> 'Result' ->> 'BoardUrl', "Publication" ->> 'BoardStatus') AS checkpoint
                    FROM feature_delivery_plans WHERE "ProjectId" = {projectId} AND "FeatureId" IS NOT NULL
                        AND "Snapshot" ->> 'TrackerVersion' = {version.ToString("D")}
                        AND "Publication" -> 'Result' ->> 'IssueUrl' IS NOT NULL
                    UNION ALL
                    SELECT "RequestId"::text FROM feature_tracker_sync
                    WHERE "ProjectId" = {projectId} AND "TrackerVersion" = {version} AND "Outcome" = 'Synced'
                ) receipts
                """).SingleAsync(ct);
            return Results.Ok(new BoardCheckpoint(revision));
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    /// <summary>Reports the one active source, or no selection, without contacting any provider.</summary>
    private static async Task<IResult> Get(Guid projectId, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            var active = await LoadActive(projectId, db, ct);
            if (active is null) return Results.Ok(new Settings(null));
            return Summary(active.Id, active.Version, active.Provider, active.ScopeKey, active.AutoSync) is { } selection
                ? Results.Ok(new Settings(selection)) : Unavailable();
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    /// <summary>Replaces or clears the choice only if it still matches the operator's reviewed settings version.</summary>
    private static async Task<IResult> Save(Guid projectId, Change input, DevPrismDbContext db,
        IConfiguration configuration, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            var current = await db.ProjectTrackers.SingleOrDefaultAsync(row => row.ProjectId == projectId, ct);
            if (current?.Version != input.ExpectedVersion || input.ExpectedAutoSync is { } expected && current?.AutoSync != expected) return Stale();
            if (input.SelectionId is not Guid selectionId)
            {
                if (current is not null)
                {
                    db.ProjectTrackers.Remove(current);
                    await db.SaveChangesAsync(ct);
                }
                return Results.Ok(new Settings(null));
            }

            var link = await SourceSelectionEndpoints.SavedSelections(db, projectId).AsNoTracking()
                .SingleOrDefaultAsync(row => row.Id == selectionId, ct);
            var sameSelection = current?.SelectionId == selectionId;
            var autoSync = input.AutoSync ?? (sameSelection && current!.AutoSync);
            var version = sameSelection ? current!.Version : Guid.NewGuid();
            if (link is null || (autoSync && link.Provider != SourceSelection.GitHub)
                || Summary(link.Id, version, link.Provider, link.ScopeKey, autoSync) is not { } active)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["selectionId"] = ["Select a saved tracker. Automatic sync is currently supported only for GitHub Projects."],
                });
            if (current is null) db.ProjectTrackers.Add(new() { ProjectId = projectId, SelectionId = selectionId, Version = version, AutoSync = autoSync });
            else
            {
                current.SelectionId = selectionId;
                current.Version = version;
                current.AutoSync = autoSync;
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new Settings(active));
        }
        catch (DbUpdateConcurrencyException) { return Stale(); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation,
        }) { return Stale(); }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    /// <summary>Reads only the currently active GitHub source; Azure board listing is not enabled.</summary>
    private static async Task<IResult> Read(Guid projectId, Guid version, DevPrismDbContext db, IConfiguration configuration,
        GitHubAuthorization auth, ILoggerFactory logs, BoardItemProofs proofs, TimeProvider time, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            var active = await LoadActive(projectId, db, ct);
            if (active?.Version != version) return Stale();
            if (Summary(active.Id, active.Version, active.Provider, active.ScopeKey) is not { } source) return Unavailable();
            if (!source.BoardReadSupported)
                return Results.Problem(statusCode: 501, title: "Azure DevOps board listing is not enabled");
            return await GitHubProjectsEndpoints.ReadSelection(projectId, active.Id, auth, db, logs, ct, async board =>
            {
                var items = board.Items.Select(item => item.Id).ToArray();
                var linked = await db.FeatureBoardLinks.AsNoTracking().Where(row => row.ProjectId == projectId
                    && row.SelectionId == active.Id && items.Contains(row.ItemId)).ToDictionaryAsync(row => row.ItemId, row => row.FeatureId, ct);
                var urls = board.Items.Where(item => !item.DetailsUnavailable && item.Url is not null).Select(item => item.Url!).Distinct().ToArray();
                var delivered = await DeliveryIssueLinks(projectId, urls, db, ct);
                var byIssue = delivered.GroupBy(row => row.IssueUrl, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First().FeatureId, StringComparer.OrdinalIgnoreCase);
                var observed = time.GetUtcNow();
                return board with
                {
                    Items = board.Items.Select(item => item.DetailsUnavailable || item.Title.Contains('\0') ? item
                        : linked.TryGetValue(item.Id, out var id) ? item with { LinkedFeatureId = id }
                        : item.Url is { } url && byIssue.TryGetValue(url, out var deliveredId) ? item with { LinkedFeatureId = deliveredId }
                        : item with { LinkProof = proofs.Issue(projectId, active.Id, version, item, observed) }).ToArray(),
                };
            });
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    /// <summary>Read settings and link metadata together so a cleared choice is never shown with an old link.</summary>
    internal static Task<ActiveRow?> LoadActive(Guid projectId, DevPrismDbContext db, CancellationToken ct) => (
        from tracker in db.ProjectTrackers.AsNoTracking()
        join link in db.Connections.AsNoTracking() on new { tracker.ProjectId, Id = tracker.SelectionId } equals new { link.ProjectId, link.Id }
        where tracker.ProjectId == projectId
         select new ActiveRow(link.Id, tracker.Version, link.Provider, link.ScopeKey, tracker.AutoSync)).SingleOrDefaultAsync(ct);

    /// <summary>Excludes Figma and individual Azure work items from the tracker choices.</summary>
    private static Active? Summary(Guid id, Guid version, string provider, string scopeKey, bool autoSync = false)
    {
        if (!SourceSelection.TryRead(provider, scopeKey, out var link)) return null;
        return provider switch
        {
            SourceSelection.GitHub => new(id, version, provider, link.SourceUrl, true, autoSync),
            SourceSelection.Boards when !scopeKey.Contains("/_workitems/", StringComparison.Ordinal) =>
                new(id, version, provider, link.SourceUrl, false),
            _ => null,
        };
    }

    private static bool Configured(IConfiguration config) => !string.IsNullOrWhiteSpace(config.GetConnectionString("DevPrism"));
    private static bool DatabaseError(Exception error) => error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException };
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Project tracker data is unavailable");
    private static IResult Stale() => Results.Problem(statusCode: 409, title: "The active tracker changed. Reload the project tracker settings.");

    internal sealed record Change(Guid? SelectionId, Guid? ExpectedVersion, bool? AutoSync = null, bool? ExpectedAutoSync = null);
    internal sealed record Active(Guid SelectionId, Guid Version, string Provider, string SourceUrl, bool BoardReadSupported, bool AutoSync = false);
    internal sealed record Settings(Active? Active);
    internal sealed record BoardCheckpoint(string Revision);
    internal sealed record GitHubAccess(bool Connected, bool CanWrite);
    private sealed record DeliveredCard(Guid FeatureId, string IssueUrl);
    internal sealed record ActiveRow(Guid Id, Guid Version, string Provider, string ScopeKey, bool AutoSync);
}
