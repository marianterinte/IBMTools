// ADR-42. Provisions one folder in an editable team using the installed Penpot 2.20 RPC contract.
namespace DevPrism.Api.Mcp;

using System.Text.Json;
using DevPrism.Api.Projects;

internal static partial class PenpotLocal
{
    internal sealed record DesignTeam(Guid Id, string Name);

    /// <summary>Lists only teams whose provider permissions allow project creation.</summary>
    internal static async Task<DesignTeam[]?> EditableTeams(string token, CancellationToken ct)
    {
        var (status, teams) = await Read("get-teams", new { }, token, ct, array: true);
        if (status != "Ready" || teams.ValueKind != JsonValueKind.Array) return null;
        return teams.EnumerateArray().Where(team => McpJson.Property(team, "permissions", out var permissions)
            && McpJson.Property(permissions, "canEdit", out var edit) && edit.ValueKind == JsonValueKind.True)
            .Select(team => Guid.TryParse(McpJson.Text(team, "id"), out var id) && id != Guid.Empty
                && McpJson.Text(team, "name") is { Length: > 0 and <= 250 } name && !name.Any(char.IsControl) ? new DesignTeam(id, name) : null)
            .OfType<DesignTeam>().Take(100).ToArray();
    }

    internal static async Task<bool> CreateDesignProject(Guid team, string name, string token, CancellationToken ct)
    {
        var (status, _) = await Read("create-project", new { teamId = team, name }, token, ct);
        return status is "SignInRequired" or "NotAccessible" or "RateLimited";
    }

    /// <summary>Looks up the original unique name in the same team without repeating creation.</summary>
    internal static async Task<Guid?> VerifyDesignProject(Guid team, string name, string token, CancellationToken ct)
    {
        var (status, projects) = await Read("get-projects", new { teamId = team }, token, ct, array: true);
        if (status != "Ready" || projects.ValueKind != JsonValueKind.Array) return null;
        var ids = projects.EnumerateArray().Where(project => McpJson.Text(project, "name") == name
                && (!McpJson.Property(project, "deletedAt", out var deleted) || deleted.ValueKind == JsonValueKind.Null))
            .Select(project => Guid.TryParse(McpJson.Text(project, "id"), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).Take(2).ToArray();
        return ids is [var verified] ? verified : null;
    }

    internal static string DesignProjectUrl(Guid team, Guid project) =>
        $"{SourceSelection.PenpotOrigin}/?screen=dashboard-files&team-id={team:D}&project-id={project:D}";

    internal static async Task CreateDesignFile(Guid project, string name, string token, CancellationToken ct) =>
        await Read("create-file", new { projectId = project, name }, token, ct);

    internal static async Task<(string Status, Guid? File)> FindDesignFile(Guid project, string name, string token, CancellationToken ct)
    {
        var (status, files) = await Read("get-project-files", new { projectId = project }, token, ct, array: true);
        if (status != "Ready") return (status, null);
        var matches = files.EnumerateArray().Where(item => McpJson.Text(item, "name") == name)
            .Select(item => Guid.TryParse(McpJson.Text(item, "id"), out var id) ? id : Guid.Empty).Take(2).ToArray();
        return matches switch
        {
            [] => ("Missing", null),
            [var id] when id != Guid.Empty => ("Ready", id),
            _ => ("Unverified", null),
        };
    }

    internal static string DesignFileUrl(Guid team, Guid file) =>
        $"{SourceSelection.PenpotOrigin}/?screen=workspace&file-id={file:D}&team-id={team:D}";

    internal static async Task<bool> DesignProjectContainsFile(Guid project, Guid file, string token, CancellationToken ct)
    {
        var (status, files) = await Read("get-project-files", new { projectId = project }, token, ct, array: true);
        return status == "Ready" && files.EnumerateArray().Any(item => Guid.TryParse(McpJson.Text(item, "id"), out var id) && id == file);
    }
}
