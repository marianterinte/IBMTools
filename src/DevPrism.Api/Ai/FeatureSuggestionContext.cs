namespace DevPrism.Api.Ai;

using System.Security.Cryptography;
using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private static readonly JsonSerializerOptions SuggestionJson = new(JsonSerializerDefaults.Web);
    private const int SuggestionInputBytes = 24 * 1024;

    private static Task<IResult> ReadPreparedSuggestionContext(Guid projectId, DevPrismDbContext db, IConfiguration config,
        TimeProvider clock, HttpContext http, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
    {
        http.Response.Headers.CacheControl = "no-store";
        if (db.WorkspaceUserId is not Guid actor || !await CanManageSuggestions(db, projectId, ct)) return Results.NotFound();
        var project = await SuggestionProject(db, projectId, ct);
        if (project is null) return Results.NotFound();
        var ready = SuggestionAiAllowed(config, project) ? (await LoadSuggestionContext(db, projectId, actor, clock, ct))?.View : null;
        return Results.Ok(new { context = ready });
    });

    private static Task<IResult> PrepareSuggestionContext(Guid projectId, SuggestionContextInput input, DevPrismDbContext db,
        IConfiguration config, IbmProfiles profiles, GitHubRepoReader repos, GitHubAuthorization github,
        TimeProvider clock, HttpContext http, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
    {
        http.Response.Headers.CacheControl = "no-store";
        var project = await SuggestionProject(db, projectId, ct);
        if (project is null || db.WorkspaceUserId is not Guid actor || !await CanManageSuggestions(db, projectId, ct)) return Results.NotFound();
        if (!SuggestionAiAllowed(config, project)) return SuggestionProblem("AiDisabled");
        if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return SuggestionProblem("KeyRequired");
        var readiness = profile.PrepareTest(out var credential);
        if (credential is null) return SuggestionProblem(readiness.ToString());
        var focus = input.Focus?.Trim() ?? "";
        if (focus.Length > 180 || focus.Any(char.IsControl) || Sensitive(focus, credential.ApiKey))
            return Invalid("focus", "Enter a topic up to 180 characters without credentials.");
        var language = input.Language?.Split('-')[0].ToLowerInvariant() switch { "ro" => "ro", _ => "en" };
        var started = clock.GetUtcNow();
        var projectStamp = SuggestionProjectStamp(project);
        var local = await ReadSuggestionRegistry(projectId, focus, db, ct);
        var repo = GitHubRepoRef.Parse(project.GitHubRepository);
        var branch = SuggestionBranch(project);
        GitHubRepoReader.Observation code = new(input.IncludeCode ? "RepositoryRequired" : "Excluded");
        if (input.IncludeCode && repo is not null)
            code = branch is not null && !GitHubRepoReader.ValidBranch(branch) ? new("BranchUnavailable")
                : await ProjectCode.ReadRepository(project, repo, github,
                    (token, cancel) => repos.ReadSuggestionContext(repo, branch, focus, token, cancel),
                    read => read.Status, () => new GitHubRepoReader.Observation("RepositoryAuthorization"), ct);

        var facts = new List<SuggestionFact>();
        var exclusions = new HashSet<string>(StringComparer.Ordinal);
        if (local.Limited) exclusions.Add("RegistrySampled");
        if (code.Truncated || code.Status is "Ready" or "IncompleteTree" or "FilterUnavailable") exclusions.Add("RepositorySampled");
        // Interleave registry and code so either kind cannot consume the entire payload budget.
        var registry = local.Facts.Where(fact => !Sensitive(fact.Label, credential.ApiKey) && !Sensitive(fact.Text, credential.ApiKey)).ToArray();
        if (registry.Length < local.Facts.Length) exclusions.Add("SourcesExcluded");
        var repositoryFacts = new List<RawSuggestionFact>();
        if (code is { Status: "Ready", Commit: { } commit } && repo is not null)
            foreach (var excerpt in code.Excerpts ?? [])
            {
                if (Sensitive(excerpt.Path, credential.ApiKey) || Sensitive(excerpt.Text, credential.ApiKey))
                { exclusions.Add("SourcesExcluded"); continue; }
                var path = string.Join('/', excerpt.Path.Split('/').Select(Uri.EscapeDataString));
                repositoryFacts.Add(new($"repository-{GitHubRepoReader.SuggestionArea(excerpt.Path)}", excerpt.Path,
                    $"https://github.com/{repo}/blob/{commit}/{path}", commit, excerpt.Text));
            }
        var projectName = Sensitive(project.Name, credential.ApiKey) ? null : project.Name;
        var codeStatus = code.Status == "Ready" && repositoryFacts.Count == 0 ? "NoReadableFiles" : code.Status;
        var coverage = new SuggestionCoverage(codeStatus, input.IncludeCode ? repo : null, input.IncludeCode ? branch : null, repositoryFacts.Count > 0 ? code.Commit : null,
            0, 0, local.FeatureCount, code.CandidateFiles, [], "Observed", clock.GetUtcNow());
        if (Sensitive(coverage.Repository ?? "", credential.ApiKey) || Sensitive(coverage.Branch ?? "", credential.ApiKey))
            return SuggestionProblem("SensitiveInput");
        var envelope = new SuggestionEnvelope(projectName, focus, language, coverage, []);
        for (var i = 0; i < Math.Max(registry.Length, repositoryFacts.Count); i++)
        {
            if (i < repositoryFacts.Count) Add(repositoryFacts[i]);
            if (i < registry.Length) Add(registry[i]);
        }
        if (repositoryFacts.Count > 0 && !facts.Any(fact => fact.Kind.StartsWith("repository-", StringComparison.Ordinal)))
            coverage = coverage with { RepositoryStatus = "NoReadableFiles", Commit = null };
        coverage = coverage with { RegistrySources = facts.Count(fact => fact.Kind == "feature"),
            CodeSources = facts.Count(fact => fact.Kind.StartsWith("repository-", StringComparison.Ordinal)), Limits = exclusions.Order().ToArray() };
        envelope = envelope with { Coverage = coverage, Facts = facts.ToArray() };
        // An inaccessible requested repository needs a separate explicit registry-only preparation.
        var canGenerate = facts.Count > 0 && (!input.IncludeCode || coverage.CodeSources > 0);
        var canAuthorize = repo is not null && ProjectEndpoints.IsProvisionedRepository(project, repo);
        if (!canGenerate) return Results.Ok(new SuggestionContextView(null, credential.ModelId, envelope, canAuthorize));

        var payload = JsonSerializer.Serialize(envelope, SuggestionJson);
        if (Sensitive(payload, credential.ApiKey)) return SuggestionProblem("SensitiveInput");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockBriefProject(projectId, db, ct) || !await CanManageSuggestions(db, projectId, ct)) return Results.NotFound();
        var current = await SuggestionProject(db, projectId, ct);
        if (current is null || !SuggestionAiAllowed(config, current) || SuggestionProjectStamp(current) != projectStamp
            || (await ReadSuggestionRegistry(projectId, focus, db, ct)).Stamp != local.Stamp
            || profile.PrepareTest(out var currentCredential) != TestState.Ready || currentCredential != credential)
            return SuggestionProblem("ContextChanged");

        var saved = await db.FeatureSuggestionContexts.FindAsync([projectId, actor], ct);
        if (saved is not null && saved.PreparedAt > started) return SuggestionProblem("ContextChanged");
        var view = new SuggestionContextView(Guid.NewGuid(), credential.ModelId, envelope, canAuthorize);
        var snapshot = JsonSerializer.Serialize(new PreparedSuggestionContext(view, projectStamp, local.Stamp), SuggestionJson);
        if (saved is null)
            db.FeatureSuggestionContexts.Add(saved = new() { ProjectId = projectId, UserId = actor, Snapshot = snapshot });
        saved.Id = view.ContextId!.Value;
        saved.Snapshot = snapshot;
        saved.PreparedAt = started;
        saved.ExpiresAt = clock.GetUtcNow().AddHours(8);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(view);

        void Add(RawSuggestionFact fact)
        {
            facts.Add(new(facts.Count + 1, fact.Kind, fact.Label, fact.Link, fact.Revision, fact.Text));
            if (JsonSerializer.SerializeToUtf8Bytes(envelope with { Facts = facts.ToArray() }, SuggestionJson).Length <= SuggestionInputBytes - 768) return;
            facts.RemoveAt(facts.Count - 1);
            exclusions.Add("PayloadBounded");
        }
    });

    private static async Task<PreparedSuggestionContext?> LoadSuggestionContext(DevPrismDbContext db, Guid projectId,
        Guid actor, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var snapshot = await db.FeatureSuggestionContexts.AsNoTracking()
            .Where(row => row.ProjectId == projectId && row.UserId == actor && row.ExpiresAt > now)
            .Select(row => row.Snapshot).SingleOrDefaultAsync(ct);
        return snapshot is null ? null : JsonSerializer.Deserialize<PreparedSuggestionContext>(snapshot, SuggestionJson);
    }

    private static async Task<SuggestionRegistry> ReadSuggestionRegistry(Guid projectId, string focus, DevPrismDbContext db, CancellationToken ct)
    {
        var current = db.Features.AsNoTracking().Where(row => row.ProjectId == projectId && row.ArchivedAt == null);
        var total = await current.CountAsync(ct);
        var sample = await current.OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id).Take(300).ToArrayAsync(ct);
        var terms = ProjectBrain.RetrievalTerms(focus);
        var selected = sample.OrderByDescending(row => terms.Intersect(ProjectBrain.RetrievalTerms(row.Name + " " + row.Description)).Count())
            .ThenByDescending(row => row.DoneAt != null).Take(24).ToArray();
        var ids = selected.Select(row => row.Id).ToArray();
        var rules = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && row.State == DecisionState.Approved)
            .OrderByDescending(row => ids.Contains(row.FeatureId)).ThenBy(row => row.Key).ThenBy(row => row.Id).Take(9).ToArrayAsync(ct);
        var deliveries = (await db.FeatureDeliveryPlans.AsNoTracking().Where(row => row.ProjectId == projectId && row.FeatureId != null && ids.Contains(row.FeatureId.Value))
            .ToArrayAsync(ct)).ToDictionary(row => row.FeatureId!.Value);
        var reviews = (await db.TeamFeatureWork.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId))
            .ToArrayAsync(ct)).ToDictionary(row => row.FeatureId);
        var facts = new List<RawSuggestionFact>();
        if (await CurrentSpecs(db, projectId, ct) is { } specs)
            facts.Add(new("project-spec", "Approved Project Specs", $"/projects/{projectId:D}/details#project-specs", specs.Revision.ToString(),
                string.Join('\n', SpecsGuidance(specs))));
        foreach (var item in selected)
        {
            var row = deliveries.GetValueOrDefault(item.Id);
            var delivery = row?.ApprovedPlan is not null ? WizardView(row) : null;
            var work = reviews.TryGetValue(item.Id, out var team) ? TeamWorkData.Read(team) : null;
            var status = item.DoneAt is null ? "Open request" : "Done locally";
            if (delivery?.Evidence?.Run is { Status: "Passed", Commit: { } head }) status += $"; tested at {head}";
            if (delivery?.Publication?.PullRequest is { Merged: true, Head: { } merged }) status += $"; merge recorded for {merged}";
            if (work?.Pull is { State: "merged" } pull) status += $"; team merge observed for {pull.Head}";
            var criteria = work is { Criteria.Length: > 0 } ? work.Criteria.Select(criterion => criterion.Text) : delivery?.Proposal.AcceptanceCriteria ?? [];
            var details = string.Join(" | ", criteria.Take(4).Select(value => Short(value, 140)));
            facts.Add(new("feature", item.Name, $"/projects/{projectId:D}/features/{item.Id:D}",
                $"{item.Version}/{item.LifecycleRevision}/{row?.UpdatedAt:O}/{team?.Version}", $"{status}. {Short(item.Description, 420)} {details}".Trim()));
        }
        foreach (var rule in rules.Take(8))
            facts.Add(new("decision", rule.Key, $"/projects/{projectId:D}/features/{rule.FeatureId:D}", rule.Revision.ToString(), Short(rule.Statement, 450)));
        return new(facts.ToArray(), total, total > selected.Length || rules.Length > 8, Stamp(new { total, facts }));
    }

    private static async Task<string> SuggestionFreshness(ProjectRecord project, string projectStamp, string registryStamp, string focus,
        SuggestionCoverage coverage, DevPrismDbContext db, GitHubRepoReader repos, GitHubAuthorization github, CancellationToken ct)
    {
        if (SuggestionProjectStamp(project) != projectStamp) return "Stale";
        if ((await ReadSuggestionRegistry(project.Id, focus, db, ct)).Stamp != registryStamp) return "Stale";
        if (coverage is not { Repository: { } repo, Commit: { } sha }) return "Observed";
        var head = await ProjectCode.ReadRepository(project, repo, github,
            (token, cancel) => repos.CheckSuggestionHead(repo, coverage.Branch, sha, token, cancel),
            read => read.Status, () => new GitHubRepoReader.Observation("RepositoryAuthorization"), ct);
        return head.Status switch { "Ready" => "Observed", "Changed" or "BranchMissing" or "EmptyRepository" => "Stale", _ => "Unconfirmed" };
    }

    private static Task<ProjectRecord?> SuggestionProject(DevPrismDbContext db, Guid id, CancellationToken ct) =>
        WorkspaceAccess.Visible(db).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);

    private static bool SuggestionAiAllowed(IConfiguration config, ProjectRecord project) =>
        project.SemanticAnalysisEnabled is not false && SemanticMemory.Allowed(config, project.Id);

    private static string? SuggestionBranch(ProjectRecord project) => ProjectEndpoints.ManagedSource(project) is not null ? "main"
        : string.IsNullOrEmpty(project.TeamTargetBranch) ? null : project.TeamTargetBranch;

    private static string SuggestionProjectStamp(ProjectRecord project) => Stamp(new
        { project.Version, project.Name, project.GitHubRepository, Branch = SuggestionBranch(project), project.Provisioning });

    private static string Stamp<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, SuggestionJson)));
    private static string Short(string value, int limit) => value[..Math.Min(limit, value.Length)];

    private sealed record SuggestionContextInput(string? Focus, bool IncludeCode, string? Language);
    private sealed record RawSuggestionFact(string Kind, string Label, string Link, string Revision, string Text);
    private sealed record SuggestionRegistry(RawSuggestionFact[] Facts, int FeatureCount, bool Limited, string Stamp);
    private sealed record SuggestionContextView(Guid? ContextId, string Model, SuggestionEnvelope Envelope, bool CanAuthorizeRepository);
    private sealed record PreparedSuggestionContext(SuggestionContextView View, string ProjectStamp, string RegistryStamp);
    internal sealed record SuggestionFact(int Id, string Kind, string Label, string Link, string Revision, string Text);
    internal sealed record SuggestionEnvelope(string? ProjectName, string Focus, string Language, SuggestionCoverage Coverage, SuggestionFact[] Facts);
    internal sealed record SuggestionCoverage(string RepositoryStatus, string? Repository, string? Branch, string? Commit,
        int RegistrySources, int CodeSources, int RegistryCount, int CodeCandidates, string[] Limits, string Freshness, DateTimeOffset CheckedAt);
}
