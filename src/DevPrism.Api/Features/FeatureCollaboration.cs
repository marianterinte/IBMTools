// Spec: Documentation V2.0/09-demo-echipa.md. Feature discussion and human review of bounded rule checks.
namespace DevPrism.Api.Features;

using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Lets project members discuss and inspect a feature without changing external systems.</summary>
internal static partial class FeatureCollaboration
{
    /// <summary>Maps member operations under the feature and its authenticated project scope.</summary>
    internal static void MapFeatureCollaboration(this RouteGroupBuilder api)
    {
        var feature = api.MapGroup("/projects/{projectId:guid}/features/{featureId:guid}");
        feature.MapGet("/comments", ReadComments).Produces<CommentList>().Produces(404).ProducesProblem(503);
        feature.MapPost("/comments", AddComment).AllowProjectMember().Produces<Comment>(201)
            .ProducesValidationProblem().Produces(404).ProducesProblem(503);
        feature.MapPost("/rating-conflict/check", CheckRating).AllowProjectMember().Produces<RatingCheck>().Produces(404).ProducesProblem(503);
        feature.MapPost("/rating-conflict/review", ReviewRating).AllowProjectMember().Produces<RatingReview>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Reads the newest 50 comments and returns them in conversation order.</summary>
    private static Task<IResult> ReadComments(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct) =>
        ForFeature(projectId, featureId, db, ct, async _ =>
        {
            var rows = await (from comment in db.FeatureComments.AsNoTracking()
                              join user in db.WorkspaceUsers on comment.AuthorId equals user.Id
                              where comment.ProjectId == projectId && comment.FeatureId == featureId
                              orderby comment.CreatedAt descending, comment.Id descending
                              select new Comment(comment.Id, user.Name, comment.Text, comment.CreatedAt)).Take(51).ToArrayAsync(ct);
            return Results.Ok(new CommentList(rows.Take(50).Reverse().ToArray(), rows.Length > 50));
        });

    /// <summary>Stores plain text with the author assigned by the server, not the request body.</summary>
    private static Task<IResult> AddComment(Guid projectId, Guid featureId, CommentInput input, DevPrismDbContext db,
        TimeProvider clock, CancellationToken ct) => ForFeature(projectId, featureId, db, ct, async _ =>
    {
        var text = input.Text?.Trim();
        if (text is not { Length: > 0 and <= 2000 } || text.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\r' or '\t')))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = ["Enter a comment of 1–2000 characters."] });
        var user = await db.WorkspaceUsers.AsNoTracking().SingleOrDefaultAsync(row => row.Id == db.WorkspaceUserId, ct);
        if (user is null) return Results.Unauthorized();
        var comment = new FeatureComment { Id = Guid.NewGuid(), ProjectId = projectId, FeatureId = featureId,
            AuthorId = user.Id, Text = text, CreatedAt = clock.GetUtcNow() };
        db.FeatureComments.Add(comment);
        await db.SaveChangesAsync(ct);
        return Results.Json(new Comment(comment.Id, user.Name, text, comment.CreatedAt), statusCode: 201);
    });

    /// <summary>Checks that both route identifiers refer to the same feature before accessing its data.</summary>
    private static async Task<IResult> ForFeature(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct,
        Func<FeatureRecord, Task<IResult>> action)
    {
        try
        {
            var feature = await db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == featureId, ct);
            return feature is null ? Results.NotFound() : await action(feature);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        { return Results.NotFound(); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException })
        { return Results.Problem(statusCode: 503, title: "Feature collaboration data is currently unavailable."); }
    }

    internal sealed record CommentInput(string? Text);
    internal sealed record Comment(Guid Id, string Author, string Text, DateTimeOffset CreatedAt);
    internal sealed record CommentList(Comment[] Items, bool Truncated);
}
