namespace DevPrism.Api.Mcp;

using System.Text.Json;
using static DevPrism.Api.Ai.OpenCodeModelProbe;

internal static partial class PenpotCanvas
{
    /// <summary>Reads design handoff data from one exact board in the authenticated editor, without changing selection or canvas.</summary>
    internal static async Task<DesignObservation> ReadDesign(Target target, Guid frame, Guid? operation, string key, CancellationToken ct)
    {
        var args = JsonSerializer.Serialize(new { target.File, target.Page, target.Team, frame, operation }, Json);
        var (status, text) = await Call("const input = " + args + ";\n" + DesignProgram, TimeSpan.FromSeconds(45), ct, maxResultChars: 120_000);
        if (text is null) return new(status);
        try
        {
            var observed = JsonSerializer.Deserialize<DesignObservation>(text, Json);
            if (observed?.Status is "DifferentTarget" or "FrameMissing" or "FrameIncomplete" or "UnsupportedLayout") return new(observed.Status);
            if (observed is not { Status: "Confirmed", Frame: { } id, Design: { } design } || id != frame || !ValidDesignData(design))
                return new("UnverifiedResponse");
            if (DesignDataSensitive(design, key)) return new("SensitiveDesign");
            var assets = design.Assets?.Where(asset => ValidAsset(asset, design.Layers.Length)).DistinctBy(asset => asset.Layer).Take(4).ToArray();
            return observed with { Design = design with { Assets = assets, Limited = design.Limited || assets?.Length != design.Assets?.Length } };
        }
        catch (JsonException) { return new("UnverifiedResponse"); }
    }

    internal static bool ValidDesignData(DesignData design) => design is { Width: > 0 and <= 32768, Height: > 0 and <= 32768,
        Layers.Length: >= 1 and <= 40, AppliedTokens.Length: <= 40, Css.Length: <= 4000 }
        && (design.Assets is null || design.Assets.Length <= 4)
        && design.Layers.All(layer => layer is { Type.Length: > 0 and <= 32, Name.Length: <= 80, Text.Length: <= 160,
            Depth: >= 0 and <= 8, X: >= -32768 and <= 32768, Y: >= -32768 and <= 32768, Width: >= 0 and <= 32768, Height: >= 0 and <= 32768 }
            && (layer.Style is null || layer.Style.Length <= 160))
        && design.AppliedTokens.All(token => token is { Property.Length: > 0 and <= 40, Name.Length: > 0 and <= 100,
            Type.Length: <= 32, Value.Length: <= 160, Layer: >= 0 } && token.Layer < design.Layers.Length);

