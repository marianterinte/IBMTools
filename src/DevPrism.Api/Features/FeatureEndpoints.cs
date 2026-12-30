// Spec: Documentation/dev-prism-ai-specs/11_API_AND_EVENTS.md (feature reads and creation).
namespace DevPrism.Api.Features;

using System.Text.RegularExpressions;
using DevPrism.Api.Local;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Maps the local Feature Explorer independently of provider availability.</summary>
internal static partial class FeatureEndpoints
{
    /// <summary>Registers project-scoped local feature routes.</summary>
    public static void MapFeatures(this RouteGroupBuilder api)
    {
        var features = api.MapGroup("/projects/{projectId:guid}/features");
        features.MapGet("", List).Produces<FeatureList>().Produces(404).ProducesProblem(503);
        features.MapGet("/{featureId:guid}", Get).WithName("GetFeature")
            .Produces<FeatureSummary>().Produces(404).ProducesProblem(503);
        features.MapPost("", Create)
            .AllowProjectMember()
            .Produces<FeatureSummary>(201).ProducesValidationProblem().Produces(404)
            .ProducesProblem(409).ProducesProblem(503);
        features.MapPut("/{featureId:guid}/proposal", EditProposal).AllowProjectMember().Produces<FeatureSummary>()
            .ProducesValidationProblem().Produces(403).Produces(404).ProducesProblem(409);
        features.MapDelete("/{featureId:guid}", Delete)
            .Produces(204).ProducesValidationProblem().Produces(404)
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
        features.MapPost("/{featureId:guid}/lifecycle", ChangeLifecycle).Produces<FeatureSummary>()
            .ProducesValidationProblem().Produces(404).Produces(403).ProducesProblem(409).ProducesProblem(503);
        features.MapGet("/{featureId:guid}/tracker-sync", FeatureTrackerSync.Read).Produces<FeatureTrackerSync.Receipt>().Produces(404).ProducesProblem(503);
        features.MapPost("/{featureId:guid}/tracker-sync", FeatureTrackerSync.Request).Produces(202).Produces(404).Produces(409).ProducesProblem(503);
    }

    private const int PageSize = 50;

    /// <summary>Returns a bounded, cursor-based page of this project's local registry.</summary>
    private static async Task<IResult> List(Guid projectId, string? search, string? kind, string? after, string? status, bool? mine,
        DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return Unavailable();
        var term = search?.Trim();
        if (term is { Length: > 120 } || term?.Contains('\0') == true) return Invalid("search", "Enter at most 120 characters.");
        if (kind is not (null or FeatureRecord.Feature or FeatureRecord.UserStory)) return Invalid("kind", "Choose Feature or User Story.");
        if (status is not (null or "open" or "done" or "archived")) return Invalid("status", "Choose Open, Done or Archived.");
        if (after is not null && (after.Length > 80 || !KeyPattern().IsMatch(after))) return Invalid("after", "Invalid page cursor.");
        try
        {
            if (!await OwnsProject(db, projectId, ct)) return Results.NotFound();
            return Results.Ok(await SearchRegistry(db, projectId, term, kind, after, PageSize, ct, status, mine == true ? db.WorkspaceUserId : null));
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException) { return Unavailable(); }
    }

    /// <summary>Shared registry query. Callers must validate the filter and authorize the project.</summary>
    internal static async Task<FeatureList> SearchRegistry(DevPrismDbContext db, Guid projectId, string? term,
        string? kind, string? after, int limit, CancellationToken ct, string? status = null, Guid? author = null)
    {
        var scope = db.Features.AsNoTracking().Where(row => row.ProjectId == projectId);
        scope = status switch
        {
            "archived" => scope.Where(row => row.ArchivedAt != null),
            "done" => scope.Where(row => row.ArchivedAt == null && row.DoneAt != null),
            "open" => scope.Where(row => row.ArchivedAt == null && row.DoneAt == null),
            _ => scope.Where(row => row.ArchivedAt == null),
        };
        if (kind is not null) scope = scope.Where(row => row.Kind == kind);
        if (author is Guid user) scope = scope.Where(row => row.CreatedBy == user);
        if (!string.IsNullOrEmpty(term))
        {
            var lower = term.ToLowerInvariant();
            scope = scope.Where(row => row.Key.Contains(lower) || row.Name.ToLower().Contains(lower) || row.Description.ToLower().Contains(lower));
        }
        // Keys are unique in a project. Use the same database collation for the cursor and ordering.
        if (after is not null) scope = scope.Where(row => string.Compare(row.Key, after) > 0);
        var rows = await scope.OrderBy(row => row.Key).Take(limit + 1).ToArrayAsync(ct);
        return new(rows.Take(limit).Select(ToSummary).ToArray(), rows.Length > limit, rows.Length > limit ? rows[limit - 1].Key : null);
    }

