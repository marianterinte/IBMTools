// Spec: ADR-33 and INV-04. Fixed, loopback Penpot MCP adapter; model output is validated data, never script.
namespace DevPrism.Api.Mcp;

using System.Text.Json;
using DevPrism.Api.Projects;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using static DevPrism.Api.Ai.OpenCodeModelProbe;

internal static partial class PenpotCanvas
{
    private static readonly Uri Endpoint = new("http://localhost:4401/mcp");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Resolves a canonical local editor destination from a verified or previously approved link.</summary>
    internal static bool TryTarget(string? url, out Target? target)
    {
        target = null;
        if (!SourceSelection.TryParse(SourceSelection.Penpot, url, out var source)
            || !SourceSelection.TryPenpotLink(source.SourceUrl, out var file, out var page, out var team)
            || page is not Guid pageId || team is not Guid teamId) return false;
        target = new(file, pageId, teamId, PageUrl(file, pageId, teamId));
        return true;
    }

    /// <summary>Discovers the sole connected workspace without making a canvas edit.</summary>
    internal static async Task<Destination> Discover(PenpotLocalSession penpot, CancellationToken ct)
    {
        var (status, text) = await Call(DescribeProgram, TimeSpan.FromSeconds(10), ct);
        if (text is null) return new(status);
        try
        {
            var workspace = JsonSerializer.Deserialize<Workspace>(text, Json);
            if (workspace?.Status == "EditorRequired") return new(workspace.Status);
            if (workspace is not { Status: "Ready", File: { } file, Page: { } page }
                || file == Guid.Empty || page == Guid.Empty) return new("UnverifiedResponse");

            // Older plugin runtimes may not supply team metadata. Resolve it by file ID via the existing read-only PAT.
            var team = workspace.Team;
            if (team is null || team == Guid.Empty)
            {
                var token = penpot.Token;
                if (token is null) return new("ConnectPenpotAccount");
                team = await PenpotLocal.ReadFileTeam(file, token, ct);
                if (team is null || token != penpot.Token) return new("TeamUnverified");
            }

            var url = PageUrl(file, page, team.Value);
            return new("Ready", url, Label(workspace.FileName, "Penpot file"), Label(workspace.PageName, "Connected page"));
        }
        catch (JsonException) { return new("UnverifiedResponse"); }
    }

    private static string PageUrl(Guid file, Guid page, Guid team) =>
        $"{SourceSelection.PenpotOrigin}/?screen=workspace&file-id={file:D}&page-id={page:D}&team-id={team:D}";

    private static string Label(string? value, string fallback) => value is { Length: > 0 and <= 250 } && !value.Any(char.IsControl)
        ? value : fallback;

    /// <summary>Checks the exact approved file and page inside the tool call before touching the canvas.</summary>
    internal static async Task<Observation> Observe(Target target, Guid operation, Guid? frameId, CanvasLayout? create,
        CancellationToken ct, string? title = null)
    {
        var args = JsonSerializer.Serialize(new { target.File, target.Page, target.Team, operation, frameId, layout = create, title }, Json);
        var (status, text) = await Call("const input = " + args + ";\n" + CanvasProgram,
            create is null ? TimeSpan.FromSeconds(20) : TimeSpan.FromSeconds(120), ct);
        if (text is null) return new(status);
        try
        {
            var observed = JsonSerializer.Deserialize<Observation>(text, Json);
            if (observed?.Status is "DifferentTarget" or "FrameMissing" or "FrameIncomplete" or "UnsupportedLayout") return new(observed.Status);
            if (observed is not { Status: "Confirmed", FrameId: { } confirmed, Layout: { } layout } || confirmed == Guid.Empty
                || (frameId is Guid expected && expected != confirmed) || !ValidCanvas(layout)) return new("UnverifiedResponse");
            return observed;
        }
        catch (JsonException) { return new("UnverifiedResponse"); }
    }

