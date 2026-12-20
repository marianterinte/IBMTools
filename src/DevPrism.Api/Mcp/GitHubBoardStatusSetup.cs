// Spec: Documentation V2.0/01-workspace.md. Adds workflow options without replacing existing status identities.
namespace DevPrism.Api.Mcp;

using System.Text.Json;
using DevPrism.Api.Projects;

internal static partial class GitHubBoardStatus
{
    private static readonly StatusOption[] Defaults =
    [
        new(null, "Todo", "GRAY", "Ready to start"),
        new(null, "In Progress", "BLUE", "Work in progress"),
        new(null, "In Review", "PURPLE", "Ready for review"),
        new(null, "Done", "GREEN", "Work completed"),
    ];

    internal sealed record SetupResult(string Outcome, string[]? Added = null);
    private sealed record StatusOption(string? Id, string Name, string Color, string Description);

    /// <summary>Adds only reviewed options to the exact active board, retaining all existing IDs and metadata.</summary>
    internal static Task<SetupResult> AddDefaults(GitHubProjectRef board, string[] expected, McpSessionState.AccessToken grant,
        Func<CancellationToken, Task<bool>> stillSelected, CancellationToken ct) => AddDefaultsWithClient(Http, board, expected, grant, stillSelected, ct);

    /// <summary>Uses the same bounded transport and provider identity checks as a manual move.</summary>
    internal static async Task<SetupResult> AddDefaultsWithClient(HttpClient http, GitHubProjectRef board, string[] expected,
        McpSessionState.AccessToken grant, Func<CancellationToken, Task<bool>> stillSelected, CancellationToken ct)
    {
        if (!grant.CanWriteProjects) return new("WriteAccessRequired");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var token = deadline.Token;
        var writing = false;
        try
        {
            var ownerType = board.OwnerType == "org" ? "organization" : "user";
            using var lookup = await Send(http, HttpMethod.Post, Graph, grant, new
            {
                query = $$"""
                    query($owner: String!, $number: Int!) {
                      {{ownerType}}(login: $owner) { projectV2(number: $number) {
                        url closed viewerCanUpdate
                        field(name: "Status") { ... on ProjectV2SingleSelectField { id options { id name color description } } }
                      } }
                    }
                    """,
                variables = new { owner = board.Owner, number = board.Number },
            }, token);
            if (!lookup.IsSuccessStatusCode) return new(ReadFailure(lookup.StatusCode));
            var response = await Read(lookup, token);
            if (HasGraphErrors(response)) return new(GraphFailure(response));
            var project = Member(Member(Member(response, "data"), ownerType), "projectV2");
            if (!string.Equals(McpJson.Text(project, "url"), board.Url, StringComparison.OrdinalIgnoreCase)
                || Member(project, "viewerCanUpdate").ValueKind != JsonValueKind.True
                || Member(project, "closed").ValueKind != JsonValueKind.False) return new("AccessDenied");
            var field = Member(project, "field");
            if (ValidNodeId(McpJson.Text(field, "id")) is not { } fieldId || ReadOptions(field) is not { } before)
                return new("StatusUnavailable");
            if (!SameNames(before.Select(option => option.Name), expected)) return new("StatusChanged");

            var added = Defaults.Where(option => !before.Any(existing => string.Equals(existing.Name, option.Name, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (added.Length == 0) return new("Confirmed", []);
            if (before.Length + added.Length > 100) return new("StatusUnavailable");
            if (!await stillSelected(token)) return new("TrackerChanged");
            // GitHub replaces the option list. Supply original IDs, names, ordering and metadata verbatim.
            var options = before.Select(option => new Dictionary<string, string>
            {
                ["id"] = option.Id!, ["name"] = option.Name, ["color"] = option.Color, ["description"] = option.Description,
            }).Concat(added.Select(option => new Dictionary<string, string>
            {
                ["name"] = option.Name, ["color"] = option.Color, ["description"] = option.Description,
            })).ToArray();

            writing = true;
            using var update = await Send(http, HttpMethod.Post, Graph, grant, new
            {
                query = """
                    mutation($field: ID!, $options: [ProjectV2SingleSelectFieldOptionInput!]!) {
                      updateProjectV2Field(input: {fieldId: $field, singleSelectOptions: $options}) {
                        projectV2Field { ... on ProjectV2SingleSelectField { id options { id name color description } } }
                      }
                    }
                    """,
                variables = new { field = fieldId, options },
            }, token);
            if (!update.IsSuccessStatusCode) return new("Unconfirmed");
            var updated = await Read(update, token);
            if (HasGraphErrors(updated)) return new(GraphFailure(updated, "Unconfirmed"));
            var result = Member(Member(Member(updated, "data"), "updateProjectV2Field"), "projectV2Field");
            return McpJson.Text(result, "id") == fieldId && ReadOptions(result) is { } after
                && SameNames(after.Select(option => option.Name), before.Concat(added).Select(option => option.Name))
                && before.All(after.Contains)
                ? new("Confirmed", added.Select(option => option.Name).ToArray()) : new("Unconfirmed");
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or IOException or JsonException or OperationCanceledException))
        { return new(writing ? "Unconfirmed" : "Unavailable"); }
    }

    /// <summary>Rejects partial option data because the provider mutation takes the full field configuration.</summary>
    private static StatusOption[]? ReadOptions(JsonElement field)
    {
        var options = Member(field, "options");
        if (options.ValueKind != JsonValueKind.Array || options.GetArrayLength() > 100) return null;
        var result = new List<StatusOption>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options.EnumerateArray())
        {
            if (ValidNodeId(McpJson.Text(option, "id")) is not { } id || !ids.Add(id)
                || McpJson.Text(option, "name") is not { Length: > 0 and <= 128 } name
                || McpJson.Text(option, "color") is not { Length: > 0 and <= 32 } color
                || McpJson.Text(option, "description") is not { Length: <= 1024 } description) return null;
            result.Add(new(id, name, color, description));
        }
        return result.ToArray();
    }

    private static bool SameNames(IEnumerable<string> left, IEnumerable<string> right) =>
        left.Order(StringComparer.Ordinal).SequenceEqual(right.Order(StringComparer.Ordinal), StringComparer.Ordinal);
}
