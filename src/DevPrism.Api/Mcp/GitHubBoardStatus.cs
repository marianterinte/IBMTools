// Spec: Documentation V2.0/06-arhitectura-si-api.md. Changes a single field on an existing project card.
namespace DevPrism.Api.Mcp;

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DevPrism.Api.Projects;

internal static partial class GitHubBoardStatus
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false });
    private const string Graph = "https://api.github.com/graphql";

    internal sealed record Result(string Outcome, string? Status = null);

    /// <summary>Accepts only bounded, opaque GitHub node IDs.</summary>
    internal static string? ValidNodeId(string? value) => value is { Length: > 0 and <= 256 }
        && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '+' or '/' or '=') ? value : null;

    /// <summary>Uses the same credential as the active board read, with no new scopes or retries.</summary>
    internal static Task<Result> Move(GitHubProjectRef board, long itemId, string? nodeId, string? expected, string target,
        McpSessionState.AccessToken grant, Func<CancellationToken, Task<bool>> stillSelected, CancellationToken ct) =>
        MoveWithClient(Http, board, itemId, nodeId, expected, target, grant, stillSelected, ct);

    /// <summary>Rechecks the selected card, current status and live options, then writes only the verified Status field.</summary>
    internal static async Task<Result> MoveWithClient(HttpClient http, GitHubProjectRef board, long itemId, string? nodeId,
        string? expected, string target, McpSessionState.AccessToken grant, Func<CancellationToken, Task<bool>> stillSelected, CancellationToken ct)
    {
        if (!grant.CanWriteProjects) return new("WriteAccessRequired");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var token = deadline.Token;
        var writeStarted = false;
        try
        {
            // Older MCP snapshots may omit the GraphQL ID. Resolve it by the numeric item ID inside this exact project.
            if (nodeId is null)
            {
                var ownerPath = board.OwnerType == "org" ? "orgs" : "users";
                var path = FormattableString.Invariant($"https://api.github.com/{ownerPath}/{board.Owner}/projectsV2/{board.Number}/items/{itemId}");
                using var rest = await Send(http, HttpMethod.Get, path, grant, null, token);
                if (!rest.IsSuccessStatusCode) return new(ReadFailure(rest.StatusCode));
                var body = await Read(rest, token);
                if (Id(Member(body, "id")) != itemId || ValidNodeId(McpJson.Text(body, "node_id")) is not { } resolved)
                    return new("ItemUnavailable");
                nodeId = resolved;
            }

            using var lookup = await Send(http, HttpMethod.Post, Graph, grant, new
            {
                query = """
                    query($item: ID!) {
                      node(id: $item) { ... on ProjectV2Item {
                        id fullDatabaseId isArchived
                        project {
                          id url closed viewerCanUpdate
                          field(name: "Status") { ... on ProjectV2SingleSelectField { id options { id name } } }
                        }
                        fieldValueByName(name: "Status") { ... on ProjectV2ItemFieldSingleSelectValue { optionId name } }
                      } }
                    }
                    """,
                variables = new { item = nodeId },
            }, token);
            if (!lookup.IsSuccessStatusCode) return new(ReadFailure(lookup.StatusCode));
            var observed = await Read(lookup, token);
            if (HasGraphErrors(observed)) return new(GraphFailure(observed));
            var entry = Member(Member(observed, "data"), "node");
            var project = Member(entry, "project");
            if (McpJson.Text(entry, "id") != nodeId || Id(Member(entry, "fullDatabaseId")) != itemId
                || Member(entry, "isArchived").ValueKind != JsonValueKind.False
                || !string.Equals(McpJson.Text(project, "url"), board.Url, StringComparison.OrdinalIgnoreCase)
                || ValidNodeId(McpJson.Text(project, "id")) is not { } projectId) return new("ItemUnavailable");
            if (Member(project, "viewerCanUpdate").ValueKind != JsonValueKind.True || Member(project, "closed").ValueKind != JsonValueKind.False)
                return new("AccessDenied");

            var field = Member(project, "field");
            var options = Member(field, "options");
            if (ValidNodeId(McpJson.Text(field, "id")) is not { } fieldId || options.ValueKind != JsonValueKind.Array)
                return new("StatusUnavailable");
            var matches = options.EnumerateArray().Where(option => McpJson.Text(option, "name") == target).Take(2).ToArray();
            if (matches is not [var option] || ValidNodeId(McpJson.Text(option, "id")) is not { } optionId)
                return new("StatusUnavailable");

            var prior = Member(entry, "fieldValueByName");
            var current = McpJson.Text(prior, "name");
            if (prior.ValueKind != JsonValueKind.Null && (current is null || ValidNodeId(McpJson.Text(prior, "optionId")) is null))
                return new("StatusUnavailable");
            if (current != expected) return new("StatusChanged");
            if (!await stillSelected(token)) return new("TrackerChanged");
            if (current == target) return new("Confirmed", target);

            writeStarted = true;
            using var update = await Send(http, HttpMethod.Post, Graph, grant, new
            {
                query = """
                    mutation($project: ID!, $item: ID!, $field: ID!, $option: String!) {
                      updateProjectV2ItemFieldValue(input: {projectId: $project, itemId: $item, fieldId: $field, value: {singleSelectOptionId: $option}}) {
                        projectV2Item { id fieldValueByName(name: "Status") { ... on ProjectV2ItemFieldSingleSelectValue { optionId name } } }
                      }
                    }
                    """,
                variables = new { project = projectId, item = nodeId, field = fieldId, option = optionId },
            }, token);
            if (!update.IsSuccessStatusCode)
                return new(update.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                    ? ReadFailure(update.StatusCode) : "Unconfirmed");
            var updated = await Read(update, token);
            if (HasGraphErrors(updated)) return new(GraphFailure(updated, "Unconfirmed"));
            var changed = Member(Member(Member(updated, "data"), "updateProjectV2ItemFieldValue"), "projectV2Item");
            var status = Member(changed, "fieldValueByName");
            return McpJson.Text(changed, "id") == nodeId && McpJson.Text(status, "optionId") == optionId && McpJson.Text(status, "name") == target
                ? new("Confirmed", target) : new("Unconfirmed");
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or IOException or JsonException or OperationCanceledException))
        { return new(writeStarted ? "Unconfirmed" : "Unavailable"); }
    }

    /// <summary>Calls only the fixed GitHub API with bounded JSON reads and no redirected or repeated writes.</summary>
    private static async Task<HttpResponseMessage> Send(HttpClient http, HttpMethod method, string url,
        McpSessionState.AccessToken grant, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant.Value);
        request.Headers.UserAgent.ParseAdd("DevPrism/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (method == HttpMethod.Get) request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        if (body is not null) request.Content = JsonContent.Create(body);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = new McpBoundedStream(await response.Content.ReadAsStreamAsync(ct), 512 * 1024);
        using var document = await JsonDocument.ParseAsync(stream, new() { MaxDepth = 32 }, ct);
        return document.RootElement.Clone();
    }

    private static JsonElement Member(JsonElement value, string name) => McpJson.Property(value, name, out var child) ? child : default;

    /// <summary>GitHub's GraphQL BigInt may be serialized as a decimal string; REST item IDs are numeric.</summary>
    private static long? Id(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var id) => id,
        JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) => id,
        _ => null,
    };

    private static bool HasGraphErrors(JsonElement value) => Member(value, "errors").ValueKind != JsonValueKind.Undefined;

    private static string GraphFailure(JsonElement value, string fallback = "Unavailable")
    {
        var errors = Member(value, "errors");
        if (errors.ValueKind != JsonValueKind.Array) return fallback;
        return McpJson.Text(errors.EnumerateArray().FirstOrDefault(), "type") switch
        {
            "FORBIDDEN" or "INSUFFICIENT_SCOPES" => "AccessDenied",
            "RATE_LIMITED" => "RateLimited",
            "NOT_FOUND" => "ItemUnavailable",
            _ => fallback,
        };
    }

    private static string ReadFailure(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "WriteAccessRequired",
        HttpStatusCode.Forbidden => "AccessDenied",
        HttpStatusCode.TooManyRequests => "RateLimited",
        HttpStatusCode.NotFound => "ItemUnavailable",
        _ => "Unavailable",
    };
}
