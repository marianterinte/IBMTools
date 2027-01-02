namespace DevPrism.Api.Ai;

using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Features;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private static void MapProjectSpecs(RouteGroupBuilder project)
    {
        project.MapGet("/specs", ReadProjectSpecs);
        project.MapPut("/specs", ApproveProjectSpecs);
        project.MapPost("/features/{featureId:guid}/delivery/specs-review", RecordProjectSpecsReview);
    }

    private static Task<IResult> ReadProjectSpecs(Guid projectId, long? before, DevPrismDbContext db, IConfiguration config, CancellationToken ct) =>
        InProject(projectId, db, config, ct, async () =>
        {
            var revisions = await db.ProjectSpecRevisions.AsNoTracking().Where(row => row.ProjectId == projectId && (before == null || row.Revision < before))
                .OrderByDescending(row => row.Revision).Take(11).ToArrayAsync(ct);
            return Results.Ok(new { revisions = revisions.Take(10).Select(ReadSpecs).ToArray(), nextBefore = revisions.Length > 10 ? revisions[9].Revision : (long?)null });
        });

    private static Task<IResult> ApproveProjectSpecs(Guid projectId, SpecsApproval input, DevPrismDbContext db,
        IConfiguration config, RatingCodingPilot pilot, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
    {
        if (input.Document is not { } document || !ValidSpecs(document))
            return Invalid("document", "Enter a project goal, up to eight named rules, and a reason. API checks require a simple /api/ path and expected text.");
        if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is running. Approve the revision once it finishes.");
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await LockBriefProject(projectId, db, ct) || !await CanManageSuggestions(db, projectId, ct)
                || db.WorkspaceUserId is not Guid actor) return Results.NotFound();
            if (await db.FeatureDeliveryPlans.AnyAsync(row => row.ProjectId == projectId && WizardPublicationStates.Contains(row.State), ct))
                return Conflict("Finish or reconcile the current publication before approving a new Project Specs revision.");
            var latest = await CurrentSpecs(db, projectId, ct);
            if ((latest?.Revision ?? 0) != input.ExpectedRevision) return Conflict("Project Specs changed. Open the current revision before approving changes.");
            var row = new ProjectSpecRevision { ProjectId = projectId, Revision = (latest?.Revision ?? 0) + 1, ApprovedBy = actor,
                ApprovedAt = DatabaseTime(clock), Document = JsonSerializer.Serialize(document, SuggestionJson) };
            db.ProjectSpecRevisions.Add(row);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(ReadSpecs(row));
        }
        finally { pilot.Slot.Release(); }
    });

    private static bool ValidSpecs(SpecsDocument document) => ValidSpecText(document.Goal, 900, multiline: true)
        && ValidSpecText(document.Reason, 300, multiline: true) && document.Rules is { Length: <= 8 }
        && document.Rules.All(rule => rule is not null && ValidSpecText(rule.Title, 90) && ValidSpecText(rule.Behavior, 400, multiline: true)
            && (rule.Kind == "manual" && rule.Path is null && rule.Contains is null
                || rule.Kind == "apiContains" && rule.Path is { Length: <= 120 } path && SpecsPath().IsMatch(path)
                    && ValidSpecText(rule.Contains, 180)))
        && document.Rules.Select(rule => ProjectBrain.Normalize(rule.Title)).Distinct(StringComparer.Ordinal).Count() == document.Rules.Length;

    private static bool ValidSpecText(string? value, int limit, bool multiline = false) => value is { Length: > 0 } && value.Length <= limit
        && !string.IsNullOrWhiteSpace(value) && !Sensitive(value) && !value.Contains("<!--", StringComparison.Ordinal)
        && !value.Any(ch => char.IsControl(ch) && !(multiline && ch is '\r' or '\n' or '\t'));

    [GeneratedRegex(@"\A/api/[A-Za-z0-9_-]+(?:/[A-Za-z0-9_-]+)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex SpecsPath();

    internal static async Task<SpecsRevision?> CurrentSpecs(DevPrismDbContext db, Guid id, CancellationToken ct) =>
        await db.ProjectSpecRevisions.AsNoTracking().Where(row => row.ProjectId == id).OrderByDescending(row => row.Revision).FirstOrDefaultAsync(ct) is { } row
            ? ReadSpecs(row) : null;

    private static SpecsRevision ReadSpecs(ProjectSpecRevision row) => new(row.Revision, row.ApprovedAt, row.ApprovedBy,
        JsonSerializer.Deserialize<SpecsDocument>(row.Document, SuggestionJson)!);

    internal static string[] SpecsGuidance(SpecsRevision? specs) => specs is null ? [] :
        [$"Product goal (Project Specs revision {specs.Revision}): {specs.Document.Goal}",
            .. specs.Document.Rules.Select(rule => $"Preserve {rule.Title}: {rule.Behavior}")];

    internal static Task<bool> SpecsCurrent(Guid projectId, long? revision, DevPrismDbContext db, CancellationToken ct) =>
        SpecsVersionMatches(projectId, revision ?? 0, db, ct);

    private static async Task<bool> SpecsVersionMatches(Guid id, long expected, DevPrismDbContext db, CancellationToken ct) =>
        ((await db.ProjectSpecRevisions.Where(row => row.ProjectId == id).MaxAsync(row => (long?)row.Revision, ct)) ?? 0) == expected;

    private static async Task<IResult?> SpecsDeliveryProblem(Guid projectId, WizardEvidence evidence, DevPrismDbContext db, CancellationToken ct)
    {
        var specs = await CurrentSpecs(db, projectId, ct);
        if (specs is null) return null;
        if (evidence.Specs is not { } checks || checks.Revision != specs.Revision || checks.Head != evidence.Run.Commit)
            return Conflict("Project Specs changed or were not checked for this commit. Verify the current Project Specs in Delivery.");
        var required = specs.Document.Rules.Where(rule => rule.Kind == "apiContains").Select(rule => rule.Title);
        if (!checks.AutomaticPassed || !checks.Results.Select(result => result.Title).SequenceEqual(required)
            || (specs.Document.Rules.Any(rule => rule.Kind == "manual") && checks.Manual is null))
            return Conflict("Required Project Specs checks are incomplete. Finish the regression review in Delivery first.");
        return null;
    }

    private static Task<IResult> RecordProjectSpecsReview(Guid projectId, Guid featureId, SpecsReviewInput input, DevPrismDbContext db,
        IConfiguration config, DotNetReactBootstrap runner, RatingCodingPilot pilot, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, config, ct, async () =>
    {
        if (!GitHubRepoReader.ValidCommit(input.Head) || input.ExpectedRevision <= 0) return Invalid("head", "Review the exact tested commit and Project Specs revision.");
        if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is running. Try again when it finishes.");
        try
        {
            var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.FeatureId == featureId, ct);
            if (row is null || db.WorkspaceUserId is not Guid actor) return Results.NotFound();
            var view = WizardView(row);
            if (view.Evidence is not { Run: { Status: "Passed", Commit: { } head }, Diff: { } diff } evidence || input.Head != head
                || view.State is not ("ReadyToPublish" or "Published" or "PublishPartial" or "PublishUnknown")
                || !await FeatureWorkIsOpen(projectId, featureId, db, ct)) return Conflict("This commit is not the current tested delivery.");
            var specs = await CurrentSpecs(db, projectId, ct);
            if (specs is null || specs.Revision != input.ExpectedRevision) return Conflict("Project Specs changed. Reload the current rules.");
            var target = ReadWizardSnapshot(row);
            var managed = await ReadManagedDeliveryProject(projectId, target, db, ct);
            if (view.Publication?.PullRequest?.Merged == true) return Conflict("This delivery has already been merged.");
            if (target.ManagedWorkspace is not null && managed is null || await runner.ReadFeatureDiff(projectId, view.Repository, view.Base, head, ct, managed) != diff)
                return Conflict("The original tested diff could not be verified.");
            if (input.ConfirmedManual && (!specs.Document.Rules.Any(rule => rule.Kind == "manual")
                || evidence.Specs is not { AutomaticPassed: true } checkedSpecs || checkedSpecs.Head != head || checkedSpecs.Revision != specs.Revision))
                return Conflict("Run the current Project Specs checks before confirming manual behavior.");
            var checks = input.ConfirmedManual
                ? evidence.Specs! with { Manual = new(actor, DatabaseTime(clock)) }
                : new SpecsChecks(specs.Revision, head, await runner.CheckSpecsCommit(projectId, view.Repository, head, managed, specs, ct),
                    evidence.Specs is { } previous && previous.Revision == specs.Revision && previous.Head == head ? previous.Manual : null);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await LockBriefProject(projectId, db, ct) || !await CanManageSuggestions(db, projectId, ct)
                || !await SpecsCurrent(projectId, specs.Revision, db, ct)) return Conflict("Project Specs or project access changed during review.");
            row.Evidence = JsonSerializer.Serialize(evidence with { Specs = checks });
            row.UpdatedAt = DatabaseTime(clock);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(checks);
        }
        finally { pilot.Slot.Release(); }
    });

    internal sealed record SpecsRule(string Title, string Behavior, string Kind, string? Path = null, string? Contains = null);
    internal sealed record SpecsDocument(string Goal, string Reason, SpecsRule[] Rules);
    internal sealed record SpecsRevision(long Revision, DateTimeOffset ApprovedAt, Guid ApprovedBy, SpecsDocument Document);
    internal sealed record SpecsChecks(long Revision, string Head, SpecsCheckResult[] Results, SpecsManualReview? Manual)
    {
        public bool AutomaticPassed => Results.All(result => result.Status == "Passed");
    }
    internal sealed record SpecsCheckResult(string Title, string Status);
    internal sealed record SpecsManualReview(Guid Actor, DateTimeOffset ReviewedAt);
    private sealed record SpecsApproval(long ExpectedRevision, SpecsDocument? Document);
    private sealed record SpecsReviewInput(string? Head, long ExpectedRevision, bool ConfirmedManual);
}
