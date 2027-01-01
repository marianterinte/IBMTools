namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;

/// <summary>Checks the structure of changed source without policing legacy code outside the diff.</summary>
internal static partial class ManagedCodeStandard
{
    internal const string Guidance = """
        Follow Prism's managed code standard. Inspect existing sources and reuse candidates before creating files. Name the owning files and compatible pieces to reuse in implementation tasks. Keep main.jsx for React bootstrap and App.jsx for composition. Put pages in web/src/pages/. Put each distinct new UI responsibility (including dialogs and forms) in its own named web/src/components/ file. Compose with props and callbacks; keep feature state with its owner. Reuse existing components and CSS; put new feature styling in an imported, scoped CSS file, not in JSX. Keep Program.cs for wiring. Put routes in api/Endpoints/, business logic in api/Services/ or api/Domain/, DTOs in api/Contracts/ and persistence in api/Data/ when needed. Register the endpoint module from Program.cs. Make small fixes in the owning file. Do not make backend changes for frontend-only work or create unused files or layers to satisfy a checklist.
        """;

    internal static string? Check(IReadOnlyDictionary<string, string> basis, IReadOnlyDictionary<string, string> changes)
    {
        foreach (var (path, text) in changes)
        {
            if (!path.EndsWith(".jsx", StringComparison.Ordinal) && path != "api/Program.cs") continue;
            var previous = basis.GetValueOrDefault(path) ?? "";
            var added = AddedLines(previous, text);
            if (path == "api/Program.cs" && BackendImplementation().IsMatch(added))
                return "Move new routes, handlers and types out of api/Program.cs into the appropriate backend modules. Keep only startup and registration in Program.cs.";
            if (path == "web/src/main.jsx" && EntryPointMarkup().IsMatch(added))
                return "Move new UI out of web/src/main.jsx into a named page or component. Keep main.jsx focused on mounting React.";
            if (path == "web/src/App.jsx" && AppImplementation().IsMatch(added))
                return "Move new screen content or feature logic out of web/src/App.jsx. Keep App.jsx for composing screens and shared layout.";
            if (path.EndsWith(".jsx", StringComparison.Ordinal))
            {
                if (EmbeddedStylesheet().IsMatch(added))
                    return $"Move the new embedded stylesheet in {path} into an imported CSS file.";
                if (!path.StartsWith("web/src/components/", StringComparison.Ordinal) && DialogMarkup().IsMatch(added))
                    return $"Move the new dialog in {path} into a named React component under web/src/components/.";
                var oldDeclarations = ComponentNames(previous);
                var declarations = ComponentNames(text);
                if (declarations.Count > Math.Max(1, oldDeclarations.Count) && declarations.Except(oldDeclarations).Any())
                    return $"Split the new top-level React components in {path} into their own files and import them where needed.";
            }
        }
        return null;
    }

    private static HashSet<string> ComponentNames(string text) => ComponentDeclaration().Matches(text)
        .Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value)
        .ToHashSet(StringComparer.Ordinal);

    private static string AddedLines(string previous, string text)
    {
        var remaining = previous.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim())
            .CountBy(line => line, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
        return string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).Where(line =>
        {
            if (!remaining.TryGetValue(line, out var count) || count == 0) return true;
            remaining[line] = count - 1;
            return false;
        }));
    }

    [GeneratedRegex(@"<\s*[a-z][a-zA-Z0-9-]*(?:\s|[/>])|\b(?:useState|useEffect|useReducer|fetch)\s*\(", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex EntryPointMarkup();

    [GeneratedRegex(@"<\s*(?:section|article|form|button|input|textarea|select|h[1-6]|p|style)(?:\s|[/>])|\b(?:useState|useEffect|useReducer|fetch)\s*\(", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex AppImplementation();

    [GeneratedRegex(@"<\s*style(?:\s|[/>])|\bstyle\s*=\s*\{\s*\{", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex EmbeddedStylesheet();

    [GeneratedRegex("<\\s*dialog(?:\\s|[/>])|\\brole\\s*=\\s*['\"](?:alert)?dialog['\"]", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex DialogMarkup();

    [GeneratedRegex(@"^(?:export[ \t]+(?:default[ \t]+)?)?(?:(?:async[ \t]+)?function[ \t]+([A-Z]\w*)[ \t]*\(|const[ \t]+([A-Z]\w*)[ \t]*=[ \t]*(?:async[ \t]+)?(?:\([^\r\n]*\)|[a-zA-Z_$][\w$]*)[ \t]*=>)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ComponentDeclaration();

    [GeneratedRegex(@"\.\s*Map(?:Get|Post|Put|Patch|Delete|Methods|Fallback|Group)\s*\(|^(?:(?:public|internal|file|sealed|static|abstract|partial|readonly)\s+)*(?:class|record|struct|interface|enum)\s+[A-Za-z_]", RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex BackendImplementation();
}
