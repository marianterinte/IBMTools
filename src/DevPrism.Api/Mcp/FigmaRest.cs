// Spec: 06_CONNECTORS_AND_SYNC and 12_SECURITY_AND_OPERATIONS. Auxiliary read-only Figma REST preview.
namespace DevPrism.Api.Mcp;

using System.Net;
using System.Text.Json;
using DevPrism.Api.Projects;
using Microsoft.AspNetCore.WebUtilities;

/// <summary>Reads a single saved Figma node from the official REST host, returning a bounded projection.</summary>
internal sealed class FigmaRest : IDisposable
{
    private const int MaxResponseBytes = 1_048_576;
    private readonly HttpClient http;

    public FigmaRest() : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { }

    /// <summary>Accepts an alternate transport for verification using synthetic responses.</summary>
    internal FigmaRest(HttpMessageHandler handler) => http = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Uses the pinned file-nodes endpoint, with no whole-file fallback, automatic retry or asset download.</summary>
    internal async Task<Observation> Read(SourceSelection source, string token, TimeProvider clock, CancellationToken ct)
    {
        var original = new Uri(source.SourceUrl);
        var nodeId = QueryHelpers.ParseQuery(original.Query)["node-id"].ToString().Replace('-', ':');
        Observation Outcome(string status, long? retry = null) => new("Figma REST (PAT)", status, clock.GetUtcNow(), RetryAfterSeconds: retry);
        if (nodeId.Length == 0) return Outcome("FrameRequired");
        var fileKey = original.AbsolutePath.Split('/')[2];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.figma.com/v1/files/{Uri.EscapeDataString(fileKey)}/nodes?ids={Uri.EscapeDataString(nodeId)}&depth=2");
        request.Headers.Add("X-Figma-Token", token);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - clock.GetUtcNow();
                return Outcome("RateLimited", delay is { } wait ? (long)Math.Clamp(Math.Ceiling(wait.TotalSeconds), 0, TimeSpan.MaxValue.TotalSeconds) : null);
            }
            if (response.StatusCode != HttpStatusCode.OK) return Outcome(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "TokenOrAccessRejected",
                HttpStatusCode.NotFound => "SourceNotAccessible",
                _ => "Unavailable",
            });
            if (response.Content.Headers.ContentLength > MaxResponseBytes) return Outcome("ResponseTooLarge");
            await using var body = new McpBoundedStream(await response.Content.ReadAsStreamAsync(deadline.Token), MaxResponseBytes);
            using var json = await JsonDocument.ParseAsync(body, new JsonDocumentOptions { MaxDepth = 48 }, deadline.Token);
            var root = json.RootElement;
            if (!McpJson.Property(root, "nodes", out var nodes) || !McpJson.Property(nodes, nodeId, out var item))
                return Outcome("UnverifiedResponse");
            if (item.ValueKind == JsonValueKind.Null) return Outcome("SourceNotAccessible");
            if (!McpJson.Property(item, "document", out var node) || McpJson.Text(node, "id") != nodeId
                || SafeText(node, "name", 200, token) is not { } name || SafeText(node, "type", 50, token) is not { } type)
                return Outcome("UnverifiedResponse");

            var snippets = new List<string>();
            CollectText(node, 2, token, snippets);
            return Outcome("ReadSucceeded") with { Preview = new(nodeId, name, type,
                SafeText(root, "version", 100, token), snippets.ToArray()) };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Outcome("ReadTimedOut"); }
        catch (JsonException) { return Outcome("UnverifiedResponse"); }
        catch (IOException) { return Outcome("ReadIncomplete"); }
        catch (HttpRequestException) { return Outcome("Unavailable"); }
    }

    /// <summary>Collects short plain-text excerpts from the selected node and its immediate subtree.</summary>
    private static void CollectText(JsonElement node, int depth, string token, List<string> snippets)
    {
        if (McpJson.Text(node, "type") == "TEXT" && SafeText(node, "characters", 240, token) is { } text) snippets.Add(text);
        if (depth == 0 || !McpJson.Property(node, "children", out var children) || children.ValueKind != JsonValueKind.Array) return;
        foreach (var child in children.EnumerateArray())
        {
            if (snippets.Count >= 8) break;
            CollectText(child, depth - 1, token, snippets);
        }
    }

    /// <summary>Normalizes display text and suppresses any exact echo of the request credential.</summary>
    private static string? SafeText(JsonElement value, string key, int limit, string token)
    {
        if (McpJson.Text(value, key)?.Trim() is not { Length: > 0 } text || text.Contains(token, StringComparison.Ordinal)) return null;
        return string.Concat(text.Take(limit).Select(ch => char.IsControl(ch) ? ' ' : ch));
    }

    public void Dispose() => http.Dispose();

    /// <summary>Provenance and observation state for an explicit user-triggered REST read.</summary>
    internal sealed record Observation(string Route, string Status, DateTimeOffset ObservedAt, Frame? Preview = null, long? RetryAfterSeconds = null);
    /// <summary>Node identity, native file version when returned, and a limited preview rather than a complete design.</summary>
    internal sealed record Frame(string NodeId, string Name, string Type, string? Version, string[] Text);
}
