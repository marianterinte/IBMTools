// Spec: Documentation V2.0/05-pornire-si-operare.md. Reset only explicitly reviewed work on a dedicated demo target.
namespace DevPrism.Api.Projects;

using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Mcp;

/// <summary>Inventories GitHub work, performs bounded reversible changes, and verifies a clean workspace.</summary>
internal sealed class DemoGitHubReset(HttpClient http, string repo, GitHubProjectRef board, string repoToken, string boardToken)
{
    private const int PageSize = 50;
    private const int MaxPages = 4;
    private const int MaxChanges = 50;
    private const string Graph = "https://api.github.com/graphql";
    private string RepositoryUrl => $"https://api.github.com/repos/{repo}";

    /// <summary>Verifies permission and lists the exact work that would be affected.</summary>
    internal async Task<Inventory> Read(CancellationToken ct)
    {
        using var repository = await Send(HttpMethod.Get, RepositoryUrl, repoToken, null, "Verify repository", ct);
        var root = repository.RootElement;
        if (!string.Equals(McpJson.Text(root, "full_name"), repo, StringComparison.OrdinalIgnoreCase)
            || McpJson.Text(root, "node_id") is not { Length: > 0 } repositoryId
            || !TryBool(root, "archived", out var archived) || archived
            || !McpJson.Property(root, "permissions", out var permissions) || !TryBool(permissions, "push", out var push) || !push)
            throw new Blocked("Repository write access could not be verified. Check the workstation Git sign-in.");

        var issues = await ListOpen("issues", ct);
        var pulls = await ListOpen("pulls", ct);
        var (boardId, cards) = await ListBoard(repositoryId, ct);
        if (issues.Length + pulls.Length + cards.Length > MaxChanges)
            throw new Blocked($"More than {MaxChanges} changes are needed. Reduce the demo backlog in GitHub before resetting.");
        return new(repositoryId, boardId, issues, pulls, cards);
    }

    /// <summary>Closes only the reviewed issues and PRs and archives only the reviewed board items.</summary>
    internal async Task Clear(Inventory inventory, CancellationToken ct)
    {
        foreach (var pull in inventory.Pulls)
            await Close("pulls", pull, ct);
        foreach (var issue in inventory.Issues)
            await Close("issues", issue, ct);
        foreach (var card in inventory.Cards)
        {
            using var response = await Send(HttpMethod.Post, Graph, boardToken, new
            {
                query = "mutation($project:ID!, $item:ID!) { archiveProjectV2Item(input:{projectId:$project,itemId:$item}) { item { id isArchived } } }",
                variables = new { project = inventory.BoardId, item = card.Id },
            }, "Archive board card", ct);
            var item = Required(Required(GraphData(response, "Archive board card"), "archiveProjectV2Item"), "item");
            if (McpJson.Text(item, "id") != card.Id || !TryBool(item, "isArchived", out var archived) || !archived)
                throw new Blocked("GitHub did not confirm a card archive. Review the remaining work before retrying.");
        }
    }

    /// <summary>Enumerates open records, excluding PRs from the issue listing, within a hard page limit.</summary>
    private async Task<WorkItem[]> ListOpen(string kind, CancellationToken ct)
    {
        var items = new Dictionary<int, WorkItem>();
        for (var page = 1; page <= MaxPages; page++)
        {
            using var response = await Send(HttpMethod.Get, $"{RepositoryUrl}/{kind}?state=open&per_page={PageSize}&page={page}",
                repoToken, null, "List open GitHub work", ct);
            if (response.RootElement.ValueKind != JsonValueKind.Array) throw Incomplete();
            foreach (var entry in response.RootElement.EnumerateArray())
            {
                if (kind == "issues" && McpJson.Property(entry, "pull_request", out _)) continue;
                if (!McpJson.Property(entry, "number", out var number) || number.ValueKind != JsonValueKind.Number
                    || !number.TryGetInt32(out var id) || id <= 0 || McpJson.Text(entry, "state") != "open"
                    || !ValidWorkUrl(McpJson.Text(entry, "html_url"), kind == "issues" ? "issues" : "pull", id)
                    || McpJson.Text(entry, "node_id") is not { Length: > 0 } nodeId
                    || !items.TryAdd(id, new(id, LimitTitle(McpJson.Text(entry, "title")), nodeId))) throw Incomplete();
            }
            if (response.RootElement.GetArrayLength() < PageSize) return items.Values.OrderBy(item => item.Number).ToArray();
        }
        throw Incomplete();
    }

