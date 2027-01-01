namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Local;
using DevPrism.Api.Features;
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
        var terms = EvidenceTerms(topic).Concat(ProjectBrain.RetrievalTerms(topic)).Distinct(StringComparer.Ordinal).Take(24).ToArray();
        var all = db.Features.AsNoTracking().Where(row => row.ProjectId == projectId && row.ArchivedAt == null && row.Id != exclude);
        var registrySample = await all.OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Key).Take(300).ToArrayAsync(ct);
        var matches = registrySample.Select(row => (Row: row, Rank: ProjectBrain.SemanticRelevance(topic, row.Name + "\n" + row.Description)))
            .Where(item => item.Rank > 0).OrderByDescending(item => item.Rank).Take(5).Select(item => item.Row).ToArray();
        var matched = matches.Select(row => row.Id).ToArray();
        // Samples for orientation only when no match is available; never pad a relevant result set.
        var recent = matches.Length == 0 ? registrySample.Take(2).ToArray() : [];
        var selected = matches.Concat(recent).ToArray();
        var pattern = WebFeaturePlaybook.For(topic);
        var ids = selected.Select(row => row.Id).ToArray();
        var decisions = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId)
            && row.State == DecisionState.Approved).OrderBy(row => row.Key).ThenBy(row => row.Id).Take(9)
            .Select(row => new { row.Key, row.Revision, row.Statement, row.FeatureId }).ToArrayAsync(ct);
        var total = await all.CountAsync(ct);
        var facts = new List<PlanningFact>();
        var sources = new List<DesignSource>();
        foreach (var item in selected)
        {
            var url = $"/projects/{projectId:D}/features/{item.Id:D}";
            if (AddFact("prism-feature", item.Key, item.Version, $"{(matched.Contains(item.Id) ? "Relevant match" : "Recent context only")}: {item.Name}. {Brief(item.Description, 500)}"))
                sources.Add(new($"Prism · {item.Name}", url, item.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), facts.Count));
        }
        foreach (var decision in decisions.Take(8))
        {
            var item = selected.Single(row => row.Id == decision.FeatureId);
            if (AddFact("approved-decision", decision.Key, decision.Revision, $"Scope: {item.Key}. {Brief(decision.Statement, 450)}"))
                sources.Add(new($"Decision · {decision.Key}", $"/projects/{projectId:D}/features/{item.Id:D}",
                    decision.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), facts.Count));
        }
        var codeRules = ProjectCode.Guidance(project).Where(rule => !Sensitive(rule, key)).ToArray();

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
            && row.Provisioning == project.Provisioning && row.CodeRulesRevision == project.CodeRulesRevision, ct)) return null;

        var files = 0;
        var schemaRead = false;
        foreach (var excerpt in code.Excerpts ?? [])
        {
            if (Sensitive(excerpt.Text, key) || GitHubRepoReader.FeatureDesignArea(excerpt.Path) is not { } area) continue;
            var sample = GitHubRepoReader.SampleCode(excerpt.Text, terms);
            if (!AddFact($"repository-{area}", excerpt.Path, null, sample)) continue;
            var path = string.Join('/', excerpt.Path.Split('/').Select(Uri.EscapeDataString));
            sources.Add(new($"{area} · {excerpt.Path}", $"https://github.com/{repo}/blob/{code.Commit}/{path}", code.Commit, facts.Count));
            files++;
            schemaRead |= area == "schema";
        }
        var registry = total == 0 ? "Empty" : sources.Count == files ? "Unavailable" : "Sampled";
        var repository = code.Status == "Ready" && files == 0 ? "NoReadableFiles" : code.Status;
        var summary = new DesignContextSummary(registry, repository, schemaRead ? "SampledFromCode" : "NotObserved",
            code.Commit, sources.ToArray(), total > selected.Length || decisions.Length > 8 || files < code.CandidateFiles,
            WebFeaturePlaybook.Version, pattern.Name);
        var projectName = !Sensitive(project.Name, key) ? project.Name : null;
        return new(projectName, project.BackendStack, project.FrontendStack,
            facts.Select((fact, index) => new DesignFact(index + 1, fact.Kind, fact.Label, fact.Revision, fact.Summary)).ToArray(), codeRules, summary, pattern);

        bool AddFact(string kind, string label, long? revision, string text)
        {
            if (Sensitive(label, key) || Sensitive(text, key)) return false;
            facts.Add(new(kind, label, revision, text));
            return true;
        }
    }

    internal sealed record DesignSource(string Label, string Url, string? Revision, int EvidenceId);
    internal sealed record DesignContextSummary(string Registry, string Repository, string Schema, string? Commit, DesignSource[] Sources, bool Limited,
        string Playbook, string Pattern);
    internal sealed record DesignFact(int Id, string Kind, string Label, long? Revision, string Summary);
    private sealed record DesignContextInput(string? ProjectName, string? BackendStack, string? FrontendStack, DesignFact[] Evidence, string[] CodeRules,
        DesignContextSummary Summary, [property: System.Text.Json.Serialization.JsonIgnore] WebFeaturePlaybook.Pattern Pattern);
}
