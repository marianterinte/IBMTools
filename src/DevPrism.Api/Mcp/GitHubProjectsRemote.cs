namespace DevPrism.Api.Mcp;

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DevPrism.Api.Projects;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>Reads a single selected project using only the official GitHub Projects read tools.</summary>
internal static partial class GitHubProjectsRemote
{
    private static readonly Uri Endpoint = new("https://api.githubcopilot.com/mcp/x/projects/readonly");
    private const string GetTool = "projects_get";
    private const string ListTool = "projects_list";
    private const int PageSize = 50;
    private const int MaxPages = 4;

    internal static async Task<Observation> Read(McpSessionState.AccessToken token, GitHubProjectRef? project,
        ILogger logger, CancellationToken ct)
    {
        using var handler = new McpEndpointHandler(Endpoint);
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        return await ReadWithClient(http, Endpoint, () => handler.Failure, project, logger, ct);
    }

    internal static async Task<Observation> ReadWithClient(HttpClient http, Uri endpoint, Func<HttpStatusCode?> failure,
        GitHubProjectRef? project, ILogger logger, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = endpoint, TransportMode = HttpTransportMode.StreamableHttp,
            EnableStandaloneGetStream = false, MaxReconnectionAttempts = 0, OwnsSession = false,
        }, http);
        // Start with the established initialize handshake, not the experimental stateless wire format.
        var options = new McpClientOptions { ProtocolVersion = "2025-11-25" };
        var phase = "Initialize";
        try
        {
            await using var client = await McpClient.CreateAsync(transport, options, cancellationToken: deadline.Token);
            phase = "DiscoverTools";
            // Use the aggregating overload: it also registers discovered schemas for MCP routing headers.
            var tools = await client.ListToolsAsync(cancellationToken: deadline.Token);
            var get = tools.FirstOrDefault(tool => tool.Name == GetTool)?.JsonSchema;
            var list = tools.FirstOrDefault(tool => tool.Name == ListTool)?.JsonSchema;
            if (get is null || list is null) return Failed("UnsupportedTools");
            if (project is null) return new("Connected");

            phase = "ReadProject";
            var header = await Call(client, GetTool, get.Value, Args(project, "get_project"), "project", deadline.Token);
            if (Num(header, "number") != project.Number || Text(header, "title", 256) is not { } title
                || (McpJson.Property(header, "owner", out var owner) && owner.ValueKind == JsonValueKind.Object
                    && !string.Equals(McpJson.Text(owner, "login"), project.Owner, StringComparison.OrdinalIgnoreCase)))
                return Failed("UnverifiedBoard");

            phase = "ReadFields";
            var statusField = await FindStatusField(client, list.Value, project, deadline.Token);
            phase = "ReadItems";
            var cards = new List<Card>();
            var seen = new HashSet<long>();
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string? after = null;
            for (var page = 0; page < MaxPages; page++)
            {
                var args = ListArgs(project, "list_project_items", after);
                if (statusField is not null) args["fields"] = new[] { statusField.Id.ToString(CultureInfo.InvariantCulture) };
                var data = await Call(client, ListTool, list.Value, args, "items", deadline.Token);
                foreach (var item in Array(data, "items").EnumerateArray())
                {
                    if (Num(item, "id") is not long id || id <= 0 || !seen.Add(id)) throw new JsonException();
                    if (Text(item, "archived_at", 64) is not null) continue;
                    McpJson.Property(item, "content", out var content);
                    var label = Text(content, "title", 350);
                    var status = ItemStatus(item, statusField);
                    cards.Add(new(id.ToString(CultureInfo.InvariantCulture), label ?? "Item details unavailable",
                        status, Text(item, "content_type", 32) ?? "Item", ItemUrl(Text(content, "html_url", 2048)), label is null,
                        NodeId: GitHubBoardStatus.ValidNodeId(McpJson.Text(item, "node_id"))));
                }
                after = Next(data);
                if (after is null) break;
                if (!cursors.Add(after)) throw new JsonException();
            }
            return new("Connected", new(title, project.Url, statusField?.Options.Values.ToArray() ?? [], cards, after is not null));
        }
        catch (ReadRejectedError error) { return Failed(error.Status, error); }
        catch (NotSupportedException error) { return Failed("UnsupportedTools", error); }
        catch (JsonException error) { return Failed("UnverifiedBoard", error); }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            return Failed((failure() ?? (error as HttpRequestException)?.StatusCode) switch
            {
                HttpStatusCode.Unauthorized => "SignInRequired",
                HttpStatusCode.Forbidden => "AccessDenied",
                HttpStatusCode.TooManyRequests => "RateLimited",
                _ when error is OperationCanceledException or TimeoutException => "ReadTimedOut",
                _ when error is McpProtocolException => "ProtocolError",
                _ when error is HttpRequestException or IOException => "Unavailable",
                _ => "ReadFailed",
            }, error);
        }

        Observation Failed(string status, Exception? error = null)
        {
            // Never log provider text, request details, exception messages, or credentials.
            logger.LogWarning("GitHub Projects {Phase}: {Outcome}; upstream HTTP {HttpStatus}; MCP code {McpCode}; error type {ErrorType}",
                phase, status, (int?)failure(), error is McpProtocolException protocol ? (int?)protocol.ErrorCode : null,
                error?.GetType().Name);
            return new(status, Phase: phase);
        }
    }

    private static async Task<Field?> FindStatusField(McpClient client, JsonElement schema, GitHubProjectRef project, CancellationToken ct)
    {
        string? after = null;
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 0; page < MaxPages; page++)
        {
            var data = await Call(client, ListTool, schema, ListArgs(project, "list_project_fields", after), "fields", ct);
            foreach (var field in Array(data, "fields").EnumerateArray())
            {
                if (!string.Equals(Text(field, "name", 128), "Status", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Text(field, "data_type", 32), "single_select", StringComparison.OrdinalIgnoreCase)
                    || Num(field, "id") is not long id || id <= 0) continue;
                var options = new Dictionary<string, string>(StringComparer.Ordinal);
                if (McpJson.Property(field, "options", out var entries) && entries.ValueKind == JsonValueKind.Array)
                {
                    foreach (var option in entries.EnumerateArray())
                    {
                        if (Text(option, "id", 128) is { } key && Label(option, "name", 128) is { } name)
                            options.TryAdd(key, name);
                    }
                }
                return new(id, options);
            }
            after = Next(data);
            if (after is null) return null;
            if (!cursors.Add(after)) throw new JsonException();
        }
        throw new JsonException();
    }

    private static string? ItemStatus(JsonElement item, Field? field)
    {
        if (field is null || !McpJson.Property(item, "fields", out var fields) || fields.ValueKind != JsonValueKind.Array) return null;
        foreach (var entry in fields.EnumerateArray())
        {
            if (Num(entry, "id") != field.Id || !McpJson.Property(entry, "value", out var value)) continue;
            if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 128 } text)
                return field.Options.GetValueOrDefault(text) ?? text;
            if (Text(value, "id", 128) is { } id && field.Options.TryGetValue(id, out var name)) return name;
            return Label(value, "name", 128);
        }
        return null;
    }

    private static string? ItemUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "github.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.AbsolutePath.Split('/') is ["", _, _, "issues" or "pull", var id] && int.TryParse(id, out var number) && number > 0
        ? GitHubProjectRef.Origin + uri.AbsolutePath : null;

    private static Dictionary<string, object?> Args(GitHubProjectRef project, string method) => new()
    {
        ["method"] = method, ["owner"] = project.Owner, ["owner_type"] = project.OwnerType, ["project_number"] = project.Number,
    };

    private static Dictionary<string, object?> ListArgs(GitHubProjectRef project, string method, string? after)
    {
        var args = Args(project, method);
        args["perPage"] = PageSize;
        if (after is not null) args["after"] = after;
        return args;
    }

    private static async Task<JsonElement> Call(McpClient client, string tool, JsonElement schema,
        Dictionary<string, object?> args, string resultKey, CancellationToken ct)
    {
        VerifyArgs(schema, args);
        var method = (string)args["method"]!;
        var result = await client.CallToolAsync(tool, args, cancellationToken: ct);
        if (result.IsError == true) throw new ReadRejectedError(ClassifyRejection(result));
        if (result.StructuredContent is JsonElement { ValueKind: JsonValueKind.Object } structured)
            return Unwrap(structured, method, resultKey);
        var text = result.Content.OfType<TextContentBlock>().Take(2).ToArray();
        if (text is not [var block] || string.IsNullOrWhiteSpace(block.Text)) throw new JsonException();
        using var payload = JsonDocument.Parse(block.Text, new JsonDocumentOptions { MaxDepth = 32 });
        return Unwrap(payload.RootElement, method, resultKey).Clone();
    }

    private static void VerifyArgs(JsonElement schema, Dictionary<string, object?> args)
    {
        var method = (string)args["method"]!;
        if (!McpJson.Property(schema, "properties", out var properties)
            || args.Any(arg => !McpJson.Property(properties, arg.Key, out _))
            || (McpJson.Property(properties, "method", out var methodSchema) && McpJson.Property(methodSchema, "enum", out var methods)
                && (methods.ValueKind != JsonValueKind.Array || !methods.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == method)))
            || (McpJson.Property(schema, "required", out var required) && (required.ValueKind != JsonValueKind.Array
                || required.EnumerateArray().Any(key => key.ValueKind != JsonValueKind.String || !args.ContainsKey(key.GetString()!)))))
            throw new NotSupportedException();
    }

    private static JsonElement Unwrap(JsonElement payload, string method, string key)
    {
        if (payload.ValueKind != JsonValueKind.Object) throw new JsonException();
        if (!McpJson.Property(payload, "method", out var tag)) return payload;
        if (tag.ValueKind != JsonValueKind.String || tag.GetString() != method
            || !McpJson.Property(payload, key, out var value) || value.ValueKind != JsonValueKind.Object) throw new JsonException();
        return value;
    }

    private static string ClassifyRejection(CallToolResult result)
    {
        // GitHub's legacy tool errors encode the status in text. Match only known phrases; do not return that text.
        foreach (var block in result.Content.OfType<TextContentBlock>().Take(2))
        {
            var text = block.Text;
            if (text.Contains("rate limit exceeded", StringComparison.OrdinalIgnoreCase)) return "RateLimited";
            if (text.Contains("403 Forbidden", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Resource not accessible", StringComparison.OrdinalIgnoreCase)) return "AccessDenied";
            if (text.Contains("404 Not Found", StringComparison.OrdinalIgnoreCase)) return "BoardNotAccessible";
        }
        return "ReadRejected";
    }

    private static JsonElement Array(JsonElement data, string key) => McpJson.Property(data, key, out var value)
        && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= PageSize ? value : throw new JsonException();

    private static string? Next(JsonElement data)
    {
        if (!McpJson.Property(data, "pageInfo", out var info) || info.ValueKind != JsonValueKind.Object) throw new JsonException();
        var cursor = McpJson.Text(info, "nextCursor");
        if (cursor is { Length: > 1024 }) throw new JsonException();
        if (string.IsNullOrWhiteSpace(cursor)) cursor = null;
        if (McpJson.Property(info, "hasNextPage", out var hasNext) && hasNext.ValueKind == JsonValueKind.True && cursor is null)
            throw new JsonException();
        return cursor;
    }

    private static long? Num(JsonElement data, string key) => McpJson.Property(data, key, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
    private static string? Text(JsonElement data, string key, int max) => McpJson.Text(data, key) is { } text
        && !string.IsNullOrWhiteSpace(text) ? text[..Math.Min(text.Length, max)] : null;
    private static string? Label(JsonElement data, string key, int max) => Text(data, key, max)
        ?? (McpJson.Property(data, key, out var value) ? Text(value, "raw", max) ?? Text(value, "text", max) : null);

    private sealed class ReadRejectedError(string status) : Exception
    {
        internal string Status { get; } = status;
    }
    private sealed record Field(long Id, Dictionary<string, string> Options);
    internal sealed record Observation(string Status, Board? Board = null, string? Phase = null);
    internal sealed record Board(string Title, string Url, IReadOnlyList<string> Statuses, IReadOnlyList<Card> Items, bool Truncated);
    internal sealed record Card(string Id, string Title, string? Status, string Kind, string? Url, bool DetailsUnavailable,
        string? LinkProof = null, Guid? LinkedFeatureId = null, string? NodeId = null);
}