    /// <summary>Leaves session selection to Penpot's sole-session rule, including at dispatch time.</summary>
    private static async Task<(string Status, string? Text)> Call(string code, TimeSpan timeout, CancellationToken ct, int maxResultChars = 30_000)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        using var http = new HttpClient(new McpEndpointHandler(Endpoint)) { Timeout = Timeout.InfiniteTimeSpan };
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = Endpoint, TransportMode = HttpTransportMode.StreamableHttp, EnableStandaloneGetStream = false, MaxReconnectionAttempts = 0,
        }, http);
        try
        {
            await using var client = await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = "2025-11-25" }, cancellationToken: deadline.Token);
            var tools = await client.ListToolsAsync(cancellationToken: deadline.Token);
            if (tools.All(tool => tool.Name != "execute_code")) return ("UnsupportedTools", null);
            var result = await client.CallToolAsync("execute_code", new Dictionary<string, object?>
            {
                ["code"] = code,
            }, cancellationToken: deadline.Token);
            if (result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text is not { Length: > 0 } text || text.Length > maxResultChars)
                return ("PluginRejected", null);
            // The official adapter returns plugin failures as text blocks, even on HTTP 200.
            if (result.IsError == true || text.StartsWith("Tool execution failed:", StringComparison.Ordinal))
            {
                if (text.Contains("No Penpot sessions are connected", StringComparison.Ordinal)) return ("PluginNotConnected", null);
                if (text.Contains("Multiple Penpot sessions are connected", StringComparison.Ordinal)) return ("MultipleSessions", null);
                return ("PluginRejected", null);
            }
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            // The official plugin wraps the return value together with its console log.
            // Only consume the structured result; do not expose or persist the log.
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var value))
                return value.ValueKind == JsonValueKind.Object ? ("Ready", value.GetRawText()) : ("UnverifiedResponse", null);
            return ("Ready", text);
        }
        catch (JsonException) { return ("UnverifiedResponse", null); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is (HttpRequestException or IOException or McpException or OperationCanceledException or InvalidOperationException))
        { return ("McpUnavailable", null); }
    }

    private const string DescribeProgram = """
        const file = penpot.currentFile;
        const page = penpot.currentPage;
        if (!file || !page) return {status: 'EditorRequired'};
        const workspace = typeof penpotMgmt === 'undefined' ? null : penpotMgmt?.workspace;
        return {status: 'Ready', file: file.id, page: page.id, team: workspace?.fileId === file.id ? workspace.teamId : null,
          fileName: file.name, pageName: page.name};
        """;

    // All execution is authored here. The JSON prefix is encoded by System.Text.Json, including untrusted text.
    private const string CanvasProgram = """
        const page = penpot.currentPage;
        if (penpot.currentFile?.id !== input.file || page?.id !== input.page) return {status: 'DifferentTarget'};
        const workspace = typeof penpotMgmt === 'undefined' ? null : penpotMgmt?.workspace;
        if (workspace?.teamId && workspace.teamId !== input.team) return {status: 'DifferentTarget'};
        const marker = 'prism-design-' + input.operation;
        const matches = input.frameId ? [] : page.findShapes({type: 'board'}).filter(s => s.getPluginData('prism-operation') === input.operation);
        if (matches.length > 1) return {status: 'FrameIncomplete'};
        let board = input.frameId ? page.getShapeById(input.frameId) : matches[0];
        if (board && (board.type !== 'board' || board.getPluginData('prism-operation') !== input.operation)) return {status: 'FrameIncomplete'};
        if (!board && input.layout) {
          const edge = page.root.children.reduce((right, shape) => Math.max(right, shape.x + shape.width), 0);
          board = penpot.createBoard();
          board.name = input.title || marker;
          board.setPluginData('prism-operation', input.operation);
          board.resize(input.layout.width, input.layout.height);
          board.x = edge + 80;
          board.y = 80;
          board.fills = [{fillColor: input.layout.background, fillOpacity: 1}];
          for (const layer of input.layout.layers) {
            const shape = layer.kind === 'text' ? penpot.createText(layer.text) : penpot.createRectangle();
            if (!shape) throw new Error('Could not create layer');
            board.appendChild(shape);
            shape.name = layer.kind === 'text' ? layer.text.slice(0, 60) : 'Panel';
            if (layer.kind === 'text') { shape.growType = 'fixed'; shape.fontSize = String(layer.fontSize); }
            else shape.borderRadius = layer.radius ?? 0;
            shape.resize(layer.width, layer.height);
            shape.parentX = layer.x;
            shape.parentY = layer.y;
            shape.fills = [{fillColor: layer.color, fillOpacity: 1}];
          }
          board.setPluginData('prism-complete', 'true');
          return {status: 'Confirmed', frameId: board.id, layout: input.layout};
        }
        if (!board) return {status: 'FrameMissing'};
        if (board.getPluginData('prism-complete') !== 'true') return {status: 'FrameIncomplete'};
        const hex = shape => shape.fills?.length === 1 && (shape.fills[0].fillOpacity ?? 1) === 1
          ? shape.fills[0].fillColor : null;
        if (board.children.length > 28 || !hex(board) || board.children.some(s => !hex(s) || (s.type !== 'text' && s.type !== 'rectangle') || (s.type === 'text' && !Number(s.fontSize)))) return {status: 'UnsupportedLayout'};
        const layers = board.children.map(s => ({
          kind: s.type === 'text' ? 'text' : 'rect', x: Math.round(s.parentX), y: Math.round(s.parentY),
          width: Math.round(s.width), height: Math.round(s.height), color: hex(s),
          ...(s.type === 'text' ? {text: s.characters, fontSize: Math.round(Number(s.fontSize))} : {radius: Math.round(s.borderRadius)})
        }));
        const revision = penpot.currentFile.revn;
        return {status: 'Confirmed', frameId: board.id, revision: Number.isSafeInteger(revision) && revision >= 0 ? revision : null,
          layout: {width: Math.round(board.width), height: Math.round(board.height), background: hex(board), layers}};
        """;

    internal sealed record Target(Guid File, Guid Page, Guid Team, string Url)
    {
        internal string FrameUrl(Guid id) => Url + $"&board-id={id:D}";
    }
    internal sealed record Observation(string Status, Guid? FrameId = null, CanvasLayout? Layout = null, long? Revision = null);
    internal sealed record Destination(string Status, string? Url = null, string? FileName = null, string? PageName = null);
    private sealed record Workspace(string Status, Guid? File, Guid? Page, Guid? Team, string? FileName, string? PageName);
}
