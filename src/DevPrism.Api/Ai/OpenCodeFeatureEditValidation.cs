// Spec: 10_AGENT_ORCHESTRATION and 12_SECURITY_AND_OPERATIONS. Validates edits against the exact allowed source snapshot.
namespace DevPrism.Api.Ai;

using System.Text;
using System.Text.Json;
using DevPrism.Api.Mcp;

internal sealed partial class OpenCodeModelProbe
{
    /// <summary>Rejects incomplete or out-of-scope edits and reports a safe, specific reason.</summary>
    private static FeatureEdits ParseFeatureEdit(JsonElement root, GitHubRepoReader.Excerpt[] sources, string key, EditFormat format,
        bool reactModules, bool backendModules)
    {
        const string narrow = "Retry with one specific change and describe what should stay unchanged.";
        if (!Property(root, "choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            return EditFailure(TestState.InvalidResponse);
        var choice = choices[0];
        if (Property(choice, "finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String)
        {
            if (finish.GetString() is "length" or "max_tokens")
                return new(null, new("OutputTruncated", "The gateway reported that the model reached its output limit before completing the edit.", narrow));
            if (finish.GetString() == "content_filter")
                return new(null, new("OutputFiltered", "The gateway flagged the completion as filtered.", "Review the request and check whether the selected model can handle it."));
        }
        if (!Property(choice, "message", out var message) || !Property(message, "content", out var content)
            || content.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(content.GetString())) return EditFailure(TestState.NoAssistantText);
        var clean = content.GetString()!.Trim();
        if (clean.Length > 60_000) return new(null, new("ResponseTooLarge", "The edit exceeds Prism's 60,000-character response limit.", narrow));
        // Accept a single enclosing Markdown fence; surrounding prose and partial JSON still fail validation.
        if (clean.EndsWith("```", StringComparison.Ordinal))
        {
            var newline = clean.IndexOf('\n');
            if (newline is >= 3 and <= 8)
            {
                var fence = clean[..newline].TrimEnd('\r');
                if (fence == "```" || string.Equals(fence, "```json", StringComparison.OrdinalIgnoreCase))
                    clean = clean[(newline + 1)..^3].Trim();
            }
        }
        Dictionary<string, string>? edits;
        Dictionary<string, string>? additions = null;
        try
        {
            using var json = JsonDocument.Parse(clean);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return new(null, new("InvalidEditJson", "The assistant reply must be a JSON object.", narrow));
            if (format is EditFormat.Lines or EditFormat.CompactLines && json.RootElement.TryGetProperty("lineEdits", out _))
            {
                var patch = JsonSerializer.Deserialize<LineEditBatch>(clean, PlanningJson);
                additions = patch?.NewFiles;
                if (patch?.LineEdits?.Any(edit => edit?.Path is { } path && !sources.Any(source => source.Path == path)) == true)
                    return UnsupportedEditFile(narrow);
                if (patch?.LineEdits is not { Length: <= 12 } changes || ApplyLineEdits(changes, sources) is not { } applied)
                    return new(null, new("EditRangeMismatch", "The edit contains invalid or overlapping ranges in the supplied source.", narrow));
                edits = applied;
            }
            else if (format == EditFormat.Anchors && json.RootElement.TryGetProperty("edits", out _))
            {
                var patch = JsonSerializer.Deserialize<TargetedEdits>(clean, PlanningJson);
                additions = patch?.NewFiles;
                if (patch?.Edits?.Any(edit => edit?.Path is { } path && !sources.Any(source => source.Path == path)) == true)
                    return UnsupportedEditFile(narrow);
                if (patch?.Edits is not { Length: <= 12 } changes || ApplyTargeted(changes, sources) is not { } applied)
                    return new(null, new("EditAnchorMismatch", "The edit did not match unique, non-overlapping text in the approved snapshot.", narrow));
                edits = applied;
            }
            else if (format is EditFormat.Anchors or EditFormat.FullFiles) edits = JsonSerializer.Deserialize<Dictionary<string, string>>(clean, PlanningJson);
            else return new(null, new("InvalidEditJson", "IBM returned a different format than the numbered edit request.", narrow));
        }
        catch (JsonException) { return new(null, new("InvalidEditJson", "The assistant reply was not an edit object in the expected format.", narrow)); }
        if (additions is { Count: > 0 })
        {
            if (!reactModules || edits is null) return UnsupportedEditFile(narrow);
            foreach (var (path, text) in additions)
                if (!ManagedFeatureSources.IsModule(path, backendModules) || sources.Any(source => source.Path == path) || !edits.TryAdd(path, text))
                    return UnsupportedEditFile(narrow);
        }
        if (edits is null or { Count: 0 })
            return new(null, new("NoSupportedEdit", "The model returned no file changes for the approved scope.", narrow));

        var verified = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, text) in edits)
        {
            if (!sources.Any(source => source.Path == path) && !(reactModules && ManagedFeatureSources.IsModule(path, backendModules)))
                return UnsupportedEditFile(narrow);
            if (string.IsNullOrWhiteSpace(text) || text.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')))
                return new(null, new("InvalidFileContent", $"The replacement for {path} was empty or contained unsupported control characters.", narrow));
            if (Sensitive(text, key)) return EditFailure(TestState.SensitiveInput);
            var normalized = text.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
            if (!DotNetReactBootstrap.FitsFeatureFile(normalized))
                return new(null, new("FileTooLarge", $"The replacement for {path} exceeded {DotNetReactBootstrap.FeatureFileLimit:N0} characters or {GitHubRepoReader.MaxFileBytes:N0} UTF-8 bytes.", narrow));
            verified.Add(path, normalized);
        }
        if (reactModules)
        {
            var merged = sources.ToDictionary(source => source.Path, source => source.Text, StringComparer.Ordinal);
            foreach (var (path, text) in verified) merged[path] = text;
            if (!ManagedFeatureSources.Fits(merged))
                return new(null, new("SourceBudgetExceeded", "The change exceeds the managed runner's module or source size limit, or introduces paths that differ only by case.", narrow));
        }
        return new(verified);
    }

    private static FeatureEdits UnsupportedEditFile(string nextStep) => new(null,
        new("UnsupportedFile", "The model proposed editing a file outside the source files allowed by this runner.", nextStep));

    /// <summary>Resolves all edits against the original file and applies them in reverse order.</summary>
    private static Dictionary<string, string>? ApplyTargeted(TargetedEdit?[] edits, GitHubRepoReader.Excerpt[] sources)
    {
        if (edits.Any(edit => edit?.Path is null || string.IsNullOrEmpty(edit.Before) || edit.After is null)) return null;
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in edits.OfType<TargetedEdit>().GroupBy(edit => edit.Path))
        {
            if (sources.FirstOrDefault(source => source.Path == group.Key) is not { } source) return null;
            var ranges = new List<(int Start, int Length, string After)>();
            foreach (var edit in group)
            {
                var before = edit.Before!.ReplaceLineEndings("\n");
                var start = source.Text.IndexOf(before, StringComparison.Ordinal);
                if (start < 0 || source.Text.IndexOf(before, start + 1, StringComparison.Ordinal) >= 0) return null;
                ranges.Add((start, before.Length, edit.After!));
            }
            var boundary = source.Text.Length;
            var text = new StringBuilder(source.Text);
            foreach (var range in ranges.OrderByDescending(range => range.Start))
            {
                if (range.Start + range.Length > boundary) return null;
                text.Remove(range.Start, range.Length).Insert(range.Start, range.After);
                boundary = range.Start;
            }
            output.Add(source.Path, text.ToString());
        }
        return output;
    }

    private sealed record TargetedEdits(TargetedEdit?[]? Edits, Dictionary<string, string>? NewFiles = null);
    private sealed record TargetedEdit(string? Path, string? Before, string? After);

    /// <summary>Resolves inclusive line ranges against the same server-held file snapshot that was numbered for the model.</summary>
    private static Dictionary<string, string>? ApplyLineEdits(LineEdit?[] edits, GitHubRepoReader.Excerpt[] sources)
    {
        if (edits.Any(edit => edit?.Path is null || edit.Replacement is null || edit.StartLine < 1 || edit.EndLine < edit.StartLine)) return null;
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in edits.OfType<LineEdit>().GroupBy(edit => edit.Path))
        {
            if (sources.FirstOrDefault(source => source.Path == group.Key) is not { } source) return null;
            var lines = SourceLines(source.Text).ToList();
            var boundary = lines.Count + 1;
            foreach (var edit in group.OrderByDescending(edit => edit.StartLine))
            {
                if (edit.EndLine >= boundary) return null;
                lines.RemoveRange(edit.StartLine - 1, edit.EndLine - edit.StartLine + 1);
                if (edit.Replacement!.Length > 0) lines.InsertRange(edit.StartLine - 1, SourceLines(edit.Replacement));
                boundary = edit.StartLine;
            }
            output.Add(source.Path, string.Join('\n', lines));
        }
        return output;
    }

    private static string[] SourceLines(string content)
    {
        content = content.ReplaceLineEndings("\n");
        return (content.EndsWith('\n') ? content[..^1] : content).Split('\n');
    }

    private enum EditFormat { Anchors, Lines, CompactLines, FullFiles }
    private sealed record LineEditBatch(LineEdit?[]? LineEdits, Dictionary<string, string>? NewFiles = null);
    private sealed record LineEdit(string? Path, int StartLine, int EndLine, string? Replacement);
}
