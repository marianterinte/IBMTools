// Spec: Documentation V2.0/06-arhitectura-si-api.md. Scopes manual status changes to the active GitHub tracker.
namespace DevPrism.Api.Projects;

using System.Text.Json.Serialization;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;

internal static partial class ProjectTrackerEndpoints
{
    /// <summary>Updates one existing card for a Manager using the current tracker version and a write-enabled GitHub grant.</summary>
    private static async Task<IResult> MoveCard(Guid projectId, Guid version, long itemId, MoveCardInput input,
        DevPrismDbContext db, IConfiguration configuration, GitHubAuthorization auth, CancellationToken ct)
    {
        if (itemId <= 0 || !ValidStatus(input.Status) || input.ExpectedStatus is { } previous && !ValidStatus(previous)
            || input.NodeId is not null && GitHubBoardStatus.ValidNodeId(input.NodeId) is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Select a valid card and GitHub status."] });
        if (!Configured(configuration)) return Unavailable();
        if (!auth.Gate.Wait(0)) return McpOperations.Busy();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            var active = await LoadActive(projectId, db, ct);
            if (active?.Version != version || active.Provider != SourceSelection.GitHub
                || !SourceSelection.TryRead(SourceSelection.GitHub, active.ScopeKey, out var source)
                || !GitHubProjectRef.TryParse(new Uri(source.SourceUrl), out var board)) return Stale();
            if (await ProjectEndpoints.BoardGrant(projectId, board, db, auth, ct) is not { CanWriteProjects: true } grant)
                return Results.Json(new GitHubBoardStatus.Result("WriteAccessRequired"), statusCode: 403);

            var moved = await GitHubBoardStatus.Move(board, itemId, input.NodeId, input.ExpectedStatus, input.Status!, grant,
                async check => await LoadActive(projectId, db, check) == active
                    && await ProjectEndpoints.BoardGrant(projectId, board, db, auth, check) == grant, ct);
            return Results.Json(moved, statusCode: moved.Outcome switch
            {
                "Confirmed" => 200,
                "WriteAccessRequired" or "AccessDenied" => 403,
                "ItemUnavailable" => 404,
                "StatusChanged" or "StatusUnavailable" or "TrackerChanged" => 409,
                "RateLimited" => 429,
                _ => 502,
            });
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
        finally { auth.Gate.Release(); }
    }

    /// <summary>Accepts the exact provider label rather than normalizing the write target.</summary>
    private static bool ValidStatus(string? name) => name is { Length: > 0 and <= 128 }
        && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);

    /// <summary>Adds the reviewed standard statuses for a Manager without moving any cards.</summary>
    private static async Task<IResult> AddBoardStatuses(Guid projectId, Guid version, AddStatusesInput input,
        DevPrismDbContext db, IConfiguration configuration, GitHubAuthorization auth, CancellationToken ct)
    {
        if (input.ExpectedStatuses is not { Length: <= 100 } expected || expected.Any(status => !ValidStatus(status)))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["expectedStatuses"] = ["Reload the board and review its statuses."] });
        if (!Configured(configuration)) return Unavailable();
        if (!auth.Gate.Wait(0)) return McpOperations.Busy();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            var active = await LoadActive(projectId, db, ct);
            if (active?.Version != version || active.Provider != SourceSelection.GitHub
                || !SourceSelection.TryRead(SourceSelection.GitHub, active.ScopeKey, out var source)
                || !GitHubProjectRef.TryParse(new Uri(source.SourceUrl), out var board)) return Stale();
            if (await ProjectEndpoints.BoardGrant(projectId, board, db, auth, ct) is not { CanWriteProjects: true } grant)
                return Results.Json(new GitHubBoardStatus.SetupResult("WriteAccessRequired"), statusCode: 403);

            var result = await GitHubBoardStatus.AddDefaults(board, expected, grant,
                async check => await LoadActive(projectId, db, check) == active
                    && await ProjectEndpoints.BoardGrant(projectId, board, db, auth, check) == grant, ct);
            return Results.Json(result, statusCode: result.Outcome switch
            {
                "Confirmed" => 200,
                "WriteAccessRequired" or "AccessDenied" => 403,
                "StatusChanged" or "StatusUnavailable" or "TrackerChanged" => 409,
                "RateLimited" => 429,
                _ => 502,
            });
        }
        catch (Exception error) when (DatabaseError(error)) { return Unavailable(); }
        finally { auth.Gate.Release(); }
    }

    internal sealed record AddStatusesInput(string[]? ExpectedStatuses);
    internal sealed record MoveCardInput([property: JsonRequired] string? ExpectedStatus, string? Status, string? NodeId);
}
