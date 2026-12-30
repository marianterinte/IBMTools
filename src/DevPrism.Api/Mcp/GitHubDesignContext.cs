namespace DevPrism.Api.Mcp;

using static DevPrism.Api.Ai.OpenCodeModelProbe;

internal sealed partial class GitHubRepoReader
{
    internal static string? FeatureDesignArea(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        if (ExcludedDirectory(path) || name.StartsWith('.') || name.Contains("secret") || name.Contains("credential")
            || name.Contains("seed") || name.Contains("fixture") || name.Contains(".test.") || name.Contains(".spec.") || name.EndsWith(".designer.cs")) return null;
        return Path.GetExtension(name) switch
        {
            ".css" or ".scss" or ".sass" => "style",
            ".jsx" or ".tsx" or ".vue" or ".svelte" or ".razor" or ".html" => "ui",
            ".sql" when name.Contains("schema") || path.Contains("migration", StringComparison.OrdinalIgnoreCase) => "schema",
            ".prisma" => "schema",
            ".cs" when name.Contains("dbcontext") || path.Contains("migration", StringComparison.OrdinalIgnoreCase)
                || path.Contains("/models/", StringComparison.OrdinalIgnoreCase) || path.Contains("/entities/", StringComparison.OrdinalIgnoreCase) => "schema",
            ".cs" or ".js" or ".ts" or ".py" or ".java" or ".go" or ".php" or ".rb" => "application",
            _ => null,
        };
    }

    private async Task<Observation> InspectDesignSnapshot(string git, string directory, string commit, string topic, Entry[] files, CancellationToken ct)
    {
        var terms = Words().Matches(topic).Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();
        var candidates = files.Where(file => file.Mode == "100644" && file.Size <= MaxFileBytes)
            .Select(file => (File: file, Area: FeatureDesignArea(file.Path))).Where(item => item.Area is not null).ToArray();
        var excerpts = new List<Excerpt>();
        foreach (var area in new[] { "ui", "style", "application", "schema" })
        {
            var selected = candidates.Where(item => item.Area == area).Select(item => item.File)
                .OrderByDescending(file => Score(file.Path, terms) + DesignEntryPoint(file.Path, area))
                .ThenBy(file => file.Path, StringComparer.Ordinal).Take(3);
            var remaining = area is "style" or "schema" ? 1 : 2;
            foreach (var file in selected)
            {
                if (Sensitive(file.Path)) continue;
                var blob = await Run(git, directory, ["cat-file", "blob", file.Sha], MaxFileBytes, ct);
                if (blob.Exit != 0 || blob.Limited || Sensitive(blob.Output) || (area == "schema" && SeedData().IsMatch(blob.Output))
                    || blob.Output.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t'))) continue;
                excerpts.Add(new(file.Path, blob.Output));
                if (--remaining == 0) break;
            }
        }
        return new(excerpts.Count == 0 ? "NoReadableFiles" : "Ready", commit, excerpts.ToArray(), CandidateFiles: candidates.Length);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:insert\s+into|copy\s+\S+\s+from|InsertData\s*\(|HasData\s*\()", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.NonBacktracking)]
    private static partial System.Text.RegularExpressions.Regex SeedData();

    private static int DesignEntryPoint(string path, string area)
    {
        var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return area switch
        {
            "ui" when name is "home" or "homepage" or "app" or "main" or "index" or "page" => 8,
            "style" when name is "app" or "main" or "index" or "global" or "globals" or "theme" or "tokens" => 8,
            "application" when name is "program" or "routes" or "api" => 8,
            "schema" when name.EndsWith("dbcontext") || name is "schema" => 8,
            _ => 0,
        };
    }
}
