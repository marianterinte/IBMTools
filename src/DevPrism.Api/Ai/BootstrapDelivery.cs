// Spec: 09_CHAT_AND_ACTIONS and 12_SECURITY_AND_OPERATIONS. Publish only tested starter commits to a reviewed branch.
namespace DevPrism.Api.Ai;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using static RatingCodingPilot;

internal sealed partial class DotNetReactBootstrap
{
    internal static string LocalBranch(Guid version) => "prism/bootstrap-dotnet-react-" + version.ToString("N")[..12];

    internal static bool ValidPublishBranch(string? branch) => branch is { Length: <= 80 } && PublishBranch().IsMatch(branch);

    [GeneratedRegex(@"\A(?:prism|feature)/[A-Za-z0-9][A-Za-z0-9_-]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex PublishBranch();

    private static string PublicationRecord(string directory) => Path.Combine(directory, ".git", "prism-dishrating-starter-delivery.json");

    /// <summary>Recovers the local commit and last confirmed delivery without calling GitHub.</summary>
    internal async Task<Artifact?> FindArtifact(Guid projectId, Guid version, string repo, CancellationToken ct)
    {
        if (Target(projectId, repo) is not { } target) return null;
        var branch = LocalBranch(version);
        var result = await Run(target.Git, ["-C", target.Directory, "rev-parse", "--verify", "refs/heads/" + branch + "^{commit}"], null, ct);
        if (result.Exit != 0 || !GitHubRepoReader.ValidCommit(result.Output)) return null;
        try
        {
            var file = new FileInfo(PublicationRecord(target.Directory));
            if (file.Exists && file.Length <= 8192
                && JsonSerializer.Deserialize<Publication>(await File.ReadAllTextAsync(file.FullName, ct)) is { } previous
                && previous.Commit == result.Output)
                return new(branch, result.Output, previous.Branch, previous.Result);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new(branch, result.Output);
    }

    internal async Task RecordDelivery(Guid projectId, string repo, string branch, string commit, DeliveryResult result, CancellationToken ct)
    {
        if (result.BranchUrl is null || Target(projectId, repo) is not { } target) return;
        var path = PublicationRecord(target.Directory);
        var temporary = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new Publication(branch, commit, result)), ct);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Returns a partial outcome when publication succeeds but GitHub has not added the issue to the board.</summary>
    internal async Task<DeliveryResult> Deliver(Guid projectId, Guid version, ProjectChatEndpoints.RepoCodeSelection approved,
        string branch, string reviewedCommit, GitHubProjectRef board, McpSessionState.AccessToken? boardToken, CancellationToken ct,
        OpenCodeModelProbe.PlanningProposal? feature = null, Guid? featureId = null)
    {
        if (Target(projectId, approved.Repository, feature is not null) is not { } target)
            return new("Unavailable", "The configured bootstrap repository is unavailable.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(55));
        var token = deadline.Token;
        var commit = "";
        string? branchUrl = null;
        string? issueUrl = null;
        var remote = "https://github.com/" + target.Repository + ".git";
        var reference = "refs/heads/" + branch;
        Task<CommandResult> Git(string[] args, string? input = null, int limit = 512) => Run(target.Git,
            ["-C", target.Directory, "-c", "core.hooksPath=/dev/null", "-c", "http.followRedirects=false", "-c", "protocol.allow=never",
             "-c", "protocol.https.allow=always", .. args], input, token, limit, utf8: true, nonInteractiveGit: true);
        try
        {
            if (!await (feature is null ? CheckLocal(target, approved.Commit, token) : CheckOrigin(target, token)))
                return new("StaleBase", "The reviewed repository is unavailable.");
            var built = await Git(["rev-parse", "--verify", "refs/heads/" + (feature is null ? LocalBranch(version) : FeatureBranch(version, feature.Title)) + "^{commit}"]);
            if (built.Exit != 0 || !GitHubRepoReader.ValidCommit(built.Output)) return new("BuildRequired", "Build and verify the starter before publishing it.");
            commit = built.Output;
            if (commit != reviewedCommit) return new("StaleBuild", "The local commit changed. Refresh the run before publishing.");
            var parent = await Git(["show", "-s", "--format=%P", commit]);
            var changed = await Git(["diff-tree", "--no-commit-id", "--name-status", "-r", approved.Commit, commit], limit: 4096);
            var template = ReadTemplate();
            var paths = changed.Output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
            if (parent.Exit != 0 || parent.Output != approved.Commit || changed.Exit != 0
                || (feature is null ? !paths.Order(StringComparer.Ordinal).SequenceEqual(template.Keys.Select(path => "A\t" + path).Order(StringComparer.Ordinal))
                    : paths.Length is < 1 or > 3 || paths.Any(path => !path.StartsWith("M\t", StringComparison.Ordinal) || !FeaturePaths.Contains(path[2..]))))
                return new("StaleBuild", "The local commit no longer matches the approved base and file list.");
            foreach (var (path, content) in feature is null ? template : [])
            {
                var expected = await Git(["hash-object", "--stdin"], content);
                var actual = await Git(["rev-parse", commit + ":" + path]);
                if (expected.Exit != 0 || actual.Exit != 0 || expected.Output != actual.Output)
                    return new("StaleBuild", "The files on the local branch differ from the verified starter.");
            }

            var head = await Git(["ls-remote", remote, feature is null ? "HEAD" : "refs/heads/main"]);
            if (feature is not null && head.Exit == 0 && GitHubRepoReader.ValidCommit(head.Output.Split('\t')[0])
                && head.Output.Split('\t')[0] != approved.Commit)
                return new("MainMoved", MainMoved);
            if (head.Exit != 0 || head.Output.Split('\t')[0] != approved.Commit)
                return new("StaleBase", "The default GitHub branch changed or could not be checked.");
            var existing = await Git(["ls-remote", remote, reference]);
            if (existing.Exit != 0) return new("Unavailable", "Could not check the destination branch.");
            var expectedRef = commit + "\t" + reference;
            if (existing.Output.Length != 0 && existing.Output != expectedRef)
                return new("BranchExists", "That GitHub branch already exists with a different commit. Choose a new branch name.");
            if (existing.Output.Length == 0)
            {
                // An empty lease means create only; even a concurrent branch creation must not be overwritten.
                await Git(["push", "--porcelain", "--force-with-lease=" + reference + ":", remote, commit + ":" + reference]);
                var verified = await Git(["ls-remote", remote, reference]);
                if (verified.Exit != 0 || verified.Output != expectedRef)
                    return new("PushUnconfirmed", "GitHub did not confirm the push. Check repository permissions and try the same branch again.");
            }
            branchUrl = $"https://github.com/{target.Repository}/tree/{branch}";

            var credential = await Git(["credential", "fill"], $"protocol=https\nhost=github.com\npath={target.Repository}.git\n\n", 8192);
            var secret = credential.Exit == 0 ? credential.Output.Split('\n').Select(line => line.TrimEnd('\r'))
                .FirstOrDefault(line => line.StartsWith("password=", StringComparison.Ordinal))?[9..] : null;
            if (string.IsNullOrWhiteSpace(secret)) return new("IssueAuthRequired", "The branch is online. Sign in through Git on this workstation to let Prism create the issue.", branchUrl);

            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DevPrism/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var endpoint = "https://api.github.com/repos/" + target.Repository + "/issues";
            var key = featureId is { } id ? "dishrating-feature-" + id.ToString("N") : "dishrating-starter-v1";
            var marker = $"<!-- devprism:{key} -->";
            var ledger = Path.Combine(target.Directory, ".git", featureId is null ? "prism-dishrating-starter-issue" : "prism-" + key + "-issue");
            int issueNumber;
            string? nodeId = null;
            var known = File.Exists(ledger) ? (await File.ReadAllTextAsync(ledger, token)).Trim() : "";
            if (!int.TryParse(known, out issueNumber) || issueNumber <= 0)
            {
                using var list = await Send(http, HttpMethod.Get, endpoint + "?state=all&per_page=100", secret, null, token);
                if (!list.IsSuccessStatusCode) return new("IssueUnavailable", "The branch is online. GitHub did not allow Prism to look up an existing starter issue.", branchUrl);
                using var issues = await ReadJson(list, token);
                var matches = issues.RootElement.EnumerateArray().Where(issue => !issue.TryGetProperty("pull_request", out _)
                    && (McpJson.Text(issue, "body")?.Contains(marker, StringComparison.Ordinal) == true
                        || feature is not null && McpJson.Text(issue, "title") == feature.Title && MatchesManualIssue(issue, feature))).Take(2).ToArray();
                if (matches.Length > 1) return new("IssueUnconfirmed", "More than one GitHub issue matches this work item. Prism did not create another issue.", branchUrl);
                var previous = matches.FirstOrDefault();
                if (previous.ValueKind == JsonValueKind.Object)
                {
                    issueNumber = previous.GetProperty("number").GetInt32();
                    nodeId = McpJson.Text(previous, "node_id");
                }
                else
                {
                    if (known == "attempted") return new("IssueUnconfirmed", "The branch is online. An earlier issue request was not confirmed; check GitHub Issues before creating another item.", branchUrl);
                    await File.WriteAllTextAsync(ledger, "attempted", token);
                    using var created = await Send(http, HttpMethod.Post, endpoint, secret, new
                    {
                        title = feature?.Title ?? "Initialize DishRating (.NET + React)",
                        body = $"{marker}\n{(feature is null ? "Initial ASP.NET Core and React project. Both builds, two API smoke tests and two frontend tests passed."
                            : feature.Description + "\n\nAcceptance criteria:\n- " + string.Join("\n- ", feature.AcceptanceCriteria)
                            + "\n\nVerified: .NET and React builds, API and frontend checks passed.")}\n\nBranch: {branchUrl}\nCommit: `{commit}`",
                    }, token);
                    if (!created.IsSuccessStatusCode)
                    {
                        if ((int)created.StatusCode is 400 or 401 or 403 or 404 or 410 or 422 or 429) File.Delete(ledger);
                        return new("IssueUnavailable", $"The branch is online. GitHub issue creation was not confirmed (HTTP {(int)created.StatusCode}).", branchUrl);
                    }
                    using var issue = await ReadJson(created, token);
                    issueNumber = issue.RootElement.GetProperty("number").GetInt32();
                    nodeId = McpJson.Text(issue.RootElement, "node_id");
                }
                await File.WriteAllTextAsync(ledger, issueNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
            }
            issueUrl = $"https://github.com/{target.Repository}/issues/{issueNumber}";
            if (nodeId is null)
            {
                using var found = await Send(http, HttpMethod.Get, endpoint + "/" + issueNumber, secret, null, token);
                if (found.IsSuccessStatusCode)
                {
                    using var issue = await ReadJson(found, token);
                    if (McpJson.Text(issue.RootElement, "body")?.Contains(marker, StringComparison.Ordinal) == true
                        || feature is not null && McpJson.Text(issue.RootElement, "title") == feature.Title && MatchesManualIssue(issue.RootElement, feature))
                        nodeId = McpJson.Text(issue.RootElement, "node_id");
                }
            }
            var pull = feature is null ? null : await EnsurePullRequest(http, target.Repository, secret, branch, commit, approved.Commit, feature.Title, issueNumber, token);
            if (nodeId is not null && boardToken?.CanWriteProjects == true && await AddToBoard(http, board, nodeId, boardToken.Value, feature is not null, token))
                return new("Delivered", "Branch published, issue created and added to the project board.", branchUrl, issueUrl, board.Url, pull);
            if (boardToken?.CanWriteProjects != true)
                return new("BoardPermissionRequired", "The branch and issue are online. Authorize board writing in GitHub Connections, then retry to add the same issue to the board.", branchUrl, issueUrl, PullRequest: pull);
            return new("BoardUnconfirmed", "The branch and issue are online. GitHub did not confirm that the issue was added to the board.", branchUrl, issueUrl, PullRequest: pull);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (IOException or HttpRequestException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException))
        {
            return new("DeliveryUnconfirmed", "Prism could not confirm every GitHub step. Retry with the same branch to resume.", branchUrl, issueUrl);
        }
    }

    /// <summary>Recognizes an issue created with the older prefilled GitHub link without matching on title alone.</summary>
    private static bool MatchesManualIssue(JsonElement issue, OpenCodeModelProbe.PlanningProposal feature)
    {
        var expected = (feature.Kind == "user-story" ? "User Story" : "Feature") + "\n\n" + feature.Description
            + "\n\nAcceptance criteria:\n- " + string.Join("\n- ", feature.AcceptanceCriteria);
        var body = McpJson.Text(issue, "body")?.ReplaceLineEndings("\n").Trim();
        return body == expected || body?.StartsWith(expected + "\n\nDesign reference: ", StringComparison.Ordinal) == true;
    }

    private static async Task<bool> AddToBoard(HttpClient http, GitHubProjectRef board, string issue, string secret, bool setTodo, CancellationToken ct)
    {
        const string endpoint = "https://api.github.com/graphql";
        var ownerType = board.OwnerType == "org" ? "organization" : "user";
        using var lookup = await Send(http, HttpMethod.Post, endpoint, secret, new
        {
            query = $"query($owner:String!, $number:Int!) {{ {ownerType}(login:$owner) {{ projectV2(number:$number) {{ id viewerCanUpdate field(name:\"Status\") {{ ... on ProjectV2SingleSelectField {{ id options {{ id name }} }} }} }} }} }}",
            variables = new { owner = board.Owner, number = board.Number },
        }, ct);
        if (!lookup.IsSuccessStatusCode) return false;
        using var data = await ReadJson(lookup, ct);
        if (!McpJson.Property(data.RootElement, "data", out var root) || !McpJson.Property(root, ownerType, out var owner)
            || !McpJson.Property(owner, "projectV2", out var project) || McpJson.Text(project, "id") is not { } projectId
            || !McpJson.Property(project, "viewerCanUpdate", out var write) || write.ValueKind != JsonValueKind.True) return false;
        using var result = await Send(http, HttpMethod.Post, endpoint, secret, new
        {
            query = "mutation($project:ID!, $issue:ID!) { addProjectV2ItemById(input:{projectId:$project,contentId:$issue}) { item { id } } }",
            variables = new { project = projectId, issue },
        }, ct);
        if (!result.IsSuccessStatusCode) return false;
        using var json = await ReadJson(result, ct);
        if (!McpJson.Property(json.RootElement, "data", out var resultData) || !McpJson.Property(resultData, "addProjectV2ItemById", out var added)
            || !McpJson.Property(added, "item", out var item) || McpJson.Text(item, "id") is not { } itemId) return false;
        if (!setTodo) return true;
        if (!McpJson.Property(project, "field", out var field) || McpJson.Text(field, "id") is not { } fieldId
            || !McpJson.Property(field, "options", out var options) || options.ValueKind != JsonValueKind.Array) return false;
        var todo = options.EnumerateArray().FirstOrDefault(option => string.Equals(McpJson.Text(option, "name"), "Todo", StringComparison.OrdinalIgnoreCase));
        if (McpJson.Text(todo, "id") is not { } optionId) return false;
        using var updated = await Send(http, HttpMethod.Post, endpoint, secret, new
        {
            query = "mutation($project:ID!, $item:ID!, $field:ID!, $option:String!) { updateProjectV2ItemFieldValue(input:{projectId:$project,itemId:$item,fieldId:$field,value:{singleSelectOptionId:$option}}) { projectV2Item { id } } }",
            variables = new { project = projectId, item = itemId, field = fieldId, option = optionId },
        }, ct);
        if (!updated.IsSuccessStatusCode) return false;
        using var updatedJson = await ReadJson(updated, ct);
        return McpJson.Property(updatedJson.RootElement, "data", out var dataRoot) && McpJson.Property(dataRoot, "updateProjectV2ItemFieldValue", out var changed)
            && McpJson.Property(changed, "projectV2Item", out var updatedItem) && McpJson.Text(updatedItem, "id") == itemId;
    }

    private static async Task<HttpResponseMessage> Send(HttpClient http, HttpMethod method, string url, string credential, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<JsonDocument> ReadJson(HttpResponseMessage response, CancellationToken ct)
    {
        await using var body = new McpBoundedStream(await response.Content.ReadAsStreamAsync(ct), 2_000_000);
        return await JsonDocument.ParseAsync(body, cancellationToken: ct);
    }

    internal sealed record DeliveryResult(string Status, string Message, string? BranchUrl = null, string? IssueUrl = null, string? BoardUrl = null, PullRequest? PullRequest = null);
    private sealed record Publication(string Branch, string Commit, DeliveryResult Result);
    internal sealed record Artifact(string Branch, string Commit, string? PublishedBranch = null, DeliveryResult? Delivery = null);
}
