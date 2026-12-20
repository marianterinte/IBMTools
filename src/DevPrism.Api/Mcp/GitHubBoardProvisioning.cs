// ADR-42. Provisions a GitHub Projects v2 board linked to the newly verified private repository.
namespace DevPrism.Api.Mcp;

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DevPrism.Api.Projects;

internal static partial class GitHubBoardProvisioning
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 128 * 1024 };

    internal sealed record Board(string NodeId, GitHubProjectRef Reference, int? ViewNumber, bool HasReviewStatus)
    {
        internal string? ViewUrl => ViewNumber is int number ? $"{Reference.Url}/views/{number.ToString(CultureInfo.InvariantCulture)}" : null;
    }

    /// <summary>Creates the project once and requests a Kanban view on the confirmed private project.</summary>
    internal static async Task<bool> Create(GitHubRepositoryProvisioning.GitHubAccount account, string repository, string repositoryId,
        string title, Guid operation, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var response = await Send("""
            mutation($input: CreateProjectV2Input!) {
              createProjectV2(input: $input) {
                projectV2 {
                  id url title public closed
                  repositories(first: 10) { nodes { nameWithOwner } }
                  views(first: 10) { nodes { layout number } }
                  field(name: "Status") { ... on ProjectV2SingleSelectField { id options { id name color description } } }
                }
              }
            }
            """, new { input = new { ownerId = account.NodeId, repositoryId, title, clientMutationId = operation.ToString("D") } }, grant, ct);
        var project = Child(Child(response.Data, "createProjectV2"), "projectV2");
        var board = ParseBoard(project, account.Login, repository, title);
        if (board is null) return response.Denied;
        if (board.ViewNumber is null)
            await Send("""
                mutation($id: ID!) {
                  createProjectV2View(input: { projectId: $id, name: "Board", layout: BOARD_LAYOUT }) { projectV2View { id } }
                }
                """, new { id = board.NodeId }, grant, ct);
        await TryAddReviewStatus(project, grant, ct);
        return false;
    }

    /// <summary>Adds the delivery review column to the new project's Status field while preserving GitHub's option IDs.</summary>
    private static async Task TryAddReviewStatus(JsonElement project, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var field = Child(project, "field");
        var options = Child(field, "options");
        if (McpJson.Text(field, "id") is not { Length: > 0 and <= 256 } fieldId || options.ValueKind != JsonValueKind.Array
            || options.GetArrayLength() is < 1 or > 20) return;

        var updated = new List<StatusOption>();
        foreach (var option in options.EnumerateArray())
        {
            if (McpJson.Text(option, "id") is not { Length: > 0 and <= 256 } id
                || McpJson.Text(option, "name") is not { Length: > 0 } name
                || McpJson.Text(option, "color") is not { Length: > 0 } color
                || McpJson.Text(option, "description") is not { } description) return;
            if (string.Equals(name, "In Review", StringComparison.OrdinalIgnoreCase)) return;
            updated.Add(new(id, name, color, description));
        }

        var done = updated.FindIndex(option => string.Equals(option.Name, "Done", StringComparison.OrdinalIgnoreCase));
        updated.Insert(done >= 0 ? done : updated.Count, new(null, "In Review", "PURPLE", "Ready for review"));
        await Send("""
            mutation($field: ID!, $options: [ProjectV2SingleSelectFieldOptionInput!]!) {
              updateProjectV2Field(input: { fieldId: $field, singleSelectOptions: $options }) {
                projectV2Field { ... on ProjectV2SingleSelectField { id } }
              }
            }
            """, new { field = fieldId, options = updated }, grant, ct);
    }

    private sealed record StatusOption(string? Id, string Name, string Color, string Description);

    /// <summary>Recovers only a unique private project matching the journalled title, account and repository.</summary>
    internal static async Task<Board?> Verify(string owner, string repository, string title, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        if (GitHubRepoRef.Parse(repository) != repository || !grant.CanWriteProjects) return null;
        var name = repository.Split('/')[1];
        var response = await Send("""
            query($owner: String!, $name: String!) {
              viewer { login }
              repository(owner: $owner, name: $name) {
                nameWithOwner isPrivate
                projectsV2(first: 20) {
                  pageInfo { hasNextPage }
                  nodes {
                    id url title public closed
                    repositories(first: 10) { nodes { nameWithOwner } }
                    views(first: 10) { nodes { layout number } }
                    field(name: "Status") { ... on ProjectV2SingleSelectField { options { name } } }
                  }
                }
              }
            }
            """, new { owner, name }, grant, ct);
        var viewer = Child(response.Data, "viewer");
        var repo = Child(response.Data, "repository");
        if (!string.Equals(McpJson.Text(viewer, "login"), owner, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(McpJson.Text(repo, "nameWithOwner"), repository, StringComparison.OrdinalIgnoreCase)
            || Child(repo, "isPrivate").ValueKind != JsonValueKind.True
            || Child(Child(Child(repo, "projectsV2"), "pageInfo"), "hasNextPage").ValueKind != JsonValueKind.False)
            return null;
        var matches = Nodes(repo, "projectsV2").Select(item => ParseBoard(item, owner, repository, title)).OfType<Board>().Take(2).ToArray();
        return matches is [var board] ? board : null;
    }

    private static Board? ParseBoard(JsonElement value, string owner, string repository, string title)
    {
        if (McpJson.Text(value, "title") != title || McpJson.Text(value, "id") is not { Length: > 0 and <= 256 } id
            || Child(value, "public").ValueKind != JsonValueKind.False || Child(value, "closed").ValueKind != JsonValueKind.False
            || !Uri.TryCreate(McpJson.Text(value, "url"), UriKind.Absolute, out var url)
            || !GitHubProjectRef.TryParse(url, out var project) || project.OwnerType != "user"
            || !string.Equals(project.Owner, owner, StringComparison.OrdinalIgnoreCase)
            || !Nodes(value, "repositories").Any(repo => string.Equals(McpJson.Text(repo, "nameWithOwner"), repository, StringComparison.OrdinalIgnoreCase)))
            return null;
        var viewNumber = Nodes(value, "views").Where(view => McpJson.Text(view, "layout") == "BOARD_LAYOUT")
            .Select(view => Child(view, "number")).FirstOrDefault(number => number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var n) && n > 0);
        var options = Child(Child(value, "field"), "options");
        var hasReview = options.ValueKind == JsonValueKind.Array
            && options.EnumerateArray().Any(option => string.Equals(McpJson.Text(option, "name"), "In Review", StringComparison.OrdinalIgnoreCase));
        return new(id, project, viewNumber.ValueKind == JsonValueKind.Number ? viewNumber.GetInt32() : null, hasReview);
    }

    private static JsonElement Child(JsonElement node, string property) => McpJson.Property(node, property, out var value) ? value : default;

    private static IEnumerable<JsonElement> Nodes(JsonElement node, string connection)
    {
        var nodes = Child(Child(node, connection), "nodes");
        return nodes.ValueKind == JsonValueKind.Array ? nodes.EnumerateArray() : [];
    }

    private static async Task<(JsonElement Data, bool Denied)> Send(string query, object variables, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.github.com/graphql") { Content = JsonContent.Create(new { query, variables }) };
            request.Headers.UserAgent.ParseAdd("DevPrism/1.0");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant.Value);
            using var response = await Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return (default, response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct), new JsonDocumentOptions { MaxDepth = 24 });
            var errors = Child(json.RootElement, "errors");
            var denied = errors.ValueKind == JsonValueKind.Array && errors.EnumerateArray().Any(error =>
                McpJson.Text(error, "type") is "FORBIDDEN" or "INSUFFICIENT_SCOPES");
            return (McpJson.Property(json.RootElement, "data", out var data) ? data.Clone() : default, denied);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (OperationCanceledException or HttpRequestException or JsonException))
        { return default; }
    }
}
