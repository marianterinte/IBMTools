namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private static async Task<SuggestionCard[]> ValidateSuggestionCandidates(Guid projectId, SuggestionDraft[] drafts,
        DevPrismDbContext db, CancellationToken ct)
    {
        var existing = await SuggestionTitles(db, projectId, ct);
        var choices = await db.FeatureSuggestionChoices.AsNoTracking().Where(row => row.ProjectId == projectId && row.FeatureId != null)
            .Select(row => row.Key).ToArrayAsync(ct);
        var keys = choices.ToHashSet(StringComparer.Ordinal);
        var titles = existing.Select(item => ProjectBrain.Normalize(item.Title)).ToHashSet(StringComparer.Ordinal);
        var cards = new List<SuggestionCard>();
        foreach (var draft in drafts)
        {
            var key = SuggestionKey(draft);
            var title = ProjectBrain.Normalize(draft.Title);
            if (key.Length == 0 || title.Length == 0 || keys.Contains(key) || titles.Contains(title)) continue;
            keys.Add(key);
            titles.Add(title);
            var report = await SuggestionMatches(projectId, draft.Title, draft.Description, draft.Criteria, db, ct);
            cards.Add(new(Guid.NewGuid(), key, draft, report.Matches.FirstOrDefault() is { } match ? ToSuggestionMatch(match) : null));
        }
        return cards.ToArray();
    }

    private static async Task<SuggestionMatch[]> SuggestionTitles(DevPrismDbContext db, Guid id, CancellationToken ct) =>
        await db.Features.AsNoTracking().Where(row => row.ProjectId == id && row.ArchivedAt == null)
            .Select(row => new SuggestionMatch(row.Id, row.Name, "Exact title")).ToArrayAsync(ct);

    private static Task<ProjectBrain.Report> SuggestionMatches(Guid id, string title, string description, IEnumerable<string> criteria,
        DevPrismDbContext db, CancellationToken ct) => ProjectBrain.Discover(id,
            string.Join('\n', new[] { title, description }.Concat(criteria)), null, db, ct, currentOnly: true);

    private static SuggestionMatch ToSuggestionMatch(ProjectBrain.Match match) =>
        new(match.FeatureId, match.Title, match.Kind, match.Source, match.Excerpt);

    private static async Task<SuggestionConflictCheck> ReviewSuggestion(Guid projectId, Guid suggestionId,
        PlanningProposal proposal, DevPrismDbContext db, CancellationToken ct)
    {
        var report = await SuggestionMatches(projectId, proposal.Title, proposal.Description, proposal.AcceptanceCriteria, db, ct);
        var normalizedTitle = ProjectBrain.Normalize(proposal.Title);
        var duplicate = (await SuggestionTitles(db, projectId, ct)).Where(item => ProjectBrain.Normalize(item.Title) == normalizedTitle)
            .OrderBy(item => item.FeatureId).FirstOrDefault();
        var matches = report.Matches.Select(ToSuggestionMatch).ToArray();
        var reviewId = Stamp(new { projectId, suggestionId, proposal.Title, proposal.Description, proposal.AcceptanceCriteria,
            evidence = report.Matches.Select(match => match.EvidenceKey).ToArray() });
        return new(reviewId, duplicate, matches, report.Coverage == "Partial");
    }

    private static Task<IResult> CheckSuggestionConflicts(Guid projectId, Guid suggestionId, SuggestionAdoption input,
        DevPrismDbContext db, IConfiguration config, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
    {
        if (!await CanManageSuggestions(db, projectId, ct) || await FindSuggestion(projectId, suggestionId, db, ct) is not { } found)
            return Results.NotFound();
        var choice = await db.FeatureSuggestionChoices.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Key == found.Card.Key, ct);
        if (choice is { Dismissed: true } or { FeatureId: not null } || (choice?.Revision ?? 0) != input.ExpectedRevision)
            return SuggestionProblem("ChoiceChanged");
        var proposal = ApprovedDesignBrief(input.Title, input.Description, input.Criteria);
        if (proposal is null || proposal.AcceptanceCriteria.Length < 2) return Invalid("brief", "Enter a title, description and 2–4 short criteria.");
        return Results.Ok(await ReviewSuggestion(projectId, suggestionId, proposal, db, ct));
    });

    private static string SuggestionKey(SuggestionDraft draft)
    {
        var action = ProjectBrain.Normalize(draft.Action) switch
        {
            "adaugare" or "adauga" or "create" or "add" => "add",
            "editare" or "editeaza" or "modifica" or "update" or "edit" => "edit",
            "stergere" or "sterge" or "remove" or "delete" => "delete",
            "detalii" or "details" => "details",
            "arhivare" or "arhiveaza" or "archive" => "archive",
            var value => value,
        };
        var subject = ProjectBrain.Normalize(draft.Subject) switch
        {
            "produs" or "produse" or "products" => "product",
            "rezervare" or "rezervari" or "bookings" or "reservation" => "booking",
            var value => value,
        };
        if (action.Length == 0 || subject.Length == 0) return "";
        return draft.Kind == "extension" ? Short($"extension:{action}:{subject}:{ProjectBrain.Normalize(draft.Title)}", 180) : $"new:{action}:{subject}";
    }

    private static async Task<object> SuggestionBatchView(Guid projectId, SuggestionBatch batch, DevPrismDbContext db, CancellationToken ct)
    {
        var keys = batch.Cards.Select(card => card.Key).ToArray();
        var choices = await db.FeatureSuggestionChoices.AsNoTracking().Where(row => row.ProjectId == projectId && keys.Contains(row.Key))
            .ToDictionaryAsync(row => row.Key, ct);
        return new { batch.Id, batch.SchemaVersion, batch.GeneratedAt, batch.Model, batch.Focus, batch.Coverage, batch.Sources, batch.Rejected, batch.Filtered,
            cards = batch.Cards.Select(card => new { card.Id, card.Draft, card.Match, revision = choices.GetValueOrDefault(card.Key)?.Revision ?? 0,
                dismissed = choices.GetValueOrDefault(card.Key)?.Dismissed ?? false, featureId = choices.GetValueOrDefault(card.Key)?.FeatureId }).ToArray() };
    }

    private static bool CitedSourcesCurrent(IEnumerable<SuggestionFact> sources, SuggestionRegistry registry)
    {
        var current = registry.Facts.Select(item => (item.Kind, item.Label, item.Link, item.Revision)).ToHashSet();
        return sources.All(item => item.Kind.StartsWith("repository-", StringComparison.Ordinal)
            || current.Contains((item.Kind, item.Label, item.Link, item.Revision)));
    }

    private static async Task<(SuggestionBatch Batch, SuggestionCard Card)?> FindSuggestion(Guid projectId, Guid suggestionId, DevPrismDbContext db, CancellationToken ct)
    {
        var results = await SuggestionRuns(db, projectId).Where(row => row.Result != null).OrderByDescending(row => row.StartedAt)
            .ThenByDescending(row => row.Id).Take(5).Select(row => row.Result).ToArrayAsync(ct);
        foreach (var json in results)
            if (JsonSerializer.Deserialize<SuggestionBatch>(json!, SuggestionJson) is { } batch
                && batch.Cards.FirstOrDefault(card => card.Id == suggestionId) is { } card) return (batch, card);
        return null;
    }

    private static Task<IResult> SetSuggestionDisposition(Guid projectId, Guid suggestionId, SuggestionDisposition input, DevPrismDbContext db,
        IConfiguration config, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockBriefProject(projectId, db, ct) || !await CanManageSuggestions(db, projectId, ct)
            || await FindSuggestion(projectId, suggestionId, db, ct) is not { } found) return Results.NotFound();
        var choice = await db.FeatureSuggestionChoices.FindAsync([projectId, found.Card.Key], ct);
        if (choice?.FeatureId is not null || (choice?.Revision ?? 0) != input.ExpectedRevision) return SuggestionProblem("ChoiceChanged");
        if (choice is null) db.FeatureSuggestionChoices.Add(choice = new() { ProjectId = projectId, Key = found.Card.Key });
        choice.Dismissed = input.Dismissed;
        choice.Revision++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new { choice.Dismissed, choice.Revision });
    });

    private static Task<IResult> AdoptSuggestion(Guid projectId, Guid suggestionId, SuggestionAdoption input, DevPrismDbContext db,
        IConfiguration config, GitHubRepoReader repos, GitHubAuthorization github, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, config, ct, async () =>
    {
        var proposal = ApprovedDesignBrief(input.Title, input.Description, input.Criteria);
        if (proposal is null || proposal.AcceptanceCriteria.Length < 2) return Invalid("brief", "Enter a title, description and 2–4 short criteria.");
        var project = await SuggestionProject(db, projectId, ct);
        if (project is null || await FindSuggestion(projectId, suggestionId, db, ct) is not { } found) return Results.NotFound();
        var previous = await db.FeatureSuggestionChoices.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Key == found.Card.Key, ct);
        if (previous?.FeatureId is Guid prior) return await Adopted(prior);
        if (previous?.Dismissed == true || (previous?.Revision ?? 0) != input.ExpectedRevision) return SuggestionProblem("ChoiceChanged");
        if (SuggestionProjectStamp(project) != found.Batch.ProjectStamp) return SuggestionProblem("Stale");
        if (found.Batch.Coverage is { Repository: { } repo, Commit: { } commit, Branch: var branch })
        {
            var head = await Projects.ProjectCode.ReadRepository(project, repo, github,
                (token, cancel) => repos.CheckSuggestionHead(repo, branch, commit, token, cancel),
                result => result.Status, () => new GitHubRepoReader.Observation("RepositoryAuthorization"), ct);
            if (head.Status != "Ready") return SuggestionProblem(head.Status is "Changed" or "EmptyRepository" or "BranchMissing" ? "Stale" : "SourceUnavailable");
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockBriefProject(projectId, db, ct) || !await CanManageSuggestions(db, projectId, ct)) return Results.NotFound();
        var choice = await db.FeatureSuggestionChoices.FindAsync([projectId, found.Card.Key], ct);
        if (choice?.FeatureId is Guid existing) return await Adopted(existing);
        if (choice?.Dismissed == true || (choice?.Revision ?? 0) != input.ExpectedRevision) return SuggestionProblem("ChoiceChanged");
        project = await SuggestionProject(db, projectId, ct);
        if (project is null) return Results.NotFound();
        var cited = found.Batch.Sources.Where(source => found.Card.Draft.SourceIds.Contains(source.Id));
        if (SuggestionProjectStamp(project) != found.Batch.ProjectStamp
            || found.Batch.SpecsRevision != (await CurrentSpecs(db, projectId, ct))?.Revision
            || !CitedSourcesCurrent(cited, await ReadSuggestionRegistry(projectId, found.Batch.Focus, db, ct))) return SuggestionProblem("Stale");
        var check = await ReviewSuggestion(projectId, suggestionId, proposal, db, ct);
        if (check.Duplicate is { } duplicate) return SuggestionProblem("Duplicate", duplicate, check);
        if (check.Matches.Length > 0 && input.ReviewId != check.ReviewId)
            return SuggestionProblem("Overlap", check.Matches[0], check);
        var key = "suggestion-" + suggestionId.ToString("N");
        if (FeatureEndpoints.Validate(projectId, new(key, proposal.Title, proposal.Description), clock, out var feature) is { } error) return error;
        if (choice is null) db.FeatureSuggestionChoices.Add(choice = new() { ProjectId = projectId, Key = found.Card.Key });
        choice.FeatureId = feature!.Id;
        choice.Revision++;
        AddLocalFeatureBrief(db, feature, proposal, suggestionId, project.Version, clock);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Created($"/api/v1/projects/{projectId:D}/features/{feature.Id:D}", new WizardAccepted(feature.Id));

        async Task<IResult> Adopted(Guid id)
        {
            var saved = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.FeatureId == id, ct);
            return saved is { Id: var savedId } && savedId == suggestionId && SameApproval(saved.ApprovedPlan, JsonSerializer.Serialize(proposal))
                ? Results.Ok(new WizardAccepted(id)) : SuggestionProblem("ChoiceChanged", new { featureId = id });
        }
    });

    private sealed record SuggestionDisposition(long ExpectedRevision, bool Dismissed);
    private sealed record SuggestionAdoption(long ExpectedRevision, string? Title, string? Description, string?[]? Criteria, string? ReviewId);
    private sealed record SuggestionConflictCheck(string ReviewId, SuggestionMatch? Duplicate, SuggestionMatch[] Matches, bool Partial);
}
