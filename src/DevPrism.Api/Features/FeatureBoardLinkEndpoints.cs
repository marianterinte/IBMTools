// Spec: 05_DATA_MODEL and 06_CONNECTORS_AND_SYNC. Reviewed, local-only feature creation and provenance links.
namespace DevPrism.Api.Features;

using System.Data;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Persists local links only after the operator submits a recently observed card and an exact local target.</summary>
internal static class FeatureBoardLinkEndpoints
{
    internal static void MapFeatureBoardLinks(this RouteGroupBuilder api)
    {
        var scope = api.MapGroup("/projects/{projectId:guid}");
        scope.MapPost("/board-links", Save).Produces<Saved>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        scope.MapGet("/features/{featureId:guid}/board-links", List).Produces<LinkList>().Produces(404).ProducesProblem(503);
        scope.MapDelete("/features/{featureId:guid}/board-links/{linkId:guid}", Remove).Produces(204).Produces(404).ProducesProblem(503);
    }

    /// <summary>Atomically creates a feature and its link, or links an existing feature without editing it.</summary>
    private static async Task<IResult> Save(Guid projectId, Request input, BoardItemProofs proofs, TimeProvider time,
        DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        if ((input.FeatureId is null) == (input.NewFeature is null)) return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["feature"] = ["Choose an existing feature or enter one new feature."],
        });
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            if (proofs.Read(projectId, input.CardProof) is not { } card)
                return Conflict("The card observation is no longer current. Refresh the active board before linking.");
            // Lock just the active row until commit so another tab cannot switch the tracker during this write.
            var active = await db.ProjectTrackers.FromSql($"SELECT project_id, selection_id, version FROM project_trackers WHERE project_id = {projectId} FOR SHARE")
                .AsNoTracking().ToArrayAsync(ct);
            if (active is not [var selection] || selection.Version != card.Version || selection.SelectionId != card.SelectionId)
                return Conflict("The active tracker changed. Refresh the board before linking.");

            if (await db.FeatureBoardLinks.AnyAsync(row => row.ProjectId == projectId && row.SelectionId == card.SelectionId && row.ItemId == card.ItemId, ct))
                return Conflict("This card is already linked. Refresh the board to open its feature.");

            Guid featureId;
            if (input.FeatureId is { } existing)
            {
                if (!await db.Features.AnyAsync(row => row.ProjectId == projectId && row.Id == existing, ct)) return Results.NotFound();
                featureId = existing;
            }
            else
            {
                if (FeatureEndpoints.Validate(projectId, input.NewFeature!, time, out var feature) is { } invalid) return invalid;
                if (feature is null) throw new InvalidOperationException();
                feature.CreatedBy = db.WorkspaceUserId;
                db.Features.Add(feature);
                featureId = feature.Id;
            }

            db.FeatureBoardLinks.Add(new FeatureBoardLinkRecord
            {
                Id = Guid.NewGuid(), ProjectId = projectId, FeatureId = featureId, SelectionId = card.SelectionId, ItemId = card.ItemId,
                Title = card.Title, SourceUrl = card.SourceUrl, ObservedAt = card.ObservedAt,
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(new Saved(featureId));
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } conflict)
        {
            return Conflict(conflict.ConstraintName == "ux_features_project_key" ? "A feature already uses that key"
                : "This card is already linked. Refresh the board to open its feature.");
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        { return Conflict("The source or feature changed. Refresh the board before linking."); }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.SerializationFailure)
        { return Conflict("The active tracker changed. Refresh the board before linking."); }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    /// <summary>Lists stored provenance only; it does not call the tracker or imply current remote state.</summary>
    private static async Task<IResult> List(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)
                || !await db.Features.AnyAsync(row => row.ProjectId == projectId && row.Id == featureId, ct)) return Results.NotFound();
            var rows = await db.FeatureBoardLinks.AsNoTracking().Where(row => row.ProjectId == projectId && row.FeatureId == featureId)
                .OrderBy(row => row.ObservedAt).ThenBy(row => row.Id).Select(row => new Link(row.Id, row.ItemId, row.Title, row.SourceUrl, row.ObservedAt))
                .Take(101).ToArrayAsync(ct);
            return Results.Ok(new LinkList(rows.Take(100).ToArray(), rows.Length > 100));
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    /// <summary>Unlinks provenance in this feature only; no provider or feature fields are changed.</summary>
    private static async Task<IResult> Remove(Guid projectId, Guid featureId, Guid linkId, DevPrismDbContext db,
        IConfiguration configuration, CancellationToken ct)
    {
        if (!Configured(configuration)) return Unavailable();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            var removed = await db.FeatureBoardLinks.Where(row => row.ProjectId == projectId && row.FeatureId == featureId && row.Id == linkId).ExecuteDeleteAsync(ct);
            return removed == 0 ? Results.NotFound() : Results.NoContent();
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
    }

    private static bool Configured(IConfiguration config) => !string.IsNullOrWhiteSpace(config.GetConnectionString("DevPrism"));
    private static bool DatabaseError(Exception error) => error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException };
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Local feature links are unavailable");
    private static IResult Conflict(string title) => Results.Problem(statusCode: 409, title: title);

    internal sealed record Request(string? CardProof, Guid? FeatureId, FeatureEndpoints.FeatureRequest? NewFeature);
    internal sealed record Saved(Guid FeatureId);
    internal sealed record Link(Guid Id, string ItemId, string Title, string? SourceUrl, DateTimeOffset ObservedAt);
    internal sealed record LinkList(Link[] Items, bool Truncated);
}
