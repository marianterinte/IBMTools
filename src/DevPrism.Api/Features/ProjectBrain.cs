// Documentation V3/02-project-brain.md — bounded, local discovery from authoritative project records.
namespace DevPrism.Api.Features;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class ProjectBrain
{
    private const int SourceLimit = 300;
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "from", "with", "this", "that", "user", "users", "vreau", "care", "este",
        "pentru", "prin", "acest", "trebuie", "have", "should", "must", "cannot", "never", "only",
        "imi", "din", "sau", "unui", "unei", "unor", "please", "implementeaza", "implement", "functionalitate", "functionality",
    };
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["adauga"] = "create", ["adaug"] = "create", ["adaugare"] = "create", ["adaugarea"] = "create", ["adaugarii"] = "create", ["adaugam"] = "create",
        ["add"] = "create", ["adding"] = "create", ["creation"] = "create", ["creare"] = "create", ["creeaza"] = "create",
        ["produs"] = "product", ["produse"] = "product", ["produsul"] = "product", ["produsului"] = "product", ["produselor"] = "product", ["products"] = "product",
        ["cauta"] = "search", ["cautare"] = "search", ["cautarea"] = "search", ["searching"] = "search",
        ["editare"] = "edit", ["editeaza"] = "edit", ["modifica"] = "edit", ["update"] = "edit",
        ["sterge"] = "delete", ["stergere"] = "delete", ["remove"] = "delete", ["removal"] = "delete",
        ["booking"] = "reservation", ["bookings"] = "reservation", ["reservations"] = "reservation", ["rezervare"] = "reservation", ["rezervari"] = "reservation",
        ["poza"] = "image", ["imagine"] = "image", ["imagini"] = "image", ["photo"] = "image",
        ["pret"] = "price", ["pretul"] = "price",
    };
    private static readonly HashSet<string> Actions = new(StringComparer.Ordinal) { "create", "search", "edit", "delete" };
    private static readonly HashSet<string> Domains = new(StringComparer.Ordinal) { "product", "reservation" };
    private static readonly HashSet<string> GenericTargets = new(StringComparer.Ordinal)
    { "modal", "dialog", "form", "formular", "lista", "list", "page", "pagina", "camp", "field", "buton", "button", "image", "price" };

    internal static void MapProjectBrain(this RouteGroupBuilder api) => api
        .MapPost("/projects/{projectId:guid}/feature-memory/check", Check).AllowProjectMember()
        .Produces<Report>().ProducesValidationProblem().Produces(404).ProducesProblem(503);

    /// <summary>Reads only the authorized project and never invokes an external provider or model.</summary>
    private static async Task<IResult> Check(Guid projectId, Input input, DevPrismDbContext db, CancellationToken ct)
    {
        var text = input.Text?.Trim();
        if (text is not { Length: >= 8 and <= 3200 } || text.Contains('\0'))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = ["Enter 8–3,200 characters to check."] });
        try
        {
            return Results.Ok(await Discover(projectId, text, input.ExcludeFeatureId, db, ct));
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        { return Results.Problem(statusCode: 503, title: "Project memory is unavailable."); }
    }

    /// <summary>Uses one evidence projection for draft suggestions and the saved feature review.</summary>
    internal static async Task<Report> Discover(Guid projectId, string text, Guid? exclude, DevPrismDbContext db, CancellationToken ct,
        IReadOnlySet<string>? resolved = null, bool currentOnly = false)
    {
        var features = await db.Features.AsNoTracking().Where(row => row.ProjectId == projectId && row.Id != exclude && (!currentOnly || row.ArchivedAt == null))
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id).Take(SourceLimit + 1).ToArrayAsync(ct);
        if (features.Length == 0) return new("Empty", 0, []);
        var scoped = features.Take(SourceLimit).ToDictionary(row => row.Id);
        var ids = scoped.Keys.ToArray();
        var decisions = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId)
            && row.State == DecisionState.Approved).OrderBy(row => row.Id).Take(SourceLimit + 1).ToArrayAsync(ct);
        var saved = await db.FeatureDeliveryPlans.AsNoTracking().Where(row => row.ProjectId == projectId && row.FeatureId != null
            && ids.Contains(row.FeatureId.Value)).Select(row => new { FeatureId = row.FeatureId!.Value, row.ApprovedPlan, row.Publication, row.UpdatedAt })
            .ToDictionaryAsync(row => row.FeatureId, ct);
        var reviews = (await db.TeamFeatureWork.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId)).ToArrayAsync(ct))
            .ToDictionary(row => row.FeatureId, TeamWorkData.Read);
        var candidates = new List<Match>();
        var query = Prepare(text);
        var currentRepo = await db.Projects.Where(row => row.Id == projectId).Select(row => row.GitHubRepository).SingleOrDefaultAsync(ct);
        foreach (var feature in scoped.Values)
        {
            var work = reviews.GetValueOrDefault(feature.Id);
            var delivery = saved.GetValueOrDefault(feature.Id);
            var revision = feature.Version.ToString(CultureInfo.InvariantCulture);
            Add(feature, "Feature", revision, feature.Name + "\n" + feature.Description, work?.Pull);
            if (work is { Criteria.Length: > 0 })
                foreach (var criterion in work.Criteria) Add(feature, $"Criterion {criterion.Id:D}", criterion.Revision.ToString(CultureInfo.InvariantCulture), criterion.Text, work.Pull);
            else
                foreach (var criterion in LegacyCriteria(delivery?.ApprovedPlan)) Add(feature, "Recorded criterion", revision, criterion, work?.Pull);
        }
        foreach (var decision in decisions.Take(SourceLimit)) Add(scoped[decision.FeatureId], $"Decision {decision.Key}",
            decision.Revision.ToString(CultureInfo.InvariantCulture), decision.Statement, reviews.GetValueOrDefault(decision.FeatureId)?.Pull);
        var sorted = candidates.OrderBy(item => resolved?.Contains(item.EvidenceKey) == true)
            .ThenByDescending(item => item.Rank).ThenBy(item => item.Key, StringComparer.Ordinal).ThenBy(item => item.EvidenceKey, StringComparer.Ordinal);
        // Keep each unresolved conflict available for review, including distinct rules on the same feature.
        var results = sorted.DistinctBy(item => resolved is not null && item.Kind == "Possible conflict"
            ? (item.FeatureId, item.Kind, item.EvidenceKey) : (item.FeatureId, item.Kind, "")).Take(6).ToArray();
        return new(features.Length > SourceLimit || decisions.Length > SourceLimit || results.Length > 5 ? "Partial" : "Checked", scoped.Count, results.Take(5).ToArray());

        void Add(FeatureRecord feature, string source, string revision, string evidence, TeamPullObservation? pull)
        {
            if (Compare(query, evidence) is not { } match) return;
            var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            { feature.Id, feature.Version, feature.LifecycleRevision, source, revision, evidence, text, pull?.PullId, pull?.Head })));
            var state = feature.ArchivedAt is not null ? "Archived" : feature.DoneAt is not null ? "Done locally" : "Open";
            var legacy = saved.GetValueOrDefault(feature.Id);
            var observation = pull is null ? LegacyPull(legacy?.Publication, legacy?.UpdatedAt, currentRepo)
                : !string.Equals(currentRepo, pull.Repo, StringComparison.OrdinalIgnoreCase) ? null
                : new PullSummary(pull.Url, pull.Number, pull.State, pull.ObservedAt, pull.MergedAt, pull.Author, pull.MergedBy);
            candidates.Add(new(feature.Id, feature.Key, feature.Name, match.Kind, source, revision,
                match.Excerpt, match.ProposedExcerpt, match.Shared, state, observation, match.Rank, key));
        }
    }

    /// <summary>Reuses earlier delivery receipts without inferring actors or merge timestamps that were never recorded.</summary>
    private static PullSummary? LegacyPull(string? publication, DateTimeOffset? observedAt, string? repo)
    {
        if (publication is null || observedAt is null || Projects.GitHubRepoRef.Parse(repo) is not { } target) return null;
        try
        {
            var result = JsonSerializer.Deserialize<ProjectChatEndpoints.WizardPublication>(publication)?.Result.PullRequest;
            if (result is not { Number: > 0 } || !string.Equals(result.Url, $"https://github.com/{target}/pull/{result.Number}", StringComparison.OrdinalIgnoreCase)) return null;
            return new(result.Url, result.Number, result.Merged ? "Merge recorded" : "PR recorded", observedAt.Value, null, null, null);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Ranks local evidence; opposite polarity is a candidate, never a verified business conflict.</summary>
    internal static double Relevance(string query, string source) => Compare(Prepare(query), source)?.Rank ?? 0;

    /// <summary>Allows weaker evidence for AI review, while excluding unrelated records and opposite feature actions.</summary>
    internal static double SemanticRelevance(string query, string source, bool approvedDecision = false)
    {
        var rank = Relevance(query, source);
        if (rank > 0) return rank;
        var proposed = RetrievalTerms(query);
        var existing = RetrievalTerms(source);
        if (proposed.Any(Actions.Contains) && existing.Any(Actions.Contains)
            && !proposed.Intersect(existing).Any(Actions.Contains)) return 0;
        var shared = proposed.Intersect(existing).Where(term => !Actions.Contains(term) && !GenericTargets.Contains(term)).ToArray();
        return shared.Length >= 2 || approvedDecision && shared.Any(Domains.Contains)
            ? (double)shared.Length / Math.Max(proposed.Count, existing.Count) : 0;
    }

    private static Similarity? Compare(SearchSegment[] query, string source)
    {
        Similarity? best = null;
        foreach (var excerpt in Segments(source))
        {
            var normalized = Normalize(excerpt);
            var terms = Terms(normalized);
            foreach (var input in query)
            {
                var shared = input.Terms.Intersect(terms).Order(StringComparer.Ordinal).ToArray();
                var exact = normalized.Length >= 8 && input.Text == normalized;
                if (!exact && shared.Length < 2) continue;
                var overlap = 2d * shared.Length / Math.Max(1, input.Terms.Count + terms.Count);
                var sameIntent = shared.Any(Actions.Contains) && shared.Any(term => !Actions.Contains(term) && !GenericTargets.Contains(term));
                var differentAction = !sameIntent && input.Terms.Any(Actions.Contains) && terms.Any(Actions.Contains);
                if (!exact && (!sameIntent && (overlap < .42 || differentAction))) continue;
                var conflict = overlap >= .66 && Negation().IsMatch(input.Text) != Negation().IsMatch(normalized)
                    && !ExceptionClause().IsMatch(input.Text) && !ExceptionClause().IsMatch(normalized);
                var kind = conflict ? "Possible conflict" : exact || overlap >= .83 ? "Possible duplicate" : sameIntent ? "Similar feature" : "Overlap";
                var rank = conflict ? 3 + overlap : exact ? 2.5 : sameIntent ? 1 + overlap : overlap;
                if (best is null || rank > best.Rank)
                    best = new(kind, excerpt[..Math.Min(360, excerpt.Length)], input.Excerpt[..Math.Min(360, input.Excerpt.Length)], shared.Take(8).ToArray(), rank);
            }
        }
        return best;
    }

    private static SearchSegment[] Prepare(string text) => Segments(text).Select(excerpt =>
    {
        var normalized = Normalize(excerpt);
        return new SearchSegment(excerpt, normalized, Terms(normalized));
    }).ToArray();

    private static IEnumerable<string> LegacyCriteria(string? json)
    {
        if (json is null) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("AcceptanceCriteria", out var items) && items.ValueKind == JsonValueKind.Array
                ? items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray() : [];
        }
        catch (JsonException) { return []; }
    }

    private static string[] Segments(string value) => SentenceBreak().Split(value, 24).Select(item => item.Trim()).Where(item => item.Length > 0).ToArray();
    internal static string Normalize(string value) => string.Join(' ', Word().Matches(new string(value.Normalize(NormalizationForm.FormD)
        .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant()).Select(word => word.Value));
    internal static HashSet<string> RetrievalTerms(string value) => Terms(Normalize(value));
    private static HashSet<string> Terms(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Where(word => word.Length >= 3 && !Common.Contains(word)).Select(word => Aliases.GetValueOrDefault(word, word)).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"[\p{L}\p{Nd}]+", RegexOptions.NonBacktracking)] private static partial Regex Word();
    [GeneratedRegex(@"[\r\n]+|[.!?]\s+", RegexOptions.NonBacktracking)] private static partial Regex SentenceBreak();
    [GeneratedRegex(@"\b(?:not|never|cannot|forbidden|interzis|interzisa|niciodata|nu)\b", RegexOptions.NonBacktracking)] private static partial Regex Negation();
    [GeneratedRegex(@"\b(?:except|unless|exceptand|exceptie)\b", RegexOptions.NonBacktracking)] private static partial Regex ExceptionClause();

    internal sealed record Input(string? Text, Guid? ExcludeFeatureId);
    private sealed record SearchSegment(string Excerpt, string Text, HashSet<string> Terms);
    private sealed record Similarity(string Kind, string Excerpt, string ProposedExcerpt, string[] Shared, double Rank);
    internal sealed record PullSummary(string Url, int Number, string State, DateTimeOffset ObservedAt, DateTimeOffset? MergedAt,
        TeamGitHubActor? Author, TeamGitHubActor? MergedBy);
    internal sealed record Match(Guid FeatureId, string Key, string Title, string Kind, string Source, string Revision,
        string Excerpt, string ProposedExcerpt, string[] Shared, string Status, PullSummary? Pull, double Rank, string EvidenceKey);
    internal sealed record Report(string Coverage, int Sources, Match[] Matches);
}
