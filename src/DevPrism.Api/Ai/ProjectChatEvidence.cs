// Spec: 09_CHAT_AND_ACTIONS. Bounded, read-only evidence for Ask Prism's project investigation.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private const int EvidenceFeatureLimit = 12;
    private const int EvidenceCardLimit = 12;

    /// <summary>Checks coverage without sending any data to IBM, and returns metadata rather than source contents.</summary>
    private static Task<IResult> InspectEvidence(Guid projectId, EvidenceQuery input, DevPrismDbContext db, IConfiguration configuration,
        GitHubRepoReader repos, DotNetReactBootstrap runner, GitHubAuthorization github, ILoggerFactory logs, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var text = input.Text?.Trim();
            if (text is not { Length: > 0 and <= 2200 } || text.Contains('\0')) return Invalid("text", "Introdu o întrebare de cel mult 2200 de caractere.");
            var focus = input.FocusFeatureId is Guid id
                ? await db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == id, ct) : null;
            if (input.FocusFeatureId.HasValue && focus is null) return Results.NotFound();
            var evidence = await CollectEvidence(projectId, focus?.Name ?? text, db, repos, runner, github, logs, ct, focus);
            return Results.Ok(evidence.Sources);
        });

    /// <summary>Only server-resolved targets may be read. One failing external source does not hide the others.</summary>
    private static async Task<EvidenceSnapshot> CollectEvidence(Guid projectId, string topic, DevPrismDbContext db,
        GitHubRepoReader repos, DotNetReactBootstrap runner, GitHubAuthorization github, ILoggerFactory logs, CancellationToken ct, FeatureRecord? focus = null)
    {
        var terms = EvidenceTerms(topic);
        var target = await Repository(projectId, db, ct);
        var tracker = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
        var facts = new List<PlanningFact>();
        var sources = new List<EvidenceSource>();
        var work = await ReadEvidenceRegistry(projectId, terms, db, facts, sources, ct, focus);
        var repo = GitHubRepoRef.Parse(target);
        var useMain = repo is not null && runner.IsFeatureConfigured(projectId, repo);
        // Run independent network reads concurrently, without sharing a DbContext across concurrent queries.
        var gitRead = repo is null ? Task.FromResult<GitHubRepoReader.Observation?>(null) : ReadGit(repo, useMain);
        var boardRead = tracker is { Provider: SourceSelection.GitHub }
            ? GitHubProjectsEndpoints.ObserveSelection(projectId, tracker.Id, github, db, logs, ct)
            : Task.FromResult<(GitHubProjectsRemote.Observation? Observation, IResult? Error)>((null, null));
        await Task.WhenAll(gitRead, boardRead);
        var git = await gitRead;
        var (boardResult, boardError) = await boardRead;
        if (boardResult is null && boardError is IStatusCodeHttpResult failure)
            boardResult = new(failure.StatusCode == 409 ? "Busy" : failure.StatusCode == 503 ? "Unavailable" : "AccessUnconfirmed");
        if (git is not null && !string.Equals(target, await Repository(projectId, db, ct), StringComparison.OrdinalIgnoreCase)) git = new("Changed");
        if (tracker is not null && tracker != await ProjectTrackerEndpoints.LoadActive(projectId, db, ct)) boardResult = new("Changed");
        AddGitEvidence(repo, target, useMain, git, facts, sources);
        await AddBoardEvidence(projectId, tracker, boardResult, work, terms, db, facts, sources, ct);
        return new(facts.ToArray(), sources.ToArray());

        async Task<GitHubRepoReader.Observation?> ReadGit(string repository, bool main) =>
            await repos.Investigate(repository, string.Join(' ', terms), main, ct);
    }

    private static string[] EvidenceTerms(string topic) => PlanningWord().Matches(NormalizeChat(topic)).Select(match => match.Value)
        .Where(word => !CommonWords.Contains(word) && !EvidenceGenericWords.Contains(word)).Distinct(StringComparer.Ordinal).Take(12).ToArray();

    private static readonly HashSet<string> EvidenceGenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "feature-uri", "features", "functionalitati", "implementate", "implementat", "implemented", "cod", "codul", "code", "repo",
        "actual", "current", "sunt", "referitor", "git", "github", "prism", "history", "istoric", "istoricul", "proiect", "proiectul",
        "vreau", "zici", "spui", "spune", "uita", "verifica", "what", "which", "show", "list", "status", "acum", "imi", "deja",
    };

    /// <summary>Samples matching records first, then fills with recent project records, not just keyword hits.</summary>
    private static async Task<RegistryEvidence[]> ReadEvidenceRegistry(Guid projectId, string[] terms, DevPrismDbContext db,
        List<PlanningFact> facts, List<EvidenceSource> sources, CancellationToken ct, FeatureRecord? focus)
    {
        var all = db.Features.AsNoTracking().Where(row => row.ProjectId == projectId);
        var needles = terms.Select(word => "%" + word + "%").ToArray();
        if (focus is not null) all = all.Where(row => row.Id == focus.Id);
        else all = all.Where(row => row.ArchivedAt == null);
        var matches = needles.Length == 0 ? [] : await all.Where(row => needles.Any(term => EF.Functions.ILike(row.Key + " " + row.Name + " " + row.Description, term)))
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Key).Take(EvidenceFeatureLimit).ToArrayAsync(ct);
        var matched = matches.Select(row => row.Id).ToArray();
        var recent = matches.Length == EvidenceFeatureLimit ? [] : await all.Where(row => !matched.Contains(row.Id))
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Key).Take(EvidenceFeatureLimit - matches.Length).ToArrayAsync(ct);
        var selected = matches.Concat(recent).ToArray();
        var total = await all.CountAsync(ct);
        var registry = $"/projects/{projectId:D}/features";
        sources.Add(new("Registrul Prism", selected.Length == 0 ? "empty" : selected.Length < total ? "partial" : "read",
            $"{selected.Length} din {total} înregistrări consultate.", registry));
        facts.Add(new("registry-coverage", registry, null, $"Read {selected.Length} of {total} registry records. Registry entries alone are not proof of implementation."));
        if (selected.Length == 0) return [];

        var ids = selected.Select(row => row.Id).ToArray();
        var delivery = await db.FeatureDeliveryPlans.AsNoTracking().Where(row => row.ProjectId == projectId && row.FeatureId.HasValue && ids.Contains(row.FeatureId.Value))
            .Select(row => new { Id = row.FeatureId!.Value, row.State, row.Evidence, row.Publication }).ToDictionaryAsync(row => row.Id, ct);
        var decisions = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId)
            && row.State == DecisionState.Approved).OrderBy(row => row.Key).ThenBy(row => row.Id).Take(9)
            .Select(row => new { row.Key, row.FeatureId, row.Revision, row.Statement }).ToArrayAsync(ct);
        var records = new List<RegistryEvidence>();
        foreach (var row in selected)
        {
            var url = $"{registry}/{row.Id:D}";
            var summary = $"{row.Kind}: {row.Name}. {Brief(row.Description, 400)}";
            string? issue = null;
            if (delivery.TryGetValue(row.Id, out var record))
            {
                var run = ReadSaved<WizardEvidence>(record.Evidence)?.Run;
                var publication = ReadSaved<WizardPublication>(record.Publication)?.Result;
                issue = EvidenceGitHubLink(publication?.IssueUrl, "issues");
                summary += $" Last recorded Prism delivery state: {record.State}.";
                if (run is not null) summary += $" Recorded check: {Brief(run.Status, 50)} — {Brief(run.Message, 240)}."
                    + (GitHubRepoReader.ValidCommit(run.Commit) ? $" Tested commit: {run.Commit}." : "");
                if (publication?.PullRequest is { } pull && EvidenceGitHubLink(pull.Url, "pull") is { } pullUrl)
                {
                    var detail = pull.Merged ? "Merge previously recorded by Prism; not checked live." : "PR previously recorded by Prism; current state not checked live.";
                    sources.Add(new($"PR #{pull.Number} · {row.Key}", "recorded", detail, pullUrl));
                    summary += $" {detail} {pullUrl}";
                }
            }
            facts.Add(new("registry-feature", url, row.Version, $"{row.Key} — {summary}"));
            sources.Add(new($"Prism · {row.Key}", "recorded", "Înregistrare locală; nu dovedește singură implementarea.", url));
            records.Add(new(row.Id, row.Key, issue));
        }
        foreach (var decision in decisions.Take(8))
        {
            var feature = records.Single(row => row.Id == decision.FeatureId);
            var url = $"{registry}/{feature.Id:D}";
            facts.Add(new("approved-decision", url, decision.Revision, $"{feature.Key} · {decision.Key}: {Brief(decision.Statement, 400)}"));
            sources.Add(new($"Decizie Prism · {decision.Key}", "recorded", $"Revizia aprobată {decision.Revision}, pentru {feature.Key}.", url));
        }
        if (decisions.Length > 8) facts.Add(new("decision-coverage", registry, null, "The selection of approved decisions is partial (maximum eight)."));
        return records.ToArray();
    }

    private static void AddGitEvidence(string? repository, string? target, bool main, GitHubRepoReader.Observation? git,
        List<PlanningFact> facts, List<EvidenceSource> sources)
    {
        const string name = "Cod GitHub";
        const string history = "Istoric Git";
        if (repository is null)
        {
            var detail = target is null ? "Nu există un repo GitHub ales în setările de livrare." : "Profilul local nu este acceptat de această verificare GitHub.";
            sources.Add(new(name, "unavailable", detail));
            sources.Add(new(history, "unavailable", detail));
            facts.Add(new("source-unavailable", name, null, detail));
            return;
        }
        var root = $"https://github.com/{repository}";
        if (git is not { Status: "Ready", Commit: { } revision })
        {
            var state = git?.Status ?? "Unavailable";
            var detail = state switch
            {
                "AccessRequired" => "Accesul Git lipsește sau repo-ul nu poate fi găsit. Verifică accesul la repo în setările de livrare.",
                "Changed" => "Ținta s-a schimbat în timpul citirii. Încearcă din nou.",
                _ => $"Repo-ul nu a putut fi verificat ({state}).",
            };
            sources.Add(new(name, "unavailable", detail, root));
            sources.Add(new(history, "unavailable", detail));
            facts.Add(new("source-unavailable", name, null, detail));
            return;
        }
        var files = git.Excerpts ?? [];
        var branch = main ? "main" : "ramura implicită";
        var coverage = $"{files.Length} fragmente din {git.CandidateFiles} fișiere eligibile, la {branch}. Nu este o scanare completă.";
        sources.Add(new(name, files.Length == 0 ? "empty" : "partial", coverage, $"{root}/tree/{revision}", revision));
        facts.Add(new("code-coverage", $"{root}/tree/{revision}", null, coverage));
        foreach (var file in files)
        {
            var path = string.Join('/', file.Path.Split('/').Select(Uri.EscapeDataString));
            var url = $"{root}/blob/{revision}/{path}";
            facts.Add(new("code-excerpt", url, null, file.Text));
            sources.Add(new(file.Path, "read", "Fragment la commitul verificat.", url, revision));
        }
        var commits = git.RecentCommits ?? [];
        var detailHistory = commits.Length > 0 ? $"{commits.Length} commituri recente (first-parent). Mesajele nu dovedesc singure că o funcție există în cod."
            : "Istoricul recent nu a putut fi verificat.";
        sources.Add(new(history, commits.Length > 0 ? "partial" : "unavailable", detailHistory, $"{root}/commits/{revision}", revision));
        facts.Add(new("git-coverage", $"{root}/commits/{revision}", null, detailHistory));
        foreach (var entry in commits)
        {
            var url = $"{root}/commit/{entry.Sha}";
            var subject = Brief(entry.Subject, 240);
            facts.Add(new("git-commit", url, null, subject));
            sources.Add(new($"Commit · {entry.Sha[..10]}", "read", subject, url));
        }
    }

    private static async Task AddBoardEvidence(Guid projectId, ProjectTrackerEndpoints.ActiveRow? tracker,
        GitHubProjectsRemote.Observation? result, RegistryEvidence[] work, string[] terms, DevPrismDbContext db,
        List<PlanningFact> facts, List<EvidenceSource> sources, CancellationToken ct)
    {
        const string name = "GitHub Projects (MCP)";
        if (tracker is not { Provider: SourceSelection.GitHub } || result is not { Status: "Connected", Board: { } board })
        {
            var detail = tracker?.Provider != SourceSelection.GitHub ? "Nu există un board GitHub Projects activ."
                : result?.Status == "SignInRequired" ? "Reconectează GitHub Projects din Connections."
                : $"Boardul nu a putut fi citit ({result?.Status ?? "Unavailable"}).";
            facts.Add(new("source-unavailable", name, null, detail));
            sources.Add(new(name, "unavailable", detail));
            return;
        }
        var featureKeys = work.ToDictionary(row => row.Id, row => row.Key);
        var visibleIds = board.Items.Select(card => card.Id).ToArray();
        var links = await db.FeatureBoardLinks.AsNoTracking().Where(row => row.ProjectId == projectId && row.SelectionId == tracker.Id && visibleIds.Contains(row.ItemId))
            .Select(row => new { row.ItemId, row.FeatureId }).ToArrayAsync(ct);
        var byId = links.Where(row => featureKeys.ContainsKey(row.FeatureId)).ToDictionary(row => row.ItemId, row => featureKeys[row.FeatureId], StringComparer.Ordinal);
        var byIssue = work.Where(row => row.Issue is not null).GroupBy(row => row.Issue!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First().Key, StringComparer.OrdinalIgnoreCase);
        var cards = board.Items.Where(card => !card.DetailsUnavailable).Select(card => new
        {
            Card = card,
            Key = byId.GetValueOrDefault(card.Id) ?? (card.Url is not null ? byIssue.GetValueOrDefault(card.Url) : null),
        }).OrderByDescending(entry => terms.Count(term => NormalizeChat(entry.Card.Title).Contains(term, StringComparison.Ordinal)))
            .ThenByDescending(entry => entry.Key is not null).Take(EvidenceCardLimit).ToArray();
        var partial = board.Truncated || cards.Length < board.Items.Count;
        var coverage = $"{cards.Length} carduri consultate din {board.Items.Count} returnate{(board.Truncated ? "; citirea boardului a fost plafonată" : "")}. Starea de pe board nu dovedește implementarea.";
        sources.Add(new(name, partial ? "partial" : cards.Length == 0 ? "empty" : "read", coverage, board.Url));
        facts.Add(new("board-coverage", board.Url, null, coverage));
        foreach (var entry in cards)
        {
            var description = $"{Brief(entry.Card.Title, 160)} — stare: {Brief(entry.Card.Status ?? "necunoscută", 80)}."
                + (entry.Key is not null ? $" Legătură verificată cu înregistrarea Prism {entry.Key}." : "");
            var url = EvidenceGitHubLink(entry.Card.Url, "issues") ?? EvidenceGitHubLink(entry.Card.Url, "pull") ?? board.Url;
            facts.Add(new("board-card", url, null, description));
            sources.Add(new($"Board · {Brief(entry.Card.Title, 120)}", "read", description, url));
        }
    }

    private static T? ReadSaved<T>(string? json) where T : class
    {
        try { return json is null ? null : JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return null; }
    }

    private static string Brief(string value, int limit) => new(value.Take(limit).Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());

    private static string? EvidenceGitHubLink(string? value, string kind) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "github.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.AbsolutePath.Split('/') is ["", var owner, var repo, var type, var id] && type == kind
        && GitHubRepoRef.Parse($"{owner}/{repo}") is not null && int.TryParse(id, out var number) && number > 0
        ? $"https://github.com/{owner}/{repo}/{type}/{number}" : null;

    internal sealed record EvidenceQuery(string? Text, Guid? FocusFeatureId = null);
    internal sealed record EvidenceSource(string Label, string Status, string Detail, string? Url = null, string? Revision = null);
    private sealed record EvidenceSnapshot(PlanningFact[] Facts, EvidenceSource[] Sources);
    private sealed record RegistryEvidence(Guid Id, string Key, string? Issue);
}
