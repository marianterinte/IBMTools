namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;

/// <summary>The managed runner can extend the React app without changing dependencies or build inputs.</summary>
internal static partial class ManagedReactSources
{
    internal const int MaxModules = 16;
    internal const int MaxSourceChars = 96_000;
    internal const string Scope = "The managed .NET + React starter permits edits to api/Program.cs and web/src/main.jsx. It also permits creating or editing web/src/App.jsx and .jsx/.css files directly under web/src/components/ or web/src/pages/ (at most 16 such files in the repository). No other new files, dependencies or build configuration changes are allowed.";
    internal const string Composition = "Keep main.jsx focused on mounting React. For a new page with distinct sections, compose a named page from focused components in separate modules; for example reuse or extract Header and Footer when both are requested. Keep state with its owning component and use props to compose. Reuse existing components and styles before adding new ones. For small changes, edit the owning component without reorganizing unrelated code.";

    [GeneratedRegex(@"\Aweb/src/(?:App\.jsx|(?:components|pages)/[A-Za-z][A-Za-z0-9_-]{0,47}\.(?:jsx|css))\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ModulePath();

    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ReservedFileName();

    internal static bool IsModule(string path) => ModulePath().IsMatch(path)
        && !ReservedFileName().IsMatch(path.AsSpan(path.LastIndexOf('/') + 1));

    internal static bool Fits(IEnumerable<KeyValuePair<string, string>> files)
    {
        var modules = 0;
        var characters = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text) in files)
        {
            if (!paths.Add(path) || !DotNetReactBootstrap.FitsFeatureFile(text)) return false;
            if (IsModule(path) && ++modules > MaxModules) return false;
            characters += text.Length;
            if (characters > MaxSourceChars) return false;
        }
        return true;
    }
}
