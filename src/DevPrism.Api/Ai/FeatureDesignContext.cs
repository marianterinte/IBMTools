namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private static readonly JsonSerializerOptions DesignPromptJson = new(JsonSerializerDefaults.Web);

    /// <summary>Grounds both drafts in the current project, without reading application databases or executing repository code.</summary>
    private static async Task<DesignContextInput?> ReadFeatureDesignContext(Guid projectId, string topic, DevPrismDbContext db,
        GitHubRepoReader repos, DotNetReactBootstrap runner, GitHubAuthorization github, string key, CancellationToken ct, Guid? exclude = null)
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == projectId, ct);
        var terms = EvidenceTerms(topic);
        var needles = terms.Select(term => "%" + term + "%").ToArray();
        var all = db.Features.AsNoTracking().Where(row => row.ProjectId == projectId && row.ArchivedAt == null && row.Id != exclude);
        var matches = needles.Length == 0 ? [] : await all.Where(row => needles.Any(term => EF.Functions.ILike(row.Key + " " + row.Name + " " + row.Description, term)))
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Key).Take(5).ToArrayAsync(ct);
        var matched = matches.Select(row => row.Id).ToArray();
        var recent = matches.Length == 5 ? [] : await all.Where(row => !matched.Contains(row.Id))
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Key).Take(5 - matches.Length).ToArrayAsync(ct);
        var selected = matches.Concat(recent).ToArray();
        var ids = selected.Select(row => row.Id).ToArray();
        var decisions = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId)
            && row.State == DecisionState.Approved).OrderBy(row => row.Key).ThenBy(row => row.Id).Take(9)
            .Select(row => new { row.Key, row.Revision, row.Statement, row.FeatureId }).ToArrayAsync(ct);
        var total = await all.CountAsync(ct);
        var facts = new List<PlanningFact>();
        var sources = new List<ChatSource>();
        foreach (var item in selected)
        {
            var url = $"/projects/{projectId:D}/features/{item.Id:D}";
            if (AddFact("prism-feature", item.Key, item.Version, $"{item.Name}. {Brief(item.Description, 500)}"))
                sources.Add(new($"Prism · {item.Key}", url, item.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        foreach (var decision in decisions.Take(8))
        {
            var item = selected.Single(row => row.Id == decision.FeatureId);
            if (AddFact("approved-decision", decision.Key, decision.Revision, $"Scope: {item.Key}. {Brief(decision.Statement, 450)}"))
                sources.Add(new($"Decision · {decision.Key}", $"/projects/{projectId:D}/features/{item.Id:D}",
                    decision.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        GitHubRepoReader.Observation code = new("RepositoryRequired");
        var repo = GitHubRepoRef.Parse(project.GitHubRepository);
        if (repo is not null)
        {
            var branch = ProjectEndpoints.ManagedSource(project) is not null || runner.IsFeatureConfigured(projectId, repo)
                ? "main" : project.TeamTargetBranch;
            code = await ProjectCode.ReadRepository(project, repo, github,
                (token, cancel) => repos.ReadDesignContext(repo, branch, string.Join(' ', terms), token, cancel),
                result => result.Status, () => new GitHubRepoReader.Observation("RepositoryAuthorization"), ct);
        }
        else if (project.GitHubRepository?.StartsWith("local:", StringComparison.Ordinal) == true)
            code = new("LocalProfileUnsupported");

        if (!await WorkspaceAccess.Visible(db).AnyAsync(row => row.Id == projectId && row.Version == project.Version
            && row.GitHubRepository == project.GitHubRepository && row.TeamTargetBranch == project.TeamTargetBranch
            && row.Provisioning == project.Provisioning, ct)) return null;

        var files = 0;
        var schemaRead = false;
        foreach (var excerpt in code.Excerpts ?? [])
        {
            if (Sensitive(excerpt.Text, key) || GitHubRepoReader.FeatureDesignArea(excerpt.Path) is not { } area) continue;
            var sample = GitHubRepoReader.SampleCode(excerpt.Text, terms);
            if (!AddFact($"repository-{area}", excerpt.Path, null, sample)) continue;
            var path = string.Join('/', excerpt.Path.Split('/').Select(Uri.EscapeDataString));
            sources.Add(new($"{area} · {excerpt.Path}", $"https://github.com/{repo}/blob/{code.Commit}/{path}", code.Commit));
            files++;
            schemaRead |= area == "schema";
        }
        var registry = total == 0 ? "Empty" : sources.Count == files ? "Unavailable" : "Sampled";
        var repository = code.Status == "Ready" && files == 0 ? "NoReadableFiles" : code.Status;
        var summary = new DesignContextSummary(registry, repository, schemaRead ? "SampledFromCode" : "NotObserved",
            code.Commit, sources.ToArray(), total > selected.Length || decisions.Length > 8 || files < code.CandidateFiles);
        var projectName = !Sensitive(project.Name, key) ? project.Name : null;
        return new(projectName, project.BackendStack, project.FrontendStack, facts.ToArray(), summary);

        bool AddFact(string kind, string label, long? revision, string text)
        {
            if (Sensitive(label, key) || Sensitive(text, key)) return false;
            facts.Add(new(kind, label, revision, text));
            return true;
        }
    }

    internal sealed record DesignContextSummary(string Registry, string Repository, string Schema, string? Commit, ChatSource[] Sources, bool Limited);
    private sealed record DesignContextInput(string? ProjectName, string? BackendStack, string? FrontendStack, PlanningFact[] Evidence, DesignContextSummary Summary);
}
