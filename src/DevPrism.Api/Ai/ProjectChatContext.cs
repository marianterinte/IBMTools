// Spec: 06_CONNECTORS_AND_SYNC and 09_CHAT_AND_ACTIONS. Explicit, read-only context for a chat turn.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Checks the configured project target explicitly, without sharing files or calling the model.</summary>
    private static Task<IResult> CheckRepository(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        GitHubRepoReader reader, LocalRepoCoding localRepo, GitHubRepositoryRun githubRun, DotNetReactBootstrap featureRunner, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var target = await Repository(projectId, db, ct);
        if (target is null) return Results.Ok(new RepositoryStatus("RepositoryRequired", null, null));
        if (target.StartsWith("local:", StringComparison.Ordinal))
        {
            if (!localRepo.IsConfigured(projectId, target)) return Results.Ok(new RepositoryStatus("LocalSetupRequired", target, null));
            var snapshot = await localRepo.Load(projectId, target, ct);
            if (!string.Equals(target, await Repository(projectId, db, ct), StringComparison.Ordinal))
                return Results.Ok(new RepositoryStatus("Changed", target, null));
            return Results.Ok(new RepositoryStatus(snapshot is null ? "LocalProfileInvalid" : "Ready", target, snapshot?.Commit, snapshot is not null));
        }
        var useMain = featureRunner.IsFeatureConfigured(projectId, target);
        var result = useMain ? await reader.CheckMain(target, ct) : await reader.Check(target, ct);
        if (!string.Equals(target, await Repository(projectId, db, ct), StringComparison.OrdinalIgnoreCase))
            return Results.Ok(new RepositoryStatus("Changed", target, null));
        var runnable = result is { Status: "Ready", Commit: { } commit }
            && await githubRun.Load(projectId, target, commit, ct) is not null;
        return Results.Ok(new RepositoryStatus(result.Status, target, result.Commit, runnable, useMain));
    });

    /// <summary>Resolves selected provider reads server-side. Missing sources produce a local clarification, not an IBM call.</summary>
    private static async Task<TurnContext> ReadTurnContext(Guid projectId, SourceOptions? options, string text,
        DevPrismDbContext db, ChatContextServices services, CancellationToken ct)
    {
        var facts = new List<PlanningFact>();
        var references = new List<ChatSource>();
        if (options is null) return new([], []);

        SourceSelection? frame = null;
        if (options.Figma is not null)
        {
            var frames = SourceSelectionEndpoints.SavedSelections(db, projectId).AsNoTracking()
                .Where(row => row.Provider == SourceSelection.Figma && row.ScopeKey.Contains("?node-id="));
            var links = FigmaLink().Matches(text).Select(match => match.Value.TrimEnd('.', ',', '!', ';', ':', ']')).ToArray();
            string? scope;
            if (links.Length > 0)
            {
                if (links.Length != 1 || !SourceSelection.TryParse(SourceSelection.Figma, links[0], out var pasted))
                    return new([], [], "Use one valid Figma design link for this message.");
                if (pasted.ScopeKey.Contains("?node-id=", StringComparison.Ordinal))
                {
                    scope = await frames.Where(row => row.ScopeKey == pasted.ScopeKey).Select(row => row.ScopeKey).FirstOrDefaultAsync(ct);
                    if (scope is null) return new([], [], "Save that Figma frame under this project's Connections, then send the link again.");
                }
                else
                {
                    var sameFile = frames.Where(row => row.ScopeKey.StartsWith(pasted.ScopeKey + "?node-id="));
                    if (options.FigmaSelectionId is { } selectedFrame)
                        scope = await sameFile.Where(row => row.Id == selectedFrame).Select(row => row.ScopeKey).FirstOrDefaultAsync(ct);
                    else
                        scope = await sameFile.Select(row => row.ScopeKey).Take(2).ToArrayAsync(ct) is [var onlyFrame] ? onlyFrame : null;
                    if (scope is null) return new([], [], "This Figma link points to a file. Choose a saved frame from that file in Chat context, or paste a frame link with a node-id.");
                }
            }
            else scope = await frames.Where(row => row.Id == options.FigmaSelectionId).Select(row => row.ScopeKey).FirstOrDefaultAsync(ct);
            if (scope is null || !SourceSelection.TryRead(SourceSelection.Figma, scope, out frame))
                return new([], [], "Which Figma frame should I use? Paste its saved link with a node-id or select it in Chat context.");
        }

        var tracker = options.GitHub ? await ProjectTrackerEndpoints.LoadActive(projectId, db, ct) : null;
        if (options.GitHub && tracker?.Provider != SourceSelection.GitHub)
            return new([], [], "Set an active GitHub board in Feature Explorer before including GitHub context.");
        if (options.GitHub && services.GitHub.Token is null)
            return new([], [], "Reconnect GitHub Projects before including the board, or uncheck GitHub Projects to continue.");

        string? repo = null;
        RepoCodeSelection? codingTarget = null;
        RepoCodeSelection? featureBase = null;
        if (options.RepoCode is { } selection)
        {
            repo = await Repository(projectId, db, ct);
            if (repo is null) return new([], [], "Save a target in Delivery settings before selecting Repo code.");
            if (!string.Equals(repo, selection.Repository, StringComparison.OrdinalIgnoreCase))
                return new([], [], "The project's target repository changed. Check the new repository before retrying.");
            if (repo.StartsWith("local:", StringComparison.Ordinal))
            {
                var snapshot = await services.LocalRepo.Load(projectId, repo, ct);
                if (snapshot is null || snapshot.Commit != selection.Commit)
                    return new([], [], "The local coding repository changed or its test profile is unavailable. Check repository again.");
                codingTarget = new(snapshot.Repository, snapshot.Commit);
                foreach (var file in snapshot.Modules)
                {
                    references.Add(new($"Local repo · {file.Spec.Path}", null, snapshot.Commit));
                    facts.Add(new("local-source-module", file.Spec.Path, null, file.Source));
                }
            }
            else
            {
                var useMain = services.FeatureRunner.IsFeatureConfigured(projectId, repo);
                var observation = useMain ? await services.Repos.ReadMain(repo, text, ct)
                    : await services.Repos.Read(repo, selection.Commit, text, ct);
                if (observation is not { Status: "Ready", Commit: { } verifiedCommit, Excerpts: { Length: > 0 } excerpts })
                {
                    if (useMain) return new([], [], observation.Status == "Changed"
                        ? "GitHub's main branch changed while Prism was reading it. Send the request again to use the current main."
                        : $"Prism could not read GitHub's main branch ({observation.Status}). Check repository access and try again.");
                    return new([], [], observation.Status == "Changed"
                        ? "The repository's default branch changed. Use Check repository to review the new commit, or uncheck Repo code."
                        : $"Repo code could not read the selected repository ({observation.Status}). Check the repository or uncheck Repo code.");
                }

                if (useMain && options.GitHub) featureBase = new(repo, verifiedCommit);
                if (services.GitHubRun.IsConfigured(projectId, repo, verifiedCommit)) codingTarget = new(repo, verifiedCommit);

                foreach (var file in excerpts)
                {
                    var filePath = string.Join('/', file.Path.Split('/').Select(Uri.EscapeDataString));
                    var url = $"https://github.com/{repo}/blob/{verifiedCommit}/{filePath}";
                    references.Add(new($"Repo code · {file.Path}", url, verifiedCommit));
                    facts.Add(new("github-source-excerpt", url, null, file.Text));
                }
            }
        }

        if (frame is not null && options.Figma == "rest")
        {
            if (!services.Pat.Operation.Wait(0, ct)) return new([], [], "A Figma REST operation is in progress. Try again.");
            FigmaRest.Observation observation;
            try { observation = await FigmaRestEndpoints.Observe(frame, services.Pat, services.Figma, services.Clock, ct); }
            finally { services.Pat.Operation.Release(); }
            if (observation.Preview is not { } preview)
                return new([], [], $"Figma REST (PAT) could not read that frame ({observation.Status}). Check Figma settings or uncheck Figma.");
            references.Add(new("Figma REST (PAT)", frame.SourceUrl, preview.Version));
            facts.Add(new("figma-frame", frame.SourceUrl, null, $"Name: {preview.Name}. Node: {preview.NodeId}. Version: {preview.Version ?? "not reported"}. Partial text preview: {string.Join(" | ", preview.Text)}"));
        }
        if (frame is not null && options.Figma == "mcp")
        {
            if (!services.Mcp.Operation.Wait(0, ct)) return new([], [], "An MCP operation is in progress. Try again.");
            try
            {
                var profile = await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct);
                if (!profile.Enabled || profile.Endpoint is null || services.Mcp.Token(profile) is not { } token)
                    return new([], [], "Connect Figma Remote MCP for this project, or explicitly select REST (PAT) in Chat context.");
                var result = await McpRemote.Check(profile, token, frame, ct, figmaMetadata: true);
                if (profile != await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct))
                    return new([], [], "The Figma MCP profile changed. Try again with the current profile.");
                services.Mcp.Set(profile, result.Status, result.Status is "SignInRequired" or "AccessDenied" ? null : token);
                if (result.Layers is not { Length: > 0 } layers)
                    return new([], [], $"Figma Remote MCP could not verify the selected frame ({result.SourceStatus ?? result.Status}). Check the connection and frame.");
                references.Add(new("Figma Remote MCP", frame.SourceUrl, null));
                facts.Add(new("figma-frame", frame.SourceUrl, null, $"Partial Figma layer outline, up to 12 layers: {string.Join(" | ", layers)}"));
            }
            finally { services.Mcp.Operation.Release(); }
        }

        if (tracker is not null)
        {
            if (!SourceSelection.TryRead(tracker.Provider, tracker.ScopeKey, out var boardLink))
                return new([], [], "The active GitHub board link is invalid. Review the project tracker settings.");
            var (observation, _) = await GitHubProjectsEndpoints.ObserveSelection(projectId, tracker.Id, services.GitHub, db, services.Logs, ct);
            if (observation?.Board is not { } board)
                return new([], [], $"GitHub Projects could not read the active board ({observation?.Status ?? "unavailable"}). Check its connection or uncheck GitHub Projects.");
            if (tracker != await ProjectTrackerEndpoints.LoadActive(projectId, db, ct))
                return new([], [], "The active GitHub board changed. Review the new selection before sending again.");
            references.Add(new("GitHub Projects MCP (read-only)", boardLink.SourceUrl, null));
            facts.Add(new("github-board", boardLink.SourceUrl, null, $"Board: {board.Title}. Partial preview of up to eight visible cards, not a complete search."));
            facts.AddRange(board.Items.Where(item => !item.DetailsUnavailable).Take(8)
                .Select(item => new PlanningFact("github-board-card", item.Url ?? boardLink.SourceUrl, null, $"{item.Title} — {item.Status}")));
        }
        if (frame is not null && !await SourceSelectionEndpoints.SavedSelections(db, projectId)
            .AnyAsync(row => row.Provider == SourceSelection.Figma && row.ScopeKey == frame.ScopeKey, ct))
            return new([], [], "That Figma frame was removed from this project. Choose a saved frame before retrying.");
        if (repo is not null && !string.Equals(repo, await Repository(projectId, db, ct), StringComparison.OrdinalIgnoreCase))
            return new([], [], "The project's target repository changed. Check the new repository before retrying.");
        return new(facts.ToArray(), references.ToArray(), CodingTarget: codingTarget, FeatureBase: featureBase);
    }

    private static async Task<string?> Repository(Guid projectId, DevPrismDbContext db, CancellationToken ct) =>
        GitHubRepoRef.DeliveryTarget(await db.Projects.AsNoTracking().Where(project => project.Id == projectId)
            .Select(project => project.GitHubRepository).SingleOrDefaultAsync(ct));

    [GeneratedRegex(@"https://(?:www\.)?figma\.com/(?:design|file)/[^\s<>""()`]+", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex FigmaLink();

    internal sealed record SourceOptions(string? Figma, Guid? FigmaSelectionId, bool GitHub, RepoCodeSelection? RepoCode = null);
    internal sealed record RepoCodeSelection(string Repository, string Commit);
    internal sealed record RepositoryStatus(string Status, string? Repository, string? Commit, bool CanRun = false, bool UsesCurrentMain = false);
    internal sealed record ChatSource(string Label, string? Url, string? Revision);
    private sealed record TurnContext(PlanningFact[] Facts, ChatSource[] References, string? Clarification = null,
        RepoCodeSelection? CodingTarget = null, RepoCodeSelection? FeatureBase = null);
    /// <summary>Dependencies for resolving selected external read contexts.</summary>
    internal sealed record ChatContextServices(GitHubAuthorization GitHub, McpSessionState Mcp, FigmaPat Pat, FigmaRest Figma, GitHubRepoReader Repos,
        LocalRepoCoding LocalRepo, GitHubRepositoryRun GitHubRun, DotNetReactBootstrap FeatureRunner, ILoggerFactory Logs, TimeProvider Clock);
}
