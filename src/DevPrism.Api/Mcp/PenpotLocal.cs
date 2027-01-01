// Fixed loopback Penpot RPC transport. No browser cookies, redirects, or AI forwarding.
namespace DevPrism.Api.Mcp;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DevPrism.Api.Projects;

internal static partial class PenpotLocal
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
    }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 128 * 1024 };
    private static readonly HttpClient CanvasHttp = new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
    }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    internal static bool ValidToken(string? token) => token is { Length: >= 16 and <= 4096 }
        && token.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');

    internal static async Task<Observation> Check(CancellationToken ct) => new(await CheckProfile(null, ct));

    /// <summary>Verifies the PAT independently of any design file and never accepts the anonymous profile.</summary>
    internal static async Task<string> CheckProfile(string? token, CancellationToken ct)
    {
        var (status, profile) = await Read("get-profile", new { }, token, ct);
        if (status != "Ready") return status;
        if (!Guid.TryParse(McpJson.Text(profile, "id"), out var id)) return "InvalidResponse";
        return token is null ? "Ready" : id == Guid.Empty ? "SignInRequired" : "Connected";
    }

    /// <summary>Reads team identity for a file when the MCP plugin cannot provide it.</summary>
    internal static async Task<Guid?> ReadFileTeam(Guid file, string token, CancellationToken ct)
    {
        var (status, team) = await Read("get-team", new { fileId = file }, token, ct);
        return status == "Ready" && Guid.TryParse(McpJson.Text(team, "id"), out var id) && id != Guid.Empty ? id : null;
    }

    internal static async Task<Observation> Inspect(Guid file, string token, CancellationToken ct)
    {
        var summary = Read("get-file-summary", new { id = file }, token, ct);
        var stats = Read("get-file-stats", new { id = file }, token, ct);
        await Task.WhenAll(summary, stats);
        var (summaryStatus, metadata) = await summary;
        if (summaryStatus != "Ready") return new(summaryStatus);
        var name = McpJson.Text(metadata, "name");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || name.Any(char.IsControl)) return new("InvalidResponse");
        var (statsStatus, counts) = await stats;
        if (statsStatus != "Ready") return new("Partial", new(name), statsStatus);
        if (!Guid.TryParse(McpJson.Text(counts, "fileId"), out var id) || id != file)
            return new("Partial", new(name), "InvalidResponse");
        var pages = Count(counts, "pageCount");
        var revision = Count(counts, "revn");
        var shapes = counts.TryGetProperty("shapeCounts", out var values) && values.ValueKind == JsonValueKind.Object
            ? Count(values, "total") : null;
        var components = Count(counts, "componentCount");
        var details = new FileDetails(name, pages, shapes, components, revision);
        return pages is not null && shapes is not null && components is not null && revision is not null
            ? new("Ready", details) : new("Partial", details, "InvalidResponse");
    }

    private static int? Count(JsonElement obj, string field) => obj.TryGetProperty(field, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0 ? count : null;

    private static async Task<(string Status, JsonElement Data)> Read(string command, object body, string? token, CancellationToken ct, bool array = false)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{SourceSelection.PenpotOrigin}/api/rpc/command/{command}")
            {
                Content = JsonContent.Create(body),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
            var canvas = command is "get-file" or "get-page" or "update-file";
            using var response = await (canvas ? CanvasHttp : Http).SendAsync(request, ct);
            if (response.StatusCode != HttpStatusCode.OK) return (response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "SignInRequired",
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound => "NotAccessible",
                HttpStatusCode.TooManyRequests => "RateLimited",
                _ => "Unavailable",
            }, default);
            if (response.Content.Headers.ContentType?.MediaType != "application/json") return ("InvalidResponse", default);
            using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct), new JsonDocumentOptions { MaxDepth = canvas ? 64 : 32 });
            return result.RootElement.ValueKind == (array ? JsonValueKind.Array : JsonValueKind.Object)
                ? ("Ready", result.RootElement.Clone()) : ("InvalidResponse", default);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return ("TimedOut", default); }
        catch (HttpRequestException) { return ("Unavailable", default); }
        catch (JsonException) { return ("InvalidResponse", default); }
    }

    internal sealed record Access(string? Token);
    internal sealed record Observation(string Status, FileDetails? File = null, string? DetailStatus = null);
    internal sealed record FileDetails(string Name, int? Pages = null, int? Shapes = null, int? Components = null, int? Revision = null);
}
