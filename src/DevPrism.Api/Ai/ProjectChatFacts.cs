// Spec: Documentation V2.0/02-ask-prism.md. Read-only, revision-bound feature answers.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Api.Features;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Resolves an exact reference, a unique lexical match, or the preceding turn's focus in that order.</summary>
    private static async Task<FeatureRecord?> ResolveAskFeature(Guid projectId, Guid sessionId, Guid? selected, string text,
        DevPrismDbContext db, CancellationToken ct)
    {
        var scoped = db.Features.AsNoTracking().Where(row => row.ProjectId == projectId);
        if (selected is Guid id) return await scoped.SingleOrDefaultAsync(row => row.Id == id, ct);
        scoped = scoped.Where(row => row.ArchivedAt == null);
        var terms = EvidenceTerms(text).Where(term => !FactTopic().IsMatch(term) && term is not ("mai" or "still" or "else" or "inca" or "what")).ToArray();
        if (FollowUp().IsMatch(NormalizeChat(text).TrimStart()) && terms.Length == 0) return await RecentFocus();
        var keys = FeatureKeyReference().Matches(NormalizeChat(text)).Select(match => match.Value).Distinct().Take(20).ToArray();
        var exact = await scoped.Where(row => keys.Contains(row.Key)).Take(2).ToArrayAsync(ct);
        if (exact.Length == 1) return exact[0];
        if (exact.Length > 1) return null;
        var recent = await scoped.OrderByDescending(row => row.CreatedAt).Take(150).ToArrayAsync(ct);
        var normalized = " " + NormalizeChat(text).TrimEnd('?', '.', '!') + " ";
        var candidates = recent.Select(row => (Row: row, Score: ScoreFeature(row))).Where(match => match.Score > 0)
            .OrderByDescending(match => match.Score).Take(2).ToArray();
        if (candidates.Length == 1 || (candidates.Length == 2 && candidates[0].Score > candidates[1].Score)) return candidates[0].Row;
        if (candidates.Length != 0 || !FollowUp().IsMatch(normalized.TrimStart())) return null;

        return await RecentFocus();

        async Task<FeatureRecord?> RecentFocus()
        {
            var last = await db.ChatTurns.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId)
                .OrderByDescending(row => row.Position).Select(row => row.ReplyJson).FirstOrDefaultAsync(ct);
            return ReadSaved<Reply>(last)?.FocusFeatureId is Guid previous
                ? await scoped.SingleOrDefaultAsync(row => row.Id == previous, ct) : null;
        }

        int ScoreFeature(FeatureRecord row)
        {
            if (normalized.Contains(" " + NormalizeChat(row.Key) + " ", StringComparison.Ordinal)) return 1000;
            if (normalized.Contains(" " + NormalizeChat(row.Name) + " ", StringComparison.Ordinal)) return 500;
            var title = NormalizeChat(row.Key + " " + row.Name);
            var description = NormalizeChat(row.Description);
            return terms.Sum(term => title.Contains(term, StringComparison.Ordinal) ? 10 : description.Contains(term, StringComparison.Ordinal) ? 1 : 0);
        }
    }

    /// <summary>Answers the question first; the evidence panel retains the full set of available facts.</summary>
    private static string SummarizeAskFacts(FeatureRecord feature, string question, EvidenceSource[] facts)
    {
        var topic = NormalizeChat(question);
        var types = FactTopic().Matches(topic).Select(match => match.Value).ToHashSet(StringComparer.Ordinal);
        var selected = facts.Where(item => item.Label switch
        {
            "Teste" or "Criteriu" or "Criteriu echipă" => topic.Contains("test", StringComparison.Ordinal) || topic.Contains("check", StringComparison.Ordinal)
                || topic.Contains("verific", StringComparison.Ordinal) || topic.Contains("lipseste", StringComparison.Ordinal) || topic.Contains("missing", StringComparison.Ordinal),
            "Board" or "Board live" => topic.Contains("board", StringComparison.Ordinal) || topic.Contains("status", StringComparison.Ordinal),
            _ => item.Label.StartsWith("PR ", StringComparison.Ordinal) || item.Label == "Pull request"
                ? types.Overlaps(["pr", "pull request", "status", "stare", "merge", "merged"])
                : topic.Contains("decizi", StringComparison.Ordinal) || topic.Contains("decision", StringComparison.Ordinal),
        }).OrderByDescending(item => item.Status == "read").ThenByDescending(item => item.Label == "Criteriu echipă").Take(4).ToArray();
        if (selected.Length == 0) return $"Dovezi pentru {EscapeGroundedText(feature.Name)}. Stările înregistrate și cele citite live sunt marcate separat.";
        var lines = selected.Select(item => "- " + EscapeGroundedText(item.Label + ": " + item.Detail
            + (item.Revision is null ? "" : $" Referință: {item.Revision}.")));
        return $"Dovezi pentru {EscapeGroundedText(feature.Name)}.\n\n" + string.Join('\n', lines);
    }

    /// <summary>Provides facts directly from saved records and optionally checks the exact linked PR live.</summary>
    private static async Task<EvidenceSource[]> ReadAskFeatureFacts(FeatureRecord feature, bool verify, DotNetReactBootstrap runner,
        DevPrismDbContext db, CancellationToken ct, GitHubAuthorization? github = null, ILoggerFactory? logs = null)
    {
        var url = $"/projects/{feature.ProjectId:D}/features/{feature.Id:D}";
        var revision = feature.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == feature.ProjectId && item.FeatureId == feature.Id, ct);
        var run = ReadSaved<WizardEvidence>(row?.Evidence)?.Run;
        var publication = ReadSaved<WizardPublication>(row?.Publication);
        var pull = publication?.Result.PullRequest;
        var observations = new List<EvidenceSource> { new(feature.Name, "recorded", $"{feature.Key}: {Brief(feature.Description, 400)}", url, revision) };
        var teamRow = await db.TeamFeatureWork.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == feature.ProjectId && item.FeatureId == feature.Id, ct);
        var team = teamRow is null ? null : TeamWorkData.Read(teamRow);
        if (run is not null || team is null) observations.Add(run is null
            ? new("Teste", "empty", "Nu există verificări înregistrate pentru acest feature.", url + "?tab=delivery")
            : new("Teste", "recorded", $"{run.Status}: {Brief(run.Message, 280)}. Rezultatul se aplică numai rulării înregistrate.",
                url + "?tab=delivery", GitHubRepoReader.ValidCommit(run.Commit) ? run.Commit : null));
        if (row?.ApprovedPlan is { } approved && ReadSaved<OpenCodeModelProbe.PlanningProposal>(approved) is { } plan)
        {
            var profile = ReadSaved<WizardSnapshot>(row.Snapshot)?.CheckProfile;
            foreach (var (criterion, evidence) in plan.AcceptanceCriteria.Zip(CriterionCoverage(plan.AcceptanceCriteria, profile, run)))
                observations.Add(new("Criteriu", "recorded", $"{criterion} — {evidence.Status}. {evidence.Detail}", url + "?tab=delivery", evidence.Commit));
        }

        if (pull is not null && EvidenceGitHubLink(pull.Url, "pull") is { } pullUrl)
        {
            observations.Add(new($"PR #{pull.Number}", "recorded", pull.Merged ? "Ultima stare înregistrată: integrat." : "PR înregistrat; starea actuală nu rezultă din registru.", pullUrl, pull.Head));
            if (verify && row is not null && run?.Branch is { } branch && ReadSaved<WizardSnapshot>(row.Snapshot) is { } target)
            {
                var actual = await runner.ReadDeliveredPull(feature.ProjectId, target.Repo, branch, pull.Number, ct, verifyMain: true);
                observations.Add(actual.Pull is { } remote
                    ? new("PR live", "read", $"Stare GitHub: {remote.State}{(remote.Draft ? " (draft)" : "")}. "
                        + (run.Commit == remote.Head ? "Head-ul este commitul testat în Prism." : "Head-ul nu corespunde commitului testat în Prism.")
                        + (remote.CurrentMain is null ? " Main nu a putut fi verificat." : " Starea PR-ului nu verifică funcționalitatea în main."), pullUrl, remote.Head)
                    : new("PR live", "unavailable", $"GitHub nu a confirmat starea PR-ului ({actual.Status}).", pullUrl));
            }
            else if (verify) observations.Add(new("PR live", "unavailable", "Lipsește identitatea branch-ului salvat pentru o verificare live.", pullUrl));
        }
        else if (team?.Pull is null) observations.Add(new("Pull request", "empty", "Nu există un PR asociat în Prism; asta nu exclude existența unui PR în GitHub.", url));

        if (team is not null)
        {
            var target = await db.Projects.AsNoTracking().Where(project => project.Id == feature.ProjectId)
                .Select(project => new { project.GitHubRepository, project.TeamTargetBranch }).SingleOrDefaultAsync(ct);
            var currentPull = team.Pull is { } saved && string.Equals(target?.GitHubRepository, saved.Repo, StringComparison.OrdinalIgnoreCase)
                && (target?.TeamTargetBranch is null || target.TeamTargetBranch == saved.Branch) ? saved : null;
            if (team.Pull is not null && currentPull is null)
                observations.Add(new("Pull request", "unavailable", "PR-ul salvat nu mai corespunde repo-ului sau ramurii configurate.", url + "?tab=team-review"));
            else
            {
                var pending = await DecisionImpact.PendingCriteria(feature.ProjectId, team, db, ct);
                foreach (var (criterion, evidence) in team.Criteria.Zip(team.Coverage()))
                {
                    var detail = $"{criterion.Text} — {(pending.Contains(criterion.Id) ? "Legătura cu decizia necesită revalidare; probele de mai jos sunt doar observații înregistrate" : evidence.Passed ? "Dovezi pe ultima țintă observată" : "Dovezi lipsă sau nepromovate")}.";
                    if (evidence.Check is { } check) detail += $" CI: {check.Name} ({check.Result}).";
                    if (evidence.Verdict is { } verdict) detail += verdict.Passed ? " Verificare manuală trecută." : " Verificare manuală respinsă.";
                    else if (criterion.Mode != "automatic")
                    {
                        detail += " Verificare manuală necesară.";
                        if (currentPull is not null && team.Verdicts.LastOrDefault(item => item.CriterionId == criterion.Id
                            && item.PullId == currentPull.PullId && item.Head != currentPull.Head && GitHubRepoReader.ValidCommit(item.Head)) is { } previous)
                        {
                            detail += " Verdictul anterior nu acoperă acest commit.";
                            observations.Add(new("Verificare istorică", "recorded", criterion.Text, url + "?tab=team-review", previous.Head));
                        }
                    }
                    observations.Add(new("Criteriu echipă", "recorded", detail, url + "?tab=team-review", currentPull?.Head));
                }
            }
            if (currentPull is { } observed)
                observations.Add(new($"PR #{observed.Number}", "recorded", $"{observed.State} la observația din {observed.ObservedAt:O}."
                    + (observed.Author is { } author ? $" Deschis de {author.Login}." : "")
                    + (observed.MergedBy is { } merger ? $" Integrat de {merger.Login}." : "")
                    + " Nu verifică starea funcționalității pe branch-ul curent.", observed.Url, observed.Head));
        }

        if (publication?.BoardStatus is { } recordedBoard)
            observations.Add(new("Board", "recorded", $"Ultima coloană înregistrată: {Brief(recordedBoard, 100)}. Coloana nu confirmă implementarea.", url));
        if (verify && github is not null && logs is not null)
            await AddFocusedBoardFacts(feature, publication?.Result.IssueUrl, github, logs, db, observations, ct);

        var decisions = await db.Decisions.AsNoTracking().Where(item => item.ProjectId == feature.ProjectId && item.FeatureId == feature.Id
            && item.State == DecisionState.Approved).OrderBy(item => item.Key).Take(9).ToArrayAsync(ct);
        observations.AddRange(decisions.Take(8).Select(item => new EvidenceSource(item.Key, "recorded", Brief(item.Statement, 400),
            url + "?tab=overview#decision-memory", item.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        if (decisions.Length == 0) observations.Add(new("Decizii", "empty", "Nu există decizii aprobate pentru acest feature.", url));
        if (decisions.Length > 8) observations.Add(new("Decizii", "partial", "Sunt afișate primele opt decizii aprobate.", url));
        return observations.ToArray();
    }

    /// <summary>Shows a live column only for a card associated with this feature in the active tracker.</summary>
    private static async Task AddFocusedBoardFacts(FeatureRecord feature, string? issueUrl, GitHubAuthorization github,
        ILoggerFactory logs, DevPrismDbContext db, List<EvidenceSource> observations, CancellationToken ct)
    {
        var tracker = await ProjectTrackerEndpoints.LoadActive(feature.ProjectId, db, ct);
        if (tracker is not { Provider: SourceSelection.GitHub })
        {
            observations.Add(new("Board live", "unavailable", "Proiectul nu are un tracker GitHub Projects activ."));
            return;
        }
        var links = await db.FeatureBoardLinks.AsNoTracking().Where(link => link.ProjectId == feature.ProjectId && link.FeatureId == feature.Id
            && link.SelectionId == tracker.Id).Select(link => link.ItemId).Take(100).ToArrayAsync(ct);
        var issue = EvidenceGitHubLink(issueUrl, "issues");
        if (links.Length == 0 && issue is null)
        {
            observations.Add(new("Board live", "empty", "Nu există un card asociat care să poată fi verificat."));
            return;
        }
        var (reading, failure) = await GitHubProjectsEndpoints.ObserveSelection(feature.ProjectId, tracker.Id, github, db, logs, ct);
        if (tracker != await ProjectTrackerEndpoints.LoadActive(feature.ProjectId, db, ct))
        {
            observations.Add(new("Board live", "unavailable", "Trackerul s-a schimbat în timpul verificării."));
            return;
        }
        if (reading?.Board is not { } board)
        {
            var status = reading?.Status ?? (failure is IStatusCodeHttpResult { StatusCode: 409 } ? "Busy" : "Unavailable");
            observations.Add(new("Board live", "unavailable", $"Boardul nu a putut fi citit ({status})."));
            return;
        }
        var cards = board.Items.Where(item => !item.DetailsUnavailable && (links.Contains(item.Id)
            || issue is not null && string.Equals(issue, item.Url, StringComparison.OrdinalIgnoreCase))).Take(9).ToArray();
        observations.AddRange(cards.Take(8).Select(item => new EvidenceSource("Board live", "read",
            $"{Brief(item.Title, 160)}: {Brief(item.Status ?? "fără status", 100)}. Statusul de pe board nu dovedește implementarea.",
            EvidenceGitHubLink(item.Url, "issues") ?? board.Url)));
        if (cards.Length == 0) observations.Add(new("Board live", board.Truncated || board.Items.Any(item => item.DetailsUnavailable) ? "partial" : "empty",
            "Prism nu a confirmat cardul asociat în această citire.", board.Url));
        else if (cards.Length > 8 || board.Truncated) observations.Add(new("Board live", "partial", "Citirea nu acoperă toate cardurile.", board.Url));
    }

    [GeneratedRegex(@"\b(teste?|tests?|testat\w*|tested|checks?|verificar\w*|pr|pull request|merge\w*|status\w*|stare\w*|decizi\w*|decisions?|approved|lipseste|missing|board)\b", RegexOptions.NonBacktracking)]
    private static partial Regex FactTopic();

    [GeneratedRegex(@"\b[a-z0-9][a-z0-9-]{0,79}\b", RegexOptions.NonBacktracking)]
    private static partial Regex FeatureKeyReference();

    [GeneratedRegex(@"^(?:si\b|and\b|dar\b|but\b|what(?:'s| is) still\b|ce mai\b)", RegexOptions.NonBacktracking)]
    private static partial Regex FollowUp();
}
