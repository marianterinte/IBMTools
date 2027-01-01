// Local Penpot 2.20 RPC adapter for editable frames without a connected editor.
namespace DevPrism.Api.Mcp;

using System.Text.Json;
using DevPrism.Api.Projects;
using static DevPrism.Api.Ai.OpenCodeModelProbe;

internal static partial class PenpotLocal
{
    internal sealed record DirectCanvas(string Status, PenpotCanvas.Target? Target = null, string? FileName = null,
        string? PageName = null, int Revision = 0, int Version = 0, string[]? Features = null, double Right = 0);

    internal static bool SupportsDirectCanvas(CanvasLayout layout) => layout.Layers.All(layer => layer.AssetId is null && layer.ColorToken is null);

    internal static async Task<DirectCanvas> ReadDirectCanvas(Guid project, Guid team, Guid file, Guid? page, string token, CancellationToken ct)
    {
        var (status, data) = await Read("get-file", new { id = file }, token, ct);
        if (status != "Ready") return new(status);
        if (McpJson.Text(data, "projectId") != project.ToString("D") || McpJson.Text(data, "teamId") != team.ToString("D")) return new("OutsideDesignSpace");
        if (!data.TryGetProperty("permissions", out var permissions) || !permissions.TryGetProperty("canEdit", out var edit)
            || edit.ValueKind != JsonValueKind.True) return new("PenpotEditRequired");
        if (Count(data, "revn") is not int revision || Count(data, "vern") is not int version
            || !data.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array) return new("InvalidResponse");
        var enabled = features.EnumerateArray().Where(feature => feature.ValueKind == JsonValueKind.String).Select(feature => feature.GetString()!).ToArray();
        object pageRequest = page is Guid selected ? new { fileId = file, pageId = selected, features = enabled } : new { fileId = file, features = enabled };
        var (pageStatus, designPage) = await Read("get-page", pageRequest, token, ct);
        if (pageStatus != "Ready") return new(pageStatus);
        if (!Guid.TryParse(McpJson.Text(designPage, "id"), out var pageId) || pageId == Guid.Empty || page is Guid expected && pageId != expected
            || !designPage.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Object) return new("InvalidResponse");
        var right = objects.EnumerateObject().Where(shape => shape.Name != Guid.Empty.ToString("D"))
            .Select(shape => Number(shape.Value, "x") + Number(shape.Value, "width")).Append(0).Max();
        var url = $"{SourceSelection.PenpotOrigin}/?screen=workspace&file-id={file:D}&page-id={pageId:D}&team-id={team:D}";
        return new("Ready", new(file, pageId, team, url), McpJson.Text(data, "name"), McpJson.Text(designPage, "name"), revision, version, enabled, right);
    }

