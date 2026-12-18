// Spec: ADR-40. Creates one reviewed frame using fixed Plugin API code and the official Remote MCP endpoint.
namespace DevPrism.Api.Mcp;

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Ai;
using DevPrism.Api.Projects;
using Microsoft.AspNetCore.WebUtilities;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

internal static partial class FigmaCanvas
{
    private static readonly Uri Endpoint = new(McpProfile.FigmaEndpoint);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string? FileKey(string? url) => SourceSelection.TryParse(SourceSelection.Figma, url, out var source)
        && new Uri(source.SourceUrl).AbsolutePath.Split('/')[2] is { Length: >= 22 } key ? key : null;

    internal static bool ValidNode(string? node) => node is { Length: <= 25 } && NodeId().IsMatch(node);

    internal static string? LinkedNode(string url) => SourceSelection.TryParse(SourceSelection.Figma, url, out var source)
        && QueryHelpers.ParseQuery(new Uri(source.SourceUrl).Query)["node-id"].ToString() is { Length: > 0 } node
        ? node.Replace('-', ':') : null;

    /// <summary>Checks the first page of the selected file or applies the reviewed layout to that exact page.</summary>
    internal static async Task<Observation> Observe(string fileKey, string? pageId, Guid operation, OpenCodeModelProbe.CanvasLayout? layout,
        McpSessionState.AccessToken token, CancellationToken ct, string? selectedNode = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(layout is null ? 25 : 75));
        using var handler = new McpEndpointHandler(Endpoint);
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = Endpoint, TransportMode = HttpTransportMode.StreamableHttp,
            EnableStandaloneGetStream = false, MaxReconnectionAttempts = 0 }, http);
        try
        {
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: deadline.Token);
            var tools = await client.ListToolsAsync(cancellationToken: deadline.Token);
            if (!tools.Any(tool => tool.Name == "use_figma")) return new("WriteToolUnavailable");
            var args = new Dictionary<string, object?> { ["fileKey"] = fileKey, ["description"] = "Review a Prism feature frame" };
            if (tools.Any(tool => tool.Name == "create_session"))
            {
                var session = await client.CallToolAsync("create_session", args, cancellationToken: deadline.Token);
                var sessionId = Payload(session, value => McpJson.Text(value, "sessionId") ?? McpJson.Text(value, "session_id"));
                if (!Guid.TryParseExact(sessionId, "D", out _)) return new("SessionUnverified");
                args["sessionId"] = sessionId;
            }
            args["description"] = layout is null ? "Inspect the selected page or find the previously requested frame" : "Create one editable frame from the approved Prism layout";
            args["code"] = "const input = " + JsonSerializer.Serialize(new { pageId, selectedNode, operation, layout }, Json) + ";\n" + Program;
            var result = await client.CallToolAsync("use_figma", args, cancellationToken: deadline.Token);
            if (result.IsError == true)
            {
                // Tool-level denial can arrive inside an HTTP 200 response.
                var denied = result.Content.OfType<TextContentBlock>().Take(4).Any(block =>
                    block.Text.Contains("permission", StringComparison.OrdinalIgnoreCase) || block.Text.Contains("access denied", StringComparison.OrdinalIgnoreCase));
                return new(denied ? "AccessDenied" : "CanvasUnconfirmed");
            }
            var observed = Payload(result, value => value.Deserialize<Observation>(Json));
            if (observed is { Status: "Ready" or "FrameMissing" or "Confirmed" } && ValidNode(observed.PageId)
                && (pageId is null || observed.PageId == pageId) && (observed.Status != "Confirmed" || ValidNode(observed.FrameId)))
                return observed with { PageName = observed.PageName is { Length: > 0 and <= 180 } name && !name.Any(char.IsControl)
                    && !OpenCodeModelProbe.Sensitive(name, token.Value) ? name : "Figma page" };
            return new(observed?.Status == "DifferentTarget" ? "DifferentTarget" : "CanvasUnconfirmed");
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or IOException or McpException
            or OperationCanceledException or InvalidOperationException or JsonException))
        {
            return new(handler.Failure switch
            {
                HttpStatusCode.Unauthorized => "SignInRequired", HttpStatusCode.Forbidden => "AccessDenied",
                HttpStatusCode.TooManyRequests => "RateLimited", _ => "CanvasUnconfirmed",
            }, RetryAfterSeconds: handler.RetryAfterSeconds);
        }
    }

    /// <summary>Accepts structured results and small JSON text envelopes, never provider-authored code or links.</summary>
    private static T? Payload<T>(CallToolResult result, Func<JsonElement, T?> read) where T : class
    {
        if (result.IsError == true) return null;
        if (result.StructuredContent is { } structured && Read(structured) is { } direct) return direct;
        foreach (var block in result.Content.OfType<TextContentBlock>().Take(4))
        {
            if (block.Text.Length > 24_000) continue;
            try
            {
                using var payload = JsonDocument.Parse(block.Text);
                if (Read(payload.RootElement) is { } parsed) return parsed;
            }
            catch (JsonException) { }
        }
        return null;

        T? Read(JsonElement value)
        {
            if (McpJson.Property(value, "result", out var inner)) value = inner;
            return value.ValueKind == JsonValueKind.Object ? read(value) : null;
        }
    }

    private const string Program = """
        let page = input.pageId ? await figma.getNodeByIdAsync(input.pageId) : figma.root.children[0];
        if (input.selectedNode) {
          page = await figma.getNodeByIdAsync(input.selectedNode);
          while (page && page.type !== 'PAGE' && page.type !== 'DOCUMENT') page = page.parent;
        }
        if (!page || page.type !== 'PAGE') return {status: 'DifferentTarget'};
        await figma.setCurrentPageAsync(page);
        const result = {pageId: page.id, pageName: page.name};
        if (input.operation === '00000000-0000-0000-0000-000000000000') return {...result, status: 'Ready'};
        const marker = '[Prism ' + input.operation + ']';
        const named = page.children.filter(node => node.type === 'FRAME' && node.name.endsWith(marker));
        if (named.length === 1 && named[0].name === 'Prism design ' + marker)
          return {...result, status: 'Confirmed', frameId: named[0].id};
        if (named.length) return {...result, status: 'CanvasUnconfirmed'};
        if (!input.layout) return {...result, status: 'FrameMissing'};
        const font = (await figma.listAvailableFontsAsync()).find(item => item.fontName.family === 'Inter' && item.fontName.style === 'Regular');
        if (!font) return {...result, status: 'CanvasUnconfirmed'};
        await figma.loadFontAsync(font.fontName);
        const fill = hex => ({type: 'SOLID', color: {r: parseInt(hex.slice(1,3),16)/255,
          g: parseInt(hex.slice(3,5),16)/255, b: parseInt(hex.slice(5,7),16)/255}});
        const right = page.children.reduce((edge, node) => Math.max(edge, node.x + node.width), 0);
        const frame = figma.createFrame();
        frame.name = 'Prism design (incomplete) ' + marker;
        frame.resize(input.layout.width, input.layout.height);
        frame.x = right + 80;
        frame.y = 80;
        frame.fills = [fill(input.layout.background)];
        const ids = [frame.id];
        for (const layer of input.layout.layers) {
          const node = layer.kind === 'text' ? figma.createText() : figma.createRectangle();
          if (node.type === 'TEXT') {
            node.fontName = font.fontName;
            node.fontSize = layer.fontSize;
            node.characters = layer.text;
            node.textAutoResize = 'NONE';
          } else node.cornerRadius = layer.radius ?? 0;
          frame.appendChild(node);
          node.resize(layer.width, layer.height);
          node.x = layer.x;
          node.y = layer.y;
          node.fills = [fill(layer.color)];
          ids.push(node.id);
        }
        frame.name = 'Prism design ' + marker;
        return {...result, status: 'Confirmed', frameId: frame.id, createdNodeIds: ids};
        """;

    [GeneratedRegex(@"\A[0-9]{1,12}:[0-9]{1,12}\z", RegexOptions.NonBacktracking)]
    private static partial Regex NodeId();

    internal sealed record Observation(string Status, string? PageId = null, string? PageName = null, string? FrameId = null,
        long? RetryAfterSeconds = null);
}
