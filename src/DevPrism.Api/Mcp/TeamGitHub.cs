// Documentation V3/03-review-si-dovezi.md — read-only GitHub observations independent of the demo runner.
namespace DevPrism.Api.Mcp;

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DevPrism.Api.Projects;

internal sealed class TeamGitHub(IConfiguration config, TimeProvider clock, HttpClient http)
{
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024 };

    public TeamGitHub(IConfiguration config, TimeProvider clock) : this(config, clock, SharedHttp) { }

    internal sealed record BranchObservation(string Status, string? Branch, string? Commit);

    /// <summary>Verifies a saved branch or the provider's default branch, independently of the local runner.</summary>
    internal async Task<BranchObservation> ObserveBranch(Guid projectId, string repo, string? branch, CancellationToken ct,
        McpSessionState.AccessToken? provisionedGrant, Guid? provisioningOperation)
    {
        var credential = RepositoryCredential(projectId, repo, provisionedGrant);
        var metadata = await Read($"repos/{repo}", ct, credential);
        if (metadata.Status != "Read") return new(metadata.Status, branch, null);
        if (!string.Equals(McpJson.Text(metadata.Json, "full_name"), repo, StringComparison.OrdinalIgnoreCase)
            || provisioningOperation is Guid operation && !GitHubRepositoryProvisioning.Matches(metadata.Json, repo, operation))
            return new("UnverifiedResponse", branch, null);
        branch ??= McpJson.Text(metadata.Json, "default_branch");
        if (branch is null) return new("EmptyRepository", null, null);
        if (!GitHubRepoReader.ValidBranch(branch)) return new("UnverifiedResponse", null, null);
        var observed = await Read($"repos/{repo}/branches/{Uri.EscapeDataString(branch)}", ct, credential);
        if (observed.Status is "NotFoundOrPrivate") return new("BranchMissing", branch, null);
        if (observed.Status != "Read") return new(observed.Status, branch, null);
        if (McpJson.Text(observed.Json, "name") != branch || !McpJson.Property(observed.Json, "commit", out var commit)
            || McpJson.Text(commit, "sha") is not { } sha || !GitHubRepoReader.ValidCommit(sha)) return new("UnverifiedResponse", branch, null);
        return new("Ready", branch, sha);
    }

    /// <summary>Reads the PR and checks for its exact head; it does not write to GitHub.</summary>
    internal async Task<(string Status, TeamPullObservation? Pull)> Observe(Guid projectId, string repo, int number, CancellationToken ct,
        McpSessionState.AccessToken? provisionedGrant = null)
    {
        var credential = RepositoryCredential(projectId, repo, provisionedGrant);
        var result = await Read($"repos/{repo}/pulls/{number}", ct, credential);
        if (result.Status != "Read") return (result.Status, null);
        var pull = result.Json;
        if (Number(pull, "number") != number || !McpJson.Property(pull, "base", out var basis)
            || !McpJson.Property(basis, "repo", out var repository) || Text(repository, "node_id", 256) is not { } repoId
            || !string.Equals(McpJson.Text(repository, "full_name"), repo, StringComparison.OrdinalIgnoreCase)
            || Text(basis, "ref", 255) is not { } branch || Text(basis, "sha", 64) is not { } baseSha || !GitHubRepoReader.ValidCommit(baseSha)
            || !McpJson.Property(pull, "head", out var head) || Text(head, "sha", 64) is not { } sha || !GitHubRepoReader.ValidCommit(sha)
            || Time(pull, "created_at") is not { } created || Text(pull, "node_id", 256) is not { } pullId)
            return ("UnverifiedResponse", null);

        var checks = await Read($"repos/{repo}/commits/{sha}/check-runs?per_page=100", ct, credential);
        var parsed = new List<TeamCheck>();
        var coverage = checks.Status;
        if (coverage == "Read")
        {
            if (!McpJson.Property(checks.Json, "check_runs", out var runs) || runs.ValueKind != JsonValueKind.Array)
                coverage = "UnverifiedResponse";
            else
            {
                if (Number(checks.Json, "total_count") != runs.GetArrayLength() || runs.GetArrayLength() > 100) coverage = "Partial";
                foreach (var item in runs.EnumerateArray().Take(100))
                {
                    var appId = McpJson.Property(item, "app", out var app) ? Number(app, "id") : null;
                    if (McpJson.Text(item, "head_sha") != sha || Number(item, "id") is not > 0
                        || appId is not > 0 || Text(item, "name", 256) is not { } name)
                    { coverage = "Partial"; continue; }
                    var runId = Number(item, "id")!.Value;
                    var suiteId = McpJson.Property(item, "check_suite", out var suite) ? Number(suite, "id") : null;
                    parsed.Add(new($"{appId}:{name}", runId, name, McpJson.Text(item, "status") == "completed"
                        ? Text(item, "conclusion", 32) ?? "unknown" : "pending", Time(item, "completed_at"), suiteId));
                }
            }
        }
        var merged = Time(pull, "merged_at");
        return ("Read", new TeamPullObservation(repo, repoId, pullId, number, Text(pull, "title", 256) ?? $"PR #{number}",
            branch, baseSha, sha, merged is not null ? "Merged" : McpJson.Text(pull, "state") == "open" ? "Open" : "Closed",
            created, merged, Actor(pull, "user"), Actor(pull, "merged_by"), clock.GetUtcNow(), coverage,
            parsed.GroupBy(check => check.Key).Select(group =>
            {
                var latest = group.MaxBy(check => check.RunId)!;
                return group.Select(check => check.SuiteId).Distinct().Skip(1).Any() ? latest with { Result = "ambiguous" } : latest;
            }).ToArray()));
    }

    /// <summary>Resolves a manager-entered login to the stable account returned by GitHub.</summary>
    internal async Task<TeamGitHubActor?> ResolveUser(string login, CancellationToken ct)
    {
        if (login.Length is < 1 or > 39 || login.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '-')) return null;
        var response = await Read("users/" + login, ct);
        return response.Status == "Read" ? ParseActor(response.Json) : null;
    }

    private string? RepositoryCredential(Guid projectId, string repo, McpSessionState.AccessToken? grant)
    {
        var approved = GitHubRepoRef.Parse(config[$"TeamDelivery:PrivateRepositories:{projectId:D}"]);
        return grant?.Value ?? (string.Equals(repo, approved, StringComparison.OrdinalIgnoreCase) ? config["TeamDelivery:GitHubReadToken"] : null);
    }

    /// <summary>Uses only fixed GitHub REST host routes built from validated project settings and provider IDs.</summary>
    private async Task<(string Status, JsonElement Json)> Read(string path, CancellationToken ct, string? credential = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/" + path);
        request.Headers.UserAgent.ParseAdd("DevPrism/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (credential is { Length: > 0 and <= 4096 } token && !token.Any(char.IsWhiteSpace))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return (response.StatusCode switch
            {
                HttpStatusCode.Forbidden when response.Headers.RetryAfter is not null || response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
                    && remaining.Contains("0") => "RateLimited",
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "AccessDenied",
                HttpStatusCode.NotFound => "NotFoundOrPrivate",
                HttpStatusCode.TooManyRequests => "RateLimited",
                _ => "Unavailable",
            }, default);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return ("Read", json.RootElement.Clone());
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is OperationCanceledException or HttpRequestException or JsonException)
        { return ("Unavailable", default); }
    }

    private static string? Text(JsonElement item, string key, int limit) => McpJson.Text(item, key) is { Length: > 0 } text && text.Length <= limit ? text : null;
    private static long? Number(JsonElement item, string key) => McpJson.Property(item, key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var parsed) ? parsed : null;
    private static DateTimeOffset? Time(JsonElement item, string key) => DateTimeOffset.TryParse(McpJson.Text(item, key), CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal, out var time) ? time.ToUniversalTime() : null;
    private static TeamGitHubActor? Actor(JsonElement item, string key) => McpJson.Property(item, key, out var actor) ? ParseActor(actor) : null;
    private static TeamGitHubActor? ParseActor(JsonElement actor) =>
        Text(actor, "login", 100) is { } login && Text(actor, "node_id", 256) is { } id
            ? new(id, login, McpJson.Text(actor, "type") == "Bot" || login.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase)) : null;
}

internal sealed record TeamGitHubActor(string Id, string Login, bool Bot);
internal sealed record TeamCheck(string Key, long RunId, string Name, string Result, DateTimeOffset? CompletedAt, long? SuiteId = null);
internal sealed record TeamPullObservation(string Repo, string RepoId, string PullId, int Number, string Title, string Branch, string Base, string Head,
    string State, DateTimeOffset OpenedAt, DateTimeOffset? MergedAt, TeamGitHubActor? Author, TeamGitHubActor? MergedBy,
    DateTimeOffset ObservedAt, string CheckCoverage, TeamCheck[] Checks)
{
    public string Url => $"https://github.com/{Repo}/pull/{Number}";
}
