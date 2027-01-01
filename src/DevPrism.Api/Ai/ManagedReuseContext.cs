namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Features;
using DevPrism.Api.Mcp;

/// <summary>Finds reuse candidates in the verified project snapshot, without an extra model call.</summary>
internal static partial class ManagedReuseContext
{
    internal static string[] Candidates(string request, IEnumerable<GitHubRepoReader.Excerpt> sources)
    {
        var terms = Terms(request);
        return sources.Where(file => ManagedFeatureSources.IsModule(file.Path))
            .Select(file => (file.Path, Score: Score(file.Path, terms)))
            .Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score).ThenBy(item => item.Path, StringComparer.Ordinal)
            .Take(8).Select(item => item.Path).ToArray();
    }

    private static int Score(string path, HashSet<string> terms)
    {
        var name = IdentifierBoundary().Replace(Path.GetFileNameWithoutExtension(path), " ");
        var matches = Terms(name).Count(terms.Contains);
        var reusable = path.StartsWith("web/src/components/", StringComparison.Ordinal)
            || path.StartsWith("api/Services/", StringComparison.Ordinal);
        return matches > 0 ? matches * 2 + (reusable ? 1 : 0) : 0;
    }

    private static HashSet<string> Terms(string text) => ProjectBrain.RetrievalTerms(text).Select(term => term switch
    {
        "modal" or "modala" or "dialog" => "dialog",
        "form" or "formular" or "formularul" => "form",
        _ => term,
    }).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierBoundary();
}
