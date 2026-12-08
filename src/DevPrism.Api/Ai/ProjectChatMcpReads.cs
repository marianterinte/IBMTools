// Spec: 06_CONNECTORS_AND_SYNC, 09_CHAT_AND_ACTIONS and 12_SECURITY_AND_OPERATIONS. Explicit, transient chat reads.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Reads exactly one saved source. Provider content is neither saved in chat nor sent to IBM.</summary>
    private static Task<IResult> ReadSource(Guid projectId, Guid sessionId, Guid selectionId, DevPrismDbContext db,
        IConfiguration configuration, GitHubAuthorization github, McpSessionState sessions, ILoggerFactory logs,
        TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!await db.ChatSessions.AnyAsync(row => row.ProjectId == projectId && row.Id == sessionId, ct))
            return Results.NotFound();
        var link = await SourceSelectionEndpoints.SavedSelections(db, projectId).AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == selectionId, ct);
        if (link is null || !SourceSelection.TryRead(link.Provider, link.ScopeKey, out var source)) return Results.NotFound();

        var observation = source.Provider == SourceSelection.GitHub
            ? await ReadGitHubSource(projectId, selectionId, source, github, db, logs, clock, ct)
            : await ReadMcpSource(projectId, source, sessions, db, clock, ct);
        // A deleted source or conversation cannot receive an in-flight observation.
        if (!await SourceSelectionEndpoints.SavedSelections(db, projectId).AnyAsync(row => row.Id == selectionId, ct)
            || !await db.ChatSessions.AnyAsync(row => row.ProjectId == projectId && row.Id == sessionId, ct))
            return Results.NotFound();
        return observation;
    });

    /// <summary>Reuses the read-only GitHub board adapter, excluding hidden cards from the chat preview.</summary>
    private static async Task<IResult> ReadGitHubSource(Guid projectId, Guid selectionId, SourceSelection source,
        GitHubAuthorization auth, DevPrismDbContext db, ILoggerFactory logs, TimeProvider clock, CancellationToken ct)
    {
        var result = await GitHubProjectsEndpoints.ObserveSelection(projectId, selectionId, auth, db, logs, ct);
        if (result.Error is { } error) return error;
        var read = result.Observation!;
        if (read.Board is not { } board) return Results.Ok(Observation(source, read.Status, clock));
        var visible = board.Items.Where(item => !item.DetailsUnavailable).Take(9).ToArray();
        return Results.Ok(Observation(source, "ReadSucceeded", clock, board.Title,
            visible.Take(8).Select(item => new McpReadItem(item.Id, item.Title, item.Status, item.Url, null)).ToArray(),
            board.Truncated || visible.Length > 8, board.Items.Any(item => item.DetailsUnavailable)));
    }

    /// <summary>Reads an exact Boards item or checks the selected Figma frame through the existing approved MCP profile.</summary>
    private static async Task<IResult> ReadMcpSource(Guid projectId, SourceSelection source, McpSessionState sessions,
        DevPrismDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!sessions.Operation.Wait(0, ct)) return McpOperations.Busy();
        try
        {
            var profile = await McpProfiles.Effective(db, projectId, source.Provider, ct);
            string? blocked = !profile.Enabled ? "Disabled" : profile.Endpoint is null ? "EndpointRequired"
                : McpRemote.SelectionIssue(profile, source);
            if (blocked is not null) return Results.Ok(Observation(source, blocked, clock));
            if (sessions.Token(profile) is not { } token) return Results.Ok(Observation(source, "SignInRequired", clock));

            var read = await McpRemote.Check(profile, token, source, ct);
            if (profile != await McpProfiles.Effective(db, projectId, source.Provider, ct)) return McpProfiles.Conflict();
            sessions.Set(profile, read.Status, read.Status is "SignInRequired" or "AccessDenied" ? null : token);
            return Results.Ok(Observation(source, read.SourceStatus ?? read.Status, clock, items: read.WorkItem is { } item
                ? [new(item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Title, item.State, source.SourceUrl, item.Revision)] : []));
        }
        finally { sessions.Operation.Release(); }
    }

    /// <summary>Labels provenance and local observation time without inventing a provider revision.</summary>
    private static McpReadObservation Observation(SourceSelection source, string status, TimeProvider clock, string? title = null,
        McpReadItem[]? items = null, bool limited = false, bool hidden = false) =>
        new(source.Provider, source.SourceUrl, status, clock.GetUtcNow(), title, items ?? [], limited, hidden);

    internal sealed record McpReadObservation(string Provider, string SourceUrl, string Status, DateTimeOffset ObservedAt,
        string? Title, McpReadItem[] Items, bool Limited, bool Hidden);
    internal sealed record McpReadItem(string Id, string Title, string? State, string? Url, int? Revision);
}