    /// <summary>Looks up a feature without disclosing a foreign project or feature.</summary>
    private static async Task<IResult> Get(Guid projectId, Guid featureId,
        DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return Unavailable();
        try
        {
            if (!await OwnsProject(db, projectId, ct)) return Results.NotFound();
            var feature = await db.Features.AsNoTracking()
                .SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == featureId, ct);
            return feature is null ? Results.NotFound() : Results.Ok(ToSummary(feature));
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException) { return Unavailable(); }
    }

    /// <summary>Creates a feature and queues tracker sync in the same database commit when approved.</summary>
    private static async Task<IResult> Create(Guid projectId, FeatureRequest request,
        DevPrismDbContext db, IConfiguration configuration, TimeProvider time, CancellationToken ct)
    {
        if (!DatabaseConfigured(configuration)) return Unavailable();
        try
        {
            if (!await OwnsProject(db, projectId, ct)) return Results.NotFound();
            if (Validate(projectId, request, time, out var feature) is { } error) return error;
            if (feature is null) throw new InvalidOperationException();
            feature.CreatedBy = db.WorkspaceUserId;
            db.Features.Add(feature);
            await FeatureTrackerSync.Queue(feature, db, time, ct);
            await db.SaveChangesAsync(ct);
            return Results.CreatedAtRoute("GetFeature", new { projectId, featureId = feature.Id }, ToSummary(feature));
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_features_project_key",
        }) { return Results.Problem(statusCode: 409, title: "Feature key already exists"); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException
            || error is DbUpdateException { InnerException: NpgsqlException }) { return Unavailable(); }
    }

    /// <summary>Checks the local workspace and its project boundary before a feature operation.</summary>
    private static Task<bool> OwnsProject(DevPrismDbContext db, Guid projectId, CancellationToken ct)
    {
        return WorkspaceAccess.Visible(db).AnyAsync(row => row.Id == projectId, ct);
    }

    /// <summary>Changes a locally authored proposal; an existing wizard delivery owns its own brief revision.</summary>
    private static async Task<IResult> EditProposal(Guid projectId, Guid featureId, ProposalEdit input, HttpContext context,
        DevPrismDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
            return Results.NotFound();
        var feature = await db.Features.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == featureId, ct);
        if (feature is null) return Results.NotFound();
        if (!context.CanManageProject() && feature.CreatedBy != db.WorkspaceUserId) return Results.StatusCode(403);
        if (feature.Version != input.Version || feature.ArchivedAt is not null || feature.DoneAt is not null
            || await db.FeatureDeliveryPlans.AnyAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, ct))
            return Results.Problem(statusCode: 409, title: "The feature changed, is closed, or has a separate delivery brief.");
        if (Validate(projectId, new(feature.Key, input.Name, input.Description, feature.Kind), clock, out var updated) is { } error) return error;
        if (updated is null) throw new InvalidOperationException();
        if (feature.Name != updated.Name || feature.Description != updated.Description)
        {
            var entry = db.Entry(feature);
            entry.Property(row => row.Name).CurrentValue = updated.Name;
            entry.Property(row => row.Description).CurrentValue = updated.Description;
            feature.Version++;
            var work = await db.TeamFeatureWork.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, ct);
            if (work is not null)
            {
                var data = TeamWorkData.Read(work);
                work.Data = (data with { Revision = data.Revision + 1, Requested = false,
                    Criteria = data.Criteria.Select(item => item with { Revision = item.Revision + 1 }).ToArray() }).Serialize();
                work.Version++;
            }
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return Results.Ok(ToSummary(feature));
    }

    /// <summary>Builds validated local fields identically for manual, chat, and board-derived creation.</summary>
    internal static IResult? Validate(Guid projectId, FeatureRequest request, TimeProvider time, out FeatureRecord? feature)
    {
        feature = null;
        var name = request.Name?.Trim();
        var key = request.Key?.Trim().ToLowerInvariant();
        var description = request.Description?.Trim() ?? string.Empty;
        if (name is not { Length: > 0 and <= 160 } || name.Contains('\0')) return Invalid("name", "Enter a feature name with 1–160 characters.");
        if (key is not { Length: > 0 and <= 80 } || !KeyPattern().IsMatch(key))
            return Invalid("key", "Use up to 80 letters, numbers and single hyphens.");
        if (description.Length > 2000 || description.Contains('\0')) return Invalid("description", "Enter at most 2000 characters without null characters.");
        if (request.Kind is not (null or FeatureRecord.Feature or FeatureRecord.UserStory)) return Invalid("kind", "Choose Feature or User Story.");
        feature = new FeatureRecord
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Name = name, Key = key, Kind = request.Kind ?? FeatureRecord.Feature,
            Description = description, CreatedAt = time.GetUtcNow(),
        };
        return null;
    }

    /// <summary>Accepts ASCII lowercase slug segments with single hyphen separators.</summary>
    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex KeyPattern();

    /// <summary>Converts persistence data into the UI's feature metadata.</summary>
    private static FeatureSummary ToSummary(FeatureRecord row) => new(row.Id, row.Key, row.Name, row.Description, row.Version, row.Kind,
        row.DoneAt, row.ArchivedAt, row.LifecycleRevision ?? 0);

    /// <summary>Reports a field-specific constraint without exposing implementation details.</summary>
    private static IResult Invalid(string field, string message) => Results.ValidationProblem(
        new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>Checks local setup without retrieving or emitting a secret.</summary>
    private static bool DatabaseConfigured(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"));

    /// <summary>Distinguishes database unavailability from empty results.</summary>
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Local features are unavailable");

    /// <summary>Client-supplied editable metadata, never project ownership.</summary>
    internal sealed record FeatureRequest(string? Key, string? Name, string? Description, string? Kind = null);
    internal sealed record ProposalEdit(long Version, string? Name, string? Description);

    /// <summary>Local feature metadata and current optimistic revision.</summary>
    internal sealed record FeatureSummary(Guid Id, string Key, string Name, string Description, long Version, string Kind,
        DateTimeOffset? DoneAt = null, DateTimeOffset? ArchivedAt = null, long LifecycleRevision = 0);

    /// <summary>One bounded local search page, with a continuation only when more rows exist.</summary>
    internal sealed record FeatureList(FeatureSummary[] Items, bool Truncated, string? NextCursor);
}
