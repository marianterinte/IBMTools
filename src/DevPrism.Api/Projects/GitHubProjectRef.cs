namespace DevPrism.Api.Projects;

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>A GitHub Projects v2 identity, not a network destination supplied by the user.</summary>
internal sealed partial record GitHubProjectRef(string OwnerType, string Owner, int Number)
{
    internal const string Origin = "https://github.com";
    internal string Path => $"/{(OwnerType == "org" ? "orgs" : "users")}/{Owner}/projects/{Number.ToString(CultureInfo.InvariantCulture)}";
    internal string Url => Origin + Path;

    internal static bool TryParse(Uri uri, [NotNullWhen(true)] out GitHubProjectRef? project)
    {
        project = null;
        if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com" || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return false;
        var match = ProjectPath().Match(uri.AbsolutePath);
        if (!match.Success || !int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return false;
        project = new(match.Groups[1].Value == "orgs" ? "org" : "user", match.Groups[2].Value.ToLowerInvariant(), number);
        return true;
    }

    [GeneratedRegex(@"\A/(users|orgs)/([A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?)/projects/([1-9][0-9]{0,9})(?:/views/[1-9][0-9]{0,9})?/?\z", RegexOptions.NonBacktracking)]
    private static partial Regex ProjectPath();
}
