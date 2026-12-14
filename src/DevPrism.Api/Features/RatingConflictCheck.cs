// Spec: Documentation V2.0/09-demo-echipa.md. Narrow, deterministic half-star rule check with provenance.
namespace DevPrism.Api.Features;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class FeatureCollaboration
{
    private const string RatingDecision = "RATING-HALF-STARS";
    private const string RatingFile = "api/Program.cs";

    /// <summary>Compares the current approved rule with the local requirement or an explicitly requested Git read.</summary>
    private static Task<IResult> CheckRating(Guid projectId, Guid featureId, RatingInput input, DevPrismDbContext db,
        GitHubRepoReader git, CancellationToken ct) => ForFeature(projectId, featureId, db, ct,
        async feature => Results.Ok(await InspectRating(feature, input.Source, db, git, ct)));

    /// <summary>Accepts a human verdict only when the candidate still matches the displayed revisions.</summary>
    private static Task<IResult> ReviewRating(Guid projectId, Guid featureId, RatingReviewInput input, DevPrismDbContext db,
        GitHubRepoReader git, TimeProvider clock, CancellationToken ct) => ForFeature(projectId, featureId, db, ct, async feature =>
    {
        if (input.Fingerprint is not { Length: 64 } fingerprint || !fingerprint.All(Uri.IsHexDigit) || input.Confirmed is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["review"] = ["Select a verdict for a displayed candidate."] });
        var check = await InspectRating(feature, input.Source, db, git, ct);
        if (check.Fingerprint != fingerprint)
            return Results.Problem(statusCode: 409, title: "The evidence changed or is unavailable. Run the check again.");

        // The insert is first-writer-wins: retries and other reviewers cannot overwrite a recorded verdict.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO rating_conflict_reviews ("ProjectId", "FeatureId", "Fingerprint", "ReviewerId", "Confirmed", "ReviewedAt")
            SELECT {projectId}, {featureId}, {fingerprint}, {db.WorkspaceUserId!.Value}, {input.Confirmed.Value}, {clock.GetUtcNow()}
            WHERE EXISTS (SELECT 1 FROM features WHERE id = {featureId} AND project_id = {projectId} AND version = {feature.Version})
              AND EXISTS (SELECT 1 FROM decision_versions WHERE id = {check.Decision!.Id} AND project_id = {projectId} AND state = 'Approved')
              AND EXISTS (SELECT 1 FROM projects WHERE id = {projectId} AND version = {check.ProjectVersion})
            ON CONFLICT DO NOTHING
            """, ct);
        var saved = await LoadReview(projectId, featureId, fingerprint, db, ct);
        if (saved is null || saved.Confirmed != input.Confirmed)
            return Results.Problem(statusCode: 409, title: "The evidence or review changed. Run the check again.");
        return Results.Ok(saved);
    });

    /// <summary>Reports narrow source coverage, never a general proof that project rules agree.</summary>
    private static async Task<RatingCheck> InspectRating(FeatureRecord feature, string? source, DevPrismDbContext db,
        GitHubRepoReader git, CancellationToken ct)
    {
        if (source is not ("requirement" or "repository")) return new("Unsupported", "Select a requirement or repository check.");
        var project = await db.Projects.AsNoTracking().Where(row => row.Id == feature.ProjectId)
            .Select(row => new { row.Version, row.GitHubRepository }).SingleAsync(ct);
        var decision = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == feature.ProjectId && row.FeatureId == feature.Id
            && row.Key == RatingDecision && row.State == DecisionState.Approved)
            .Select(row => new RatingDecisionEvidence(row.Id, row.Key, row.Revision, row.Statement)).SingleOrDefaultAsync(ct);
        if (decision is null || !AllowsHalfStars().IsMatch(decision.Text))
            return new("NoRule", "Approve the RATING-HALF-STARS decision on this feature with the supported wording (e.g. Rating allows half-star ratings).", decision);

        RatingEvidence evidence;
        if (source == "requirement")
        {
            var match = WholeStarsOnly().Match(feature.Description);
            if (!match.Success) return new("NotDetected", "No explicit whole-star-only requirement matched. This check does not establish compatibility.", decision);
            evidence = new("Prism requirement", feature.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), match.Value);
        }
        else
        {
            var repository = GitHubRepoRef.Parse(project.GitHubRepository);
            if (repository is null) return new("Unavailable", "No GitHub repository is configured.", decision);
            var observed = await git.ReadMainFiles(repository, [RatingFile], ct);
            if (observed is not { Status: "Ready", Commit: { } commit, Excerpts: [var file] })
                return new("Unavailable", $"The repository rule could not be checked ({observed.Status}).", decision);
            // Recognize only the intentionally narrow DTO signature in this demo; don't infer from missing or unrelated code.
            var code = IntegerRatingDto().Match(file.Text);
            if (!code.Success) return new("NotDetected", "No supported integer RatingRequest signature matched. This does not establish compatibility.", decision,
                new("GitHub · " + RatingFile, commit, "Signature not observed.", $"https://github.com/{repository}/blob/{commit}/{RatingFile}"));
            evidence = new("GitHub · " + RatingFile, commit, code.Value.Trim(), $"https://github.com/{repository}/blob/{commit}/{RatingFile}");
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { feature.ProjectId, feature.Id, feature.Version, ProjectVersion = project.Version, source, decision, evidence }))));
        var review = await LoadReview(feature.ProjectId, feature.Id, fingerprint, db, ct);
        return new("Candidate", "The approved half-star rule may conflict with whole-number input. Review both sources.", decision, evidence,
            fingerprint, review, project.Version);
    }

    /// <summary>Finds the recorded verdict for the exact current evidence.</summary>
    private static Task<RatingReview?> LoadReview(Guid projectId, Guid featureId, string fingerprint, DevPrismDbContext db, CancellationToken ct) =>
        (from review in db.RatingConflictReviews.AsNoTracking()
         join user in db.WorkspaceUsers on review.ReviewerId equals user.Id
         where review.ProjectId == projectId && review.FeatureId == featureId && review.Fingerprint == fingerprint
         select new RatingReview(user.Name, review.Confirmed, review.ReviewedAt)).SingleOrDefaultAsync(ct);

    [GeneratedRegex(@"(?im)^(?:rating allows half-star ratings|ratingul acceptă jumătăți de stea)\.?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AllowsHalfStars();

    [GeneratedRegex(@"(?im)^(?:rating accepts only whole stars|ratingul acceptă doar stele întregi)\.?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex WholeStarsOnly();

    [GeneratedRegex(@"(?m)^[ \t]*(?:(?:public|internal|sealed|readonly)\s+)*record\s+(?:struct\s+)?RatingRequest\s*\(\s*int\s+Rating\s*\)\s*;", RegexOptions.CultureInvariant)]
    private static partial Regex IntegerRatingDto();

    internal sealed record RatingInput(string? Source);
    internal sealed record RatingReviewInput(string? Source, string? Fingerprint, bool? Confirmed);
    internal sealed record RatingDecisionEvidence(Guid Id, string Key, int Revision, string Text);
    internal sealed record RatingEvidence(string Source, string Revision, string Text, string? Url = null);
    internal sealed record RatingReview(string Reviewer, bool Confirmed, DateTimeOffset ReviewedAt);
    internal sealed record RatingCheck(string Status, string Message, RatingDecisionEvidence? Decision = null, RatingEvidence? Compared = null,
        string? Fingerprint = null, RatingReview? Review = null, long ProjectVersion = 0);
}