    /// <summary>Reads active board items and rejects cross-repo or inaccessible cards instead of archiving shared work.</summary>
    private async Task<(string BoardId, BoardCard[] Cards)> ListBoard(string repositoryId, CancellationToken ct)
    {
        var ownerType = board.OwnerType == "org" ? "organization" : "user";
        var cards = new Dictionary<string, BoardCard>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? projectId = null, cursor = null;
        for (var page = 0; page < MaxPages; page++)
        {
            using var response = await Send(HttpMethod.Post, Graph, boardToken, new
            {
                query = $$"""
                    query($owner:String!, $number:Int!, $after:String) {
                      {{ownerType}}(login:$owner) { projectV2(number:$number) {
                        id url viewerCanUpdate
                        items(first:{{PageSize}},after:$after,archivedStates:NOT_ARCHIVED) {
                          pageInfo { hasNextPage endCursor }
                          nodes { id isArchived content { __typename
                            ... on Issue { title repository { id nameWithOwner } }
                            ... on PullRequest { title repository { id nameWithOwner } }
                            ... on DraftIssue { title }
                          } }
                        }
                      } }
                    }
                    """,
                variables = new { owner = board.Owner, number = board.Number, after = cursor },
            }, "List GitHub board cards", ct);
            var project = Required(Required(GraphData(response, "List GitHub board cards"), ownerType), "projectV2");
            if (!string.Equals(McpJson.Text(project, "url"), board.Url, StringComparison.OrdinalIgnoreCase)
                || !TryBool(project, "viewerCanUpdate", out var writable) || !writable)
                throw new Blocked("The connected GitHub account cannot edit the configured demo board.");
            var id = McpJson.Text(project, "id");
            if (string.IsNullOrEmpty(id) || (projectId is not null && projectId != id)) throw Incomplete();
            projectId = id;
            var items = Required(project, "items");
            var nodes = Required(items, "nodes");
            if (nodes.ValueKind != JsonValueKind.Array) throw Incomplete();
            foreach (var node in nodes.EnumerateArray())
            {
                if (!TryBool(node, "isArchived", out var archived)) throw Incomplete();
                if (archived) continue;
                var content = Required(node, "content");
                if (McpJson.Text(content, "__typename") != "DraftIssue"
                    && (!McpJson.Property(content, "repository", out var repository)
                        || McpJson.Text(repository, "id") != repositoryId
                        || !string.Equals(McpJson.Text(repository, "nameWithOwner"), repo, StringComparison.OrdinalIgnoreCase)))
                    throw new Blocked("The board contains a card outside the demo repository or a card that could not be identified. Reset was blocked.");
                var itemId = McpJson.Text(node, "id");
                if (string.IsNullOrEmpty(itemId) || !cards.TryAdd(itemId, new(itemId, LimitTitle(McpJson.Text(content, "title"))))) throw Incomplete();
            }
            var info = Required(items, "pageInfo");
            if (!TryBool(info, "hasNextPage", out var next)) throw Incomplete();
            if (!next) return (projectId, cards.Values.OrderBy(card => card.Id, StringComparer.Ordinal).ToArray());
            cursor = McpJson.Text(info, "endCursor");
            if (string.IsNullOrEmpty(cursor) || !cursors.Add(cursor)) throw Incomplete();
        }
        throw Incomplete();
    }

    /// <summary>Checks the updated state and item identity returned by GitHub.</summary>
    private async Task Close(string kind, WorkItem item, CancellationToken ct)
    {
        using var response = await Send(HttpMethod.Patch, $"{RepositoryUrl}/{kind}/{item.Number}", repoToken, new { state = "closed" },
            kind == "issues" ? "Close issue" : "Close PR", ct);
        var root = response.RootElement;
        if (McpJson.Text(root, "state") != "closed" || McpJson.Text(root, "node_id") != item.NodeId
            || !ValidWorkUrl(McpJson.Text(root, "html_url"), kind == "issues" ? "issues" : "pull", item.Number))
            throw new Blocked("GitHub did not confirm the expected closed item. Review the remaining work before retrying.");
    }

    /// <summary>Reads bounded JSON from the fixed GitHub API and returns safe operation-level failures.</summary>
    private async Task<JsonDocument> Send(HttpMethod method, string url, string credential, object? body, string step, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new Blocked($"{step}: GitHub returned HTTP {(int)response.StatusCode}. Check access or rate limits before retrying.");
        await using var stream = new McpBoundedStream(await response.Content.ReadAsStreamAsync(ct), 4_000_000);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static JsonElement GraphData(JsonDocument response, string step) => McpJson.Property(response.RootElement, "errors", out _)
        ? throw new Blocked($"{step}: GitHub did not confirm the operation. Check board permissions and review again.")
        : Required(response.RootElement, "data");

    private static JsonElement Required(JsonElement value, string property) => McpJson.Property(value, property, out var result) ? result : throw Incomplete();

    private static bool TryBool(JsonElement value, string property, out bool result)
    {
        result = false;
        if (!McpJson.Property(value, property, out var field) || field.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        result = field.GetBoolean();
        return true;
    }

    private bool ValidWorkUrl(string? url, string kind, int number) => string.Equals(url, $"https://github.com/{repo}/{kind}/{number}", StringComparison.OrdinalIgnoreCase);
    private string LimitTitle(string? title) => title is null ? "Untitled"
        : OpenCodeModelProbe.Sensitive(title, repoToken) || OpenCodeModelProbe.Sensitive(title, boardToken) ? "Title hidden"
        : new(title.Take(160).Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
    private static Blocked Incomplete() => new("GitHub inventory was incomplete or unverified. Review the remaining work before retrying.");

    internal sealed record WorkItem(int Number, string Title, string NodeId);
    internal sealed record BoardCard(string Id, string Title);
    internal sealed record Inventory(string RepositoryId, string BoardId, WorkItem[] Issues, WorkItem[] Pulls, BoardCard[] Cards)
    {
        internal bool Empty => Issues.Length == 0 && Pulls.Length == 0 && Cards.Length == 0;
        /// <summary>Binds confirmation to the exact resources, identities and titles shown in review.</summary>
        internal string Fingerprint(string repository, string boardUrl, Guid projectId) => Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { repository, boardUrl, projectId, inventory = this })));
    }

    internal sealed class Blocked(string message) : Exception(message);
}
