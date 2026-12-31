namespace DevPrism.Api.Mcp;

using System.Text.Json;
using static DevPrism.Api.Ai.OpenCodeModelProbe;

internal static partial class PenpotCanvas
{
    internal static async Task<LibraryObservation> ReadLibrary(Target target, string key, CancellationToken ct)
    {
        var args = JsonSerializer.Serialize(new { target.File, target.Page, target.Team }, Json);
        var (status, text) = await Call("const input = " + args + ";\n" + TargetGuard + LibraryHelpers + LibraryProgram, TimeSpan.FromSeconds(20), ct);
        if (text is null) return new(status);
        try
        {
            var read = JsonSerializer.Deserialize<LibraryObservation>(text, Json);
            if (read?.Status == "DifferentTarget") return new(read.Status);
            if (read is not { Status: "Ready", Tokens.Length: <= 48, Assets.Length: <= 40 }) return new("UnverifiedResponse");
            return new("Ready", read.Tokens.Where(t => t is { Name.Length: > 0 and <= 100, Value.Length: 7 }
                    && !Sensitive(t.Name, key) && t.Value[0] == '#' && t.Value[1..].All(char.IsAsciiHexDigit)).ToArray(),
                read.Assets.Where(a => a is { Kind: "component" or "image", Name.Length: <= 100, Width: > 0 and <= 32768,
                    Height: > 0 and <= 32768 } && a.Id != Guid.Empty && !Sensitive(a.Name, key)).ToArray());
        }
        catch (JsonException) { return new("UnverifiedResponse"); }
    }

    private const string TargetGuard = """
        const page = penpot.currentPage;
        if (penpot.currentFile?.id !== input.file || page?.id !== input.page) return {status: 'DifferentTarget'};
        const workspace = typeof penpotMgmt === 'undefined' ? null : penpotMgmt?.workspace;
        if (workspace?.teamId && workspace.teamId !== input.team) return {status: 'DifferentTarget'};

        """;

    private const string LibraryHelpers = """
        function activeColors() {
          const result = new Map();
          for (const set of penpot.library.local.tokens?.sets ?? []) {
            if (!set.active) continue;
            for (const token of set.tokens) if (token.type === 'color') result.set(token.name, token);
          }
          return result;
        }
        function imageFills(shape) { return shape?.fills?.filter(fill => fill.fillImage) ?? []; }
        function libraries() { return [penpot.library.local, ...(penpot.library.connected ?? [])]; }

        """;

    private const string LibraryProgram = """
        const tokens = [...activeColors()].map(([name, token]) => ({name, value: token.resolvedValueString}))
          .filter(token => token.name.length <= 100 && /^#[a-f0-9]{6}$/i.test(token.value ?? '')).slice(0, 48);
        const assets = [];
        for (const library of libraries()) {
          for (const component of library.components ?? []) {
            if (assets.length >= 28) break;
            let shape;
            try { shape = component.mainInstance(); } catch { continue; }
            if (!shape || !shape.width || !shape.height) continue;
            assets.push({kind: 'component', id: component.id, library: library.id, name: String(component.name).slice(0, 100),
              width: Math.round(shape.width), height: Math.round(shape.height)});
          }
        }
        for (const shape of page.findShapes({})) {
          if (assets.length >= 40) break;
          if (shape.type !== 'rectangle' || imageFills(shape).length !== 1 || !shape.width || !shape.height) continue;
          assets.push({kind: 'image', id: shape.id, name: String(shape.name).slice(0, 100),
            width: Math.round(shape.width), height: Math.round(shape.height)});
        }
        return {status: 'Ready', tokens, assets};
        """;

    internal sealed record LibraryObservation(string Status, ColorToken[]? Tokens = null, LibraryAsset[]? Assets = null);
    internal sealed record ColorToken(string Name, string Value);
    internal sealed record LibraryAsset(string Kind, Guid Id, Guid? Library, string Name, int Width, int Height);
}
