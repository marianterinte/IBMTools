namespace DevPrism.Api.Mcp;

using static DevPrism.Api.Ai.OpenCodeModelProbe;

internal sealed partial class GitHubRepoReader
{
    private async Task<Observation> InspectSuggestionSnapshot(string git, string directory, string commit, string focus, Entry[] files, CancellationToken ct)
    {
        var terms = Words().Matches(focus).Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToArray();
        var candidates = files.Where(file => file.Mode == "100644")
            .Select(file => (File: file, Area: SuggestionArea(file.Path))).Where(item => item.Area is not null).ToArray();
        var excerpts = new List<Excerpt>();
        var limited = false;
        foreach (var area in new[] { "ui", "application", "schema", "test" })
        {
            var ranked = candidates.Where(item => item.Area == area).Select(item => item.File)
                .OrderByDescending(file => Score(file.Path, terms) + DesignEntryPoint(file.Path, area))
                .ThenBy(file => file.Path, StringComparer.Ordinal).Take(8);
            var selected = new List<Excerpt>();
            foreach (var file in ranked)
            {
                var blob = await Run(git, directory, ["cat-file", "blob", file.Sha], MaxFileBytes, ct);
                if (blob.Exit != 0 || blob.Limited || Sensitive(blob.Output) || SeedData().IsMatch(blob.Output)
                    || blob.Output.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t'))) continue;
                var sample = terms.Length == 0 ? blob.Output[..Math.Min(blob.Output.Length, 1600)] : SampleCode(blob.Output, terms);
                limited |= sample.Length < blob.Output.Length;
                selected.Add(new(file.Path, sample));
                if (selected.Count == 4) break;
            }
            excerpts.AddRange(selected);
        }
        return new(excerpts.Count == 0 ? "NoReadableFiles" : "Ready", commit, excerpts.ToArray(), CandidateFiles: candidates.Length,
            Truncated: limited || candidates.Length > excerpts.Count);
    }

    internal static string? SuggestionArea(string path)
    {
        var name = path.ToLowerInvariant();
        if (Sensitive(path) || name.Split('/').Any(part => part is "obj" or "bin" or "dist" or "build" or "fixtures" or "testdata" or "test-data" or "samples"
            || part.Contains("secret") || part.Contains("credential") || part.Contains("seed")) || ExcludedDirectory(path)) return null;
        if (Path.GetExtension(name) is ".cs" or ".js" or ".jsx" or ".ts" or ".tsx" or ".py" or ".java" or ".go"
            && (name.Contains(".test.") || name.Contains(".spec.") || name.EndsWith("_test.go") || name.EndsWith("tests.cs")
                || Path.GetFileName(name).StartsWith("test_") || name.Split('/').Any(part => part is "tests" or "test" or "__tests__"))) return "test";
        var area = FeatureDesignArea(path);
        return area == "style" ? null : area;
    }
}