    internal static async Task<PenpotCanvas.Observation> SaveDirectFrame(DirectCanvas canvas, Guid operation, CanvasLayout layout,
        string? title, string token, bool replay, CancellationToken ct)
    {
        var target = canvas.Target!;
        var request = new { fileId = target.File, pageId = target.Page, objectId = operation, features = canvas.Features };
        if (!replay)
        {
            var (beforeStatus, before) = await Read("get-page", request, token, ct);
            if (beforeStatus != "Ready") return new(beforeStatus);
            if (!before.TryGetProperty("objects", out var beforeObjects) || beforeObjects.ValueKind != JsonValueKind.Object)
                return new("InvalidResponse");
            if (beforeObjects.TryGetProperty(operation.ToString("D"), out _)) return new("FrameIncomplete");
            // Append to the right of existing work; only add objects and never replace the page.
            var startX = Math.Ceiling(canvas.Right) + 80;
            var frameShape = Shape(operation, "frame", title ?? "Prism design", startX, 80,
                layout.Width, layout.Height, layout.Background, Guid.Empty, Guid.Empty);
            frameShape["pluginData"] = new { prism = new { operation = operation.ToString("D") } };
            var changes = new List<object> { Change(frameShape) };
            foreach (var layer in layout.Layers)
            {
                var shape = Shape(Guid.NewGuid(), layer.Kind, layer.Text ?? "Panel", startX + layer.X, 80 + layer.Y,
                    layer.Width, layer.Height, layer.Color, operation, operation);
                if (layer.Kind == "text")
                {
                    shape["growType"] = "fixed";
                    shape["content"] = new { type = "root", children = new[] { new { type = "paragraph-set", children = new[] {
                        new { type = "paragraph", children = new[] { new { text = layer.Text, fontId = "sourcesanspro", fontFamily = "Source Sans Pro",
                            fontVariantId = "regular", fontWeight = "400", fontStyle = "normal", fontSize = layer.FontSize!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            fills = new[] { new { fillColor = layer.Color, fillOpacity = 1 } } } } } } } } };
                }
                else if (layer.Radius is int radius) foreach (var corner in new[] { "r1", "r2", "r3", "r4" }) shape[corner] = radius;
                changes.Add(Change(shape));
            }
            var (status, _) = await Read("update-file", new { id = target.File, sessionId = operation, revn = canvas.Revision,
                vern = canvas.Version, features = canvas.Features, changes }, token, ct);
            if (status is "SignInRequired" or "NotAccessible" or "RateLimited") return new(status);
        }
        var (readStatus, page) = await Read("get-page", request, token, ct);
        if (readStatus != "Ready") return new(readStatus);
        if (McpJson.Text(page, "id") != target.Page.ToString("D") || !page.TryGetProperty("objects", out var objects)
            || objects.ValueKind != JsonValueKind.Object || !objects.TryGetProperty(operation.ToString("D"), out var frame))
            return new("FrameMissing");
        if (McpJson.Text(frame, "type") != "frame" || !McpJson.Property(frame, "pluginData", out var metadata)
            || !McpJson.Property(metadata, "prism", out var prism) || McpJson.Text(prism, "operation") != operation.ToString("D")
            || !frame.TryGetProperty("shapes", out var children)
            || children.ValueKind != JsonValueKind.Array || children.GetArrayLength() != layout.Layers.Length) return new("FrameIncomplete");
        var index = 0;
        foreach (var child in children.EnumerateArray())
        {
            if (child.ValueKind != JsonValueKind.String || !objects.TryGetProperty(child.GetString()!, out var shape)
                || McpJson.Text(shape, "type") != layout.Layers[index++].Kind || McpJson.Text(shape, "parentId") != operation.ToString("D"))
                return new("FrameIncomplete");
        }
        return new("Confirmed", operation);

        object Change(Dictionary<string, object> shape) => new { type = "add-obj", pageId = target.Page, id = shape["id"],
            parentId = shape["parentId"], frameId = shape["frameId"], obj = shape };
    }

    private static double Number(JsonElement shape, string property) => shape.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : 0;

    private static Dictionary<string, object> Shape(Guid id, string kind, string name, double x, double y, int width, int height,
        string color, Guid parent, Guid frame)
    {
        var matrix = new { a = 1, b = 0, c = 0, d = 1, e = 0, f = 0 };
        var result = new Dictionary<string, object>
        {
            ["id"] = id, ["type"] = kind, ["name"] = name, ["parentId"] = parent, ["frameId"] = frame,
            ["x"] = x, ["y"] = y, ["width"] = width, ["height"] = height,
            ["selrect"] = new { x, y, width, height, x1 = x, y1 = y, x2 = x + width, y2 = y + height },
            ["points"] = new[] { new { x, y }, new { x = x + width, y }, new { x = x + width, y = y + height }, new { x, y = y + height } },
            ["transform"] = matrix, ["transformInverse"] = matrix,
            ["fills"] = new[] { new { fillColor = color, fillOpacity = 1 } },
        };
        if (kind == "frame") result["shapes"] = Array.Empty<Guid>();
        return result;
    }
}
