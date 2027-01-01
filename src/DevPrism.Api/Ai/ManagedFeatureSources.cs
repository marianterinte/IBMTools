namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;

/// <summary>Source scope of the managed starter, independent of build and dependency inputs.</summary>
internal static partial class ManagedFeatureSources
{
    internal const int MaxModules = 16;
    internal const int MaxSourceChars = 96_000;
    internal const string ReactScope = "The managed .NET + React starter permits editing api/Program.cs and web/src/main.jsx and creating or editing web/src/App.jsx and .jsx/.css files directly under web/src/components/ or web/src/pages/ (up to 16 React modules).";
    internal const string BackendScope = "It also permits creating or editing .cs source modules directly under api/Endpoints/, api/Services/, api/Contracts/, api/Domain/ or api/Data/ (up to 16 backend modules).";
    internal const string FixedInputs = "No other new files, dependencies or build configuration changes are allowed.";

    internal static string Scope(bool backendModules) => backendModules
        ? $"{ReactScope} {BackendScope} {FixedInputs}" : $"{ReactScope} {FixedInputs}";

    [GeneratedRegex(@"\Aweb/src/(?:App\.jsx|(?:components|pages)/[A-Za-z][A-Za-z0-9_-]{0,47}\.(?:jsx|css))\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ReactModulePath();

    [GeneratedRegex(@"\Aapi/(?:Endpoints|Services|Contracts|Domain|Data)/[A-Za-z][A-Za-z0-9_-]{0,47}\.cs\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex BackendModulePath();

    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ReservedFileName();

    internal static bool IsReactModule(string path) => ReactModulePath().IsMatch(path) && HasOrdinaryName(path);
    internal static bool IsBackendModule(string path) => BackendModulePath().IsMatch(path) && HasOrdinaryName(path);
    internal static bool IsModule(string path, bool backendModules = true) => IsReactModule(path) || (backendModules && IsBackendModule(path));

    private static bool HasOrdinaryName(string path) => !ReservedFileName().IsMatch(path.AsSpan(path.LastIndexOf('/') + 1));

    internal static bool Fits(IEnumerable<KeyValuePair<string, string>> files)
    {
        var reactModules = 0;
        var backendModules = 0;
        var characters = 0;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text) in files)
        {
            if (!paths.Add(path) || !DotNetReactBootstrap.FitsFeatureFile(text)) return false;
            if (IsReactModule(path) && ++reactModules > MaxModules) return false;
            if (IsBackendModule(path) && ++backendModules > MaxModules) return false;
            characters += text.Length;
            if (characters > MaxSourceChars) return false;
        }
        return true;
    }
}