    private static bool ValidAsset(DesignAsset? asset, int layerCount)
    {
        if (asset is not { Layer: >= 0, Png.Length: > 0 and <= 8192 } || asset.Layer >= layerCount) return false;
        Span<byte> bytes = stackalloc byte[6144];
        return asset.Png.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '+' or '/' or '=')
            && Convert.TryFromBase64String(asset.Png, bytes, out var count) && count >= 24
            && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
    }

    internal static bool DesignDataSensitive(DesignData design, string key) => Sensitive(JsonSerializer.Serialize(design with { Assets = null }, Json), key)
        || Sensitive(design.Css, key) || design.Layers.Any(layer => Sensitive(layer.Name, key) || Sensitive(layer.Text, key) || Sensitive(layer.Style ?? "", key))
        || design.AppliedTokens.Any(token => Sensitive(token.Name, key) || Sensitive(token.Value, key));

    // Fixed plugin code. Keep the context bounded and read resolved values from active sets (last set wins).
    private const string DesignProgram = """
        const page = penpot.currentPage;
        const file = penpot.currentFile;
        if (file?.id !== input.file || page?.id !== input.page) return {status: 'DifferentTarget'};
        const workspace = typeof penpotMgmt === 'undefined' ? null : penpotMgmt?.workspace;
        if (workspace?.teamId && workspace.teamId !== input.team) return {status: 'DifferentTarget'};
        const board = page.getShapeById(input.frame);
        if (board?.type !== 'board') return {status: 'FrameMissing'};
        if (input.operation && (board.getPluginData('prism-operation') !== input.operation
            || board.getPluginData('prism-complete') !== 'true')) return {status: 'FrameIncomplete'};
        const active = (penpot.library.local.tokens?.sets ?? []).filter(set => set.active).reverse();
        const layers = [], appliedTokens = [], exports = [], assets = [];
        let tokensTruncated = false, exportsTruncated = false;
        const clip = (value, limit) => String(value ?? '').slice(0, limit);
        function styles(shape) {
          const rules = [];
          const fill = shape.fills?.[0];
          if (fill?.fillColor) rules.push(`${shape.type === 'text' ? 'color' : 'background-color'}: ${fill.fillColor}`);
          if (fill?.fillImage) rules.push('image fill');
          if (shape.type === 'text') {
            for (const [property, value] of Object.entries({'font-family': shape.fontFamily, 'font-size': shape.fontSize,
              'font-weight': shape.fontWeight, 'line-height': shape.lineHeight, 'text-align': shape.align})) {
              if (value) rules.push(`${property}: ${value}`);
            }
          } else if (shape.borderRadius) rules.push(`border-radius: ${shape.borderRadius}px`);
          return clip(rules.join('; '), 160);
        }
        function visit(shape, depth) {
          if (layers.length >= 40 || depth > 8) return false;
          const index = layers.length;
          layers.push({type: clip(shape.type, 32), name: clip(shape.name, 80), depth,
            x: Math.round(shape.x - board.x), y: Math.round(shape.y - board.y),
            width: Math.round(shape.width), height: Math.round(shape.height),
            text: shape.type === 'text' ? clip(shape.characters, 160) : '', style: styles(shape)});
          if (depth > 0 && typeof shape.export === 'function'
              && (shape.getPluginData?.('prism-asset') || shape.fills?.some(fill => fill.fillImage)
                  || (shape.component?.() && shape.width <= 128 && shape.height <= 128))) {
            if (exports.length < 4) exports.push([index, shape]);
            else exportsTruncated = true;
          }
          for (const [property, name] of Object.entries(shape.tokens ?? {})) {
            if (typeof name !== 'string' || !name.length) continue;
            if (appliedTokens.length >= 40) { tokensTruncated = true; break; }
            let token;
            for (const set of active) {
              token = set.tokens.find(candidate => candidate.name === name);
              if (token) break;
            }
            appliedTokens.push({layer: index, property: clip(property, 40), name: clip(name, 100),
              type: clip(token?.type, 32), value: clip(token?.resolvedValueString, 160)});
          }
          for (const child of shape.children ?? []) if (!visit(child, depth + 1)) return false;
          return true;
        }
        const complete = visit(board, 0);
        for (const [layer, shape] of exports) {
          try {
            const bytes = await shape.export({type: 'png', scale: Math.min(1, 180 / Math.max(shape.width, shape.height))});
            if (!bytes || bytes.length > 6144) continue;
            const png = btoa(String.fromCharCode(...bytes));
            assets.push({layer, png});
          } catch { /* Keep metadata if a raster preview cannot be exported. */ }
        }
        let css = '';
        try { css = penpot.generateStyle([board], {type: 'css', includeChildren: complete}) ?? ''; } catch { /* Geometry and tokens are still available. */ }
        // Exclude embedded or external assets. Keep only complete CSS rules within the payload budget.
        const cssLimited = css.length > 4000;
        if (cssLimited) css = css.slice(0, css.lastIndexOf('}', 3999) + 1);
        css = css.replace(/[^;\n{}]*\burl\([^{}]*\)[^;\n{}]*;?/gi, '');
        const revision = file.revn;
        return {status: 'Confirmed', frame: board.id, revision: Number.isSafeInteger(revision) && revision >= 0 ? revision : null,
          design: {width: Math.round(board.width), height: Math.round(board.height), layers, appliedTokens,
            css, assets, limited: !complete || tokensTruncated || !css || cssLimited || exportsTruncated || assets.length !== exports.length}};
        """;

    internal sealed record DesignObservation(string Status, Guid? Frame = null, DesignData? Design = null, long? Revision = null);
    internal sealed record DesignData(int Width, int Height, DesignLayer[] Layers, AppliedToken[] AppliedTokens, string Css, bool Limited, DesignAsset[]? Assets = null);
    internal sealed record DesignAsset(int Layer, string Png);
    internal sealed record DesignLayer(string Type, string Name, int Depth, int X, int Y, int Width, int Height, string Text, string? Style = null);
    internal sealed record AppliedToken(int Layer, string Property, string Name, string Type, string Value);
}
