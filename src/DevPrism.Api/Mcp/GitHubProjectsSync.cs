namespace DevPrism.Api.Mcp;

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DevPrism.Api.Projects;
using ModelContextProtocol.Client;

internal static partial class GitHubProjectsRemote
{
    private static readonly Uri WriteEndpoint = new("https://api.githubcopilot.com/mcp/x/projects");
    private const string WriteTool = "projects_write";

    internal sealed record SyncResult(string Outcome, Card? Card = null);

    internal static async Task<SyncResult> SyncCard(GitHubProjectRef project, McpSessionState.AccessToken grant,
        string column, string? linkedItem, Func<CancellationToken, Task<DotNetIssue>> resolveIssue,
        Func<CancellationToken, Task<bool>> stillAuthorized, CancellationToken ct)
    {
        if (!grant.CanWriteProjects) return new("BoardAuthorization");
        using var handler = new McpEndpointHandler(WriteEndpoint);
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", grant.Value);
        return await SyncWithClient(http, WriteEndpoint, () => handler.Failure, project, column, linkedItem,
            resolveIssue, stillAuthorized, ct);
    }

    internal sealed record DotNetIssue(string Outcome, string? Url = null);

    internal static async Task<SyncResult> SyncWithClient(HttpClient http, Uri endpoint, Func<HttpStatusCode?> failure,
        GitHubProjectRef project, string column, string? linkedItem, Func<CancellationToken, Task<DotNetIssue>> resolveIssue,
        Func<CancellationToken, Task<bool>> stillAuthorized, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(70));
        var token = deadline.Token;
        try
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint, TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false, MaxReconnectionAttempts = 0, OwnsSession = false,
            }, http);
            await using var client = await McpClient.CreateAsync(transport, new() { ProtocolVersion = "2025-11-25" }, cancellationToken: token);
            var tools = (await client.ListToolsAsync(cancellationToken: token)).ToDictionary(tool => tool.Name, tool => tool.JsonSchema);
            if (!tools.TryGetValue(GetTool, out var get) || !tools.TryGetValue(ListTool, out var list)
                || !tools.TryGetValue(WriteTool, out var write)) return new("BoardWriteUnavailable");
            var header = await Call(client, GetTool, get, Args(project, "get_project"), "project", token);
            if (Num(header, "number") != project.Number || Text(header, "title", 256) is null
                || McpJson.Property(header, "closed", out var closed) && closed.ValueKind == JsonValueKind.True
                || McpJson.Property(header, "owner", out var owner) && owner.ValueKind == JsonValueKind.Object
                    && !string.Equals(McpJson.Text(owner, "login"), project.Owner, StringComparison.OrdinalIgnoreCase)) return new("BoardNotAccessible");
            var field = await FindStatusField(client, list, project, token);
            if (field is null || field.Options.Values.Count(name => string.Equals(name, column, StringComparison.OrdinalIgnoreCase)) != 1)
                return new("StatusUnavailable");
            var target = field.Options.Values.Single(name => string.Equals(name, column, StringComparison.OrdinalIgnoreCase));
            var update = Args(project, "update_project_item");
            update["item_id"] = 0L;
            update["updated_field"] = new { name = "Status", value = target };
            VerifyArgs(write, update);

            long id;
            string? expectedIssue = null;
            if (linkedItem is not null)
            {
                if (!long.TryParse(linkedItem, NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0) return new("ItemUnavailable");
            }
            else
            {
                var add = Args(project, "add_project_item");
                add["item_type"] = "issue";
                add["item_owner"] = "";
                add["item_repo"] = "";
                add["issue_number"] = 0;
                VerifyArgs(write, add);
                if (!await stillAuthorized(token)) return new("TargetChanged");
                var issue = await resolveIssue(token);
                if (issue.Url is not { } url) return new(issue.Outcome);
                if (!TryIssue(url, out var repo, out var number)) return new("IssueUnavailable");
                expectedIssue = url;
                var parts = repo.Split('/');
                add["item_owner"] = parts[0];
                add["item_repo"] = parts[1];
                add["issue_number"] = number;
                if (!await stillAuthorized(token)) return new("TargetChanged");
                // GitHub returns the existing project item when the same issue is added again.
                var result = await Call(client, WriteTool, write, add, "added", token);
                if (Num(result, "item_id") is long itemId) id = itemId;
                else if (!long.TryParse(McpJson.Text(result, "full_database_id"), NumberStyles.None, CultureInfo.InvariantCulture, out id))
                    return new("BoardUnconfirmed");
                if (id <= 0) return new("BoardUnconfirmed");
            }

            var itemArgs = Args(project, "get_project_item");
            itemArgs["item_id"] = id;
            itemArgs["fields"] = new[] { field.Id.ToString(CultureInfo.InvariantCulture) };
            async Task<Card?> ReadCard()
            {
                var item = await Call(client, GetTool, get, itemArgs, "item", token);
                if (Num(item, "id") != id || Text(item, "archived_at", 64) is not null
                    || !McpJson.Property(item, "content", out var content) || Text(content, "title", 350) is not { } title) return null;
                var url = ItemUrl(Text(content, "html_url", 2048));
                if (expectedIssue is not null && !string.Equals(url, expectedIssue, StringComparison.OrdinalIgnoreCase)) return null;
                return new(id.ToString(CultureInfo.InvariantCulture), title, ItemStatus(item, field), Text(item, "content_type", 32) ?? "Item", url, false);
            }

            var card = await ReadCard();
            if (card is null) return new("ItemUnavailable");
            if (card.Status == target) return new("Synced", card);
            if (!await stillAuthorized(token)) return new("TargetChanged");
            update["item_id"] = id;
            await Call(client, WriteTool, write, update, "item", token);
            var confirmed = await ReadCard();
            return confirmed?.Status == target ? new("Synced", confirmed) : new("BoardUnconfirmed");
        }
        catch (ReadRejectedError error) { return new(error.Status == "ReadRejected" ? "BoardUnconfirmed" : error.Status); }
        catch (NotSupportedException) { return new("BoardWriteUnavailable"); }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or IOException or JsonException
            or ModelContextProtocol.McpException or OperationCanceledException))
        {
            return new(failure() switch
            {
                HttpStatusCode.Unauthorized => "BoardAuthorization",
                HttpStatusCode.Forbidden => "AccessDenied",
                HttpStatusCode.TooManyRequests => "RateLimited",
                _ => "BoardUnconfirmed",
            });
        }
    }

    internal static bool TryIssue(string? url, out string repository, out int number)
    {
        repository = "";
        number = 0;
        if (ItemUrl(url) != url || url is null
            || url.Split('/') is not ["https:", "", "github.com", var owner, var repo, "issues", var id]
            || GitHubRepoRef.Parse($"{owner}/{repo}") is not { } parsed
            || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number <= 0) return false;
        repository = parsed;
        return true;
    }
}
