// ADR-44. Provider-specific checks and deletion for explicitly reviewed provisioning resources.
namespace DevPrism.Api.Mcp;

using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using DevPrism.Api.Projects;

internal sealed record CleanupObservation(string Status, string? Identity = null, string? Revision = null);

internal static partial class GitHubRepositoryProvisioning
{
    /// <summary>Checks the original provisioning marker, owner and the repository's immutable identity.</summary>
    internal static async Task<CleanupObservation> InspectDeletion(string repo, Guid project, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var (status, data) = await Send(HttpMethod.Get, "/repos/" + repo, grant, null, ct);
        if (status == HttpStatusCode.NotFound) return new("Missing");
        if (status != HttpStatusCode.OK) return new("Unavailable");
        if (!Matches(data, repo, project) || McpJson.Text(data, "node_id") is not { Length: > 0 and <= 256 } id)
            return new("IdentityChanged");
        return McpJson.Property(data, "permissions", out var permissions) && McpJson.Property(permissions, "admin", out var admin)
            && admin.ValueKind == JsonValueKind.True ? new("Ready", id, McpJson.Text(data, "pushed_at")) : new("PermissionRequired");
    }

    internal static async Task<string> DeleteProvisioned(string repo, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var (status, _) = await Send(HttpMethod.Delete, "/repos/" + repo, grant, null, ct);
        return status == HttpStatusCode.NoContent ? "Deleted" : CleanupDeleteStatus(status);
    }

    internal static string CleanupDeleteStatus(HttpStatusCode status) => status is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden
        or HttpStatusCode.Unauthorized or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity ? "Rejected" : "Unconfirmed";
}

internal static partial class GitHubBoardProvisioning
{
    /// <summary>Uses the saved personal project number even after the repository link has been removed.</summary>
    internal static async Task<CleanupObservation> InspectDeletion(GitHubProjectRef reference, string title, string repo, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var (data, denied) = await Send("""
            query($number: Int!) { viewer { projectV2(number: $number) {
              id url title public viewerCanUpdate updatedAt repositories(first: 10) { nodes { nameWithOwner } pageInfo { hasNextPage } }
            } } }
            """, new { number = reference.Number }, grant, ct);
        if (denied) return new("PermissionRequired");
        var viewer = Child(data, "viewer");
        var board = Child(viewer, "projectV2");
        if (board.ValueKind == JsonValueKind.Null) return new("Missing");
        if (board.ValueKind != JsonValueKind.Object) return new("Unavailable");
        var repositories = Child(board, "repositories");
        if (McpJson.Text(board, "title") != title || McpJson.Text(board, "url") != reference.Url
            || Child(board, "public").ValueKind != JsonValueKind.False
            || Child(Child(repositories, "pageInfo"), "hasNextPage").ValueKind != JsonValueKind.False
            || Nodes(board, "repositories").Any(link => !string.Equals(McpJson.Text(link, "nameWithOwner"), repo, StringComparison.OrdinalIgnoreCase))
            || McpJson.Text(board, "id") is not { Length: > 0 and <= 256 } id) return new("IdentityChanged");
        return Child(board, "viewerCanUpdate").ValueKind == JsonValueKind.True ? new("Ready", id, McpJson.Text(board, "updatedAt")) : new("PermissionRequired");
    }

    internal static async Task<string> DeleteProvisioned(string id, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var (data, denied) = await Send("""
            mutation($id: ID!, $receipt: String!) {
              deleteProjectV2(input: { projectId: $id, clientMutationId: $receipt }) { clientMutationId }
            }
            """, new { id, receipt = id }, grant, ct);
        return McpJson.Text(Child(data, "deleteProjectV2"), "clientMutationId") == id ? "Deleted" : denied ? "Rejected" : "Unconfirmed";
    }
}

internal static partial class PenpotLocal
{
    /// <summary>Resolves the saved ID inside the approved editable team, including Penpot's recoverable deletion state.</summary>
    internal static async Task<CleanupObservation> InspectDeletion(Guid team, Guid project, string title, string token, CancellationToken ct)
    {
        if (await EditableTeams(token, ct) is not { } teams || !teams.Any(item => item.Id == team)) return new("PermissionRequired");
        var (status, projects) = await Read("get-projects", new { teamId = team }, token, ct, array: true);
        if (status != "Ready") return new("Unavailable");
        foreach (var item in projects.EnumerateArray())
        {
            if (!Guid.TryParse(McpJson.Text(item, "id"), out var id) || id != project) continue;
            if (McpJson.Text(item, "name") != title || !McpJson.Property(item, "isDefault", out var isDefault)
                || isDefault.ValueKind != JsonValueKind.False) return new("IdentityChanged");
            if (McpJson.Property(item, "deletedAt", out var deleted) && deleted.ValueKind == JsonValueKind.String) return new("Missing");
            return new("Ready", id.ToString("D"), McpJson.Text(item, "modifiedAt"));
        }
        return new("Missing");
    }

    internal static async Task<string> DeleteProvisioned(Guid project, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, SourceSelection.PenpotOrigin + "/api/rpc/command/delete-project")
        { Content = JsonContent.Create(new { id = project }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        return response.IsSuccessStatusCode ? "Accepted" : GitHubRepositoryProvisioning.CleanupDeleteStatus(response.StatusCode);
    }
}

internal static partial class GrafanaFolderProvisioning
{
    /// <summary>Checks the original folder UID and title, exact organization, and the folder deletion scope.</summary>
    internal static async Task<CleanupObservation> InspectDeletion(string uid, string title, long org, string token, CancellationToken ct)
    {
        var (orgStatus, organization) = await Send(HttpMethod.Get, "/api/org", token, null, ct);
        if (orgStatus != HttpStatusCode.OK || !McpJson.Property(organization, "id", out var id)
            || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || number != org) return new("PermissionRequired");
        var (status, folder) = await Send(HttpMethod.Get, "/api/folders/" + uid, token, null, ct);
        if (status == HttpStatusCode.NotFound) return new("Missing");
        if (status != HttpStatusCode.OK) return new("Unavailable");
        if (McpJson.Text(folder, "uid") != uid || McpJson.Text(folder, "title") != title
            || !string.IsNullOrEmpty(McpJson.Text(folder, "parentUid"))) return new("IdentityChanged");
        var (permissionsStatus, permissions) = await Send(HttpMethod.Get, "/api/access-control/user/permissions", token, null, ct);
        if (permissionsStatus != HttpStatusCode.OK || !McpJson.Property(permissions, "folders:delete", out var scopes)
            || scopes.ValueKind != JsonValueKind.Array || !scopes.EnumerateArray().Any(scope => scope.ValueKind == JsonValueKind.String
                && (scope.GetString() is "*" or "folders:*" or "folders:uid:*" || scope.GetString() == "folders:uid:" + uid)))
            return new("PermissionRequired");
        var revision = McpJson.Property(folder, "version", out var version) && version.ValueKind == JsonValueKind.Number
            ? version.GetRawText() : McpJson.Text(folder, "updated");
        return new("Ready", uid, revision);
    }

    internal static async Task<string> DeleteProvisioned(string uid, string token, CancellationToken ct)
    {
        var (status, _) = await Send(HttpMethod.Delete, "/api/folders/" + uid, token, null, ct);
        return status is HttpStatusCode.OK or HttpStatusCode.NoContent ? "Accepted" : GitHubRepositoryProvisioning.CleanupDeleteStatus(status);
    }
}
