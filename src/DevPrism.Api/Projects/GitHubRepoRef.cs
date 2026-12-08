// Spec: 06_CONNECTORS_AND_SYNC. Restricts repository targets to canonical GitHub identities.
namespace DevPrism.Api.Projects;

using System.Text.RegularExpressions;

/// <summary>Normalizes a GitHub clone URL or owner/repo to the same delivery target.</summary>
internal static partial class GitHubRepoRef
{
    /// <summary>Recognizes a local alias; the path is resolved only by the operator's server configuration.</summary>
    internal static string? DeliveryTarget(string? value) => value?.Trim() is { } alias && LocalAlias().IsMatch(alias) ? alias : Parse(value);

    [GeneratedRegex(@"\Alocal:[a-z0-9][a-z0-9-]{0,49}\z", RegexOptions.NonBacktracking)]
    private static partial Regex LocalAlias();
    internal static string? Parse(string? value)
    {
        if (value?.Trim() is not { Length: > 0 and <= 170 } name) return null;
        const string prefix = "https://github.com/";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) name = name[prefix.Length..].TrimEnd('/');
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return Pattern().IsMatch(name) ? name : null;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9-]{1,39}/(?!\.{1,2}\z)[A-Za-z0-9_.-]{1,100}\z")]
    private static partial Regex Pattern();
}
