// ADR-36, INV-09. Read-only Grafana MCP verification with a fixed workstation endpoint.
namespace DevPrism.Api.Mcp;

using System.Net;
using System.Globalization;
using System.Text.Json;
using DevPrism.Api.Projects;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>Checks a token by searching Grafana dashboards through the official local MCP server.</summary>
internal static class GrafanaLocal
{
    private static readonly Uri Endpoint = new("http://127.0.0.1:8000/mcp");

    /// <summary>Accepts a single Grafana service account credential suitable for the fixed MCP request header.</summary>
    internal static bool ValidToken(string? token) => token is { Length: >= 16 and <= 512 }
        && token.StartsWith("glsa_", StringComparison.Ordinal)
        && token.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

    /// <summary>Reports a validated read, including an empty list, without exposing dashboard data or upstream error text.</summary>
    internal static Task<string> Check(string token, CancellationToken ct) => Call(token, "search_dashboards",
        new() { ["limit"] = 1, ["page"] = 1 }, root => root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("dashboards", out var dashboards) && dashboards.ValueKind == JsonValueKind.Array ? "Connected" : "UnverifiedResponse", ct);

    /// <summary>Reads a bounded time window for the fixed project selector and verifies its synthetic records.</summary>
    internal static async Task<LogObservation> ReadDemoLogs(Guid project, string token, DateTimeOffset now, int minutes, int limit,
        bool errorsOnly, CancellationToken ct)
    {
        var end = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() + 1);
        var start = end.AddMinutes(-minutes);
        var uid = MonitoringDemo.Uid(project);
        var expression = MonitoringDemo.Selector(project, errorsOnly);
        var rows = new List<DemoLog>();
        var status = await Call(token, "query_loki_logs", new()
        {
            ["datasourceUid"] = uid, ["logql"] = expression, ["format"] = "loki", ["limit"] = limit, ["direction"] = "backward",
            ["startRfc3339"] = start.ToString("O", CultureInfo.InvariantCulture), ["endRfc3339"] = end.ToString("O", CultureInfo.InvariantCulture),
        }, root => ReadResult(root, project, start, end, limit, errorsOnly, rows), ct);
        var panes = JsonSerializer.Serialize(new Dictionary<string, object> { ["logs"] = new
        {
            datasource = uid, queries = new[] { new { refId = "A", datasource = new { uid, type = "loki" }, expr = expression, queryType = "range", maxLines = limit } },
            range = new { from = start.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), to = end.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) },
        } });
        return new(status, expression, $"{MonitoringDemo.Grafana}/explore?schemaVersion=1&orgId=1&panes={Uri.EscapeDataString(panes)}",
            start, end, status == "Read" ? rows.OrderByDescending(row => row.Timestamp).DistinctBy(row => row.Id).ToArray() : [],
            limit, status == "Read" && rows.Count == limit);
    }

    private static string ReadResult(JsonElement root, Guid project, DateTimeOffset start, DateTimeOffset end, int limit,
        bool errorsOnly, List<DemoLog> rows)
    {
        if (root.ValueKind != JsonValueKind.Object || McpJson.Text(root, "status") != "success"
            || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object || McpJson.Text(data, "resultType") != "streams"
            || !data.TryGetProperty("result", out var streams) || streams.ValueKind != JsonValueKind.Array) return "UnverifiedResponse";
        foreach (var stream in streams.EnumerateArray())
        {
            if (stream.ValueKind != JsonValueKind.Object || !stream.TryGetProperty("stream", out var labels)
                || McpJson.Text(labels, "project") != project.ToString("N") || McpJson.Text(labels, "app") != "dishrating"
                || MonitoringDemoEvent.For(McpJson.Text(labels, "level")) is not { } definition || (errorsOnly && definition.Level != "error")
                || !stream.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array) return "UnverifiedResponse";
            foreach (var entry in values.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 2 || entry[0].ValueKind != JsonValueKind.String || entry[1].ValueKind != JsonValueKind.String
                    || !long.TryParse(entry[0].GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var nanos)) return "UnverifiedResponse";
                var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(nanos / 1_000_000);
                var line = entry[1].GetString()!;
                if (rows.Count == limit || timestamp < start || timestamp > end || !definition.TryReadId(line, out var id)) return "UnverifiedResponse";
                rows.Add(new(id, timestamp, definition.Level, definition.Message, definition.Level == "error" ? definition.Kind : null,
                    definition.HttpStatus, definition.Path, line, new() { ["project"] = project.ToString("N"), ["app"] = "dishrating", ["level"] = definition.Level }));
            }
        }
        return rows.Count == 0 ? "Empty" : "Read";
    }

    /// <summary>Calls an application-selected read tool without accepting a URL or a tool from the browser or model.</summary>
    private static async Task<string> Call(string token, string tool, Dictionary<string, object?> args, Func<JsonElement, string> parse, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var handler = new McpEndpointHandler(Endpoint);
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Add("X-Grafana-Service-Account-Token", token);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = Endpoint, TransportMode = HttpTransportMode.StreamableHttp,
            EnableStandaloneGetStream = false, MaxReconnectionAttempts = 0,
        }, http);
        try
        {
            await using var client = await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = "2025-11-25" }, cancellationToken: deadline.Token);
            var tools = await client.ListToolsAsync(cancellationToken: deadline.Token);
            if (tools.All(entry => entry.Name != tool)) return "ToolUnavailable";

            var result = await client.CallToolAsync(tool, args, cancellationToken: deadline.Token);
            if (result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text is not { Length: > 0 and <= 16_384 } text)
                return "UnverifiedResponse";
            if (result.IsError == true)
                return text.Contains("[401]", StringComparison.Ordinal) ? "TokenRejected"
                    : text.Contains("[403]", StringComparison.Ordinal) ? "AccessDenied"
                    : text.Contains("[429]", StringComparison.Ordinal) ? "RateLimited" : "ReadFailed";
            using var parsed = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 24 });
            return parse(parsed.RootElement);
        }
        catch (JsonException) { return "UnverifiedResponse"; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return "TimedOut"; }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or IOException or McpException or InvalidOperationException))
        {
            return handler.Failure switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "McpAccessDenied",
                HttpStatusCode.TooManyRequests => "RateLimited",
                _ => "Unavailable",
            };
        }
    }

    internal sealed record DemoLog(Guid Id, DateTimeOffset Timestamp, string Level, string Message, string? ExceptionType, int HttpStatus, string Path,
        string Line, Dictionary<string, string> Labels);
    internal sealed record LogObservation(string Status, string Query, string ExploreUrl, DateTimeOffset From, DateTimeOffset To, DemoLog[] Errors,
        int Limit, bool LimitReached);
}
