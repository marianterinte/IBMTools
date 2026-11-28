// Spec: 09_CHAT_AND_ACTIONS and 11_API_AND_EVENTS. Bounded project-local reads and draft-only chat requests.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Returns typed local results while inference is blocked. No message can create or publish a feature.</summary>
internal static partial class ProjectChatEndpoints
{
    private const int MaxMatches = 8;

    /// <summary>Scopes each request to an explicitly selected project.</summary>
    internal static void MapProjectChat(this RouteGroupBuilder api) =>
        api.MapPost("/projects/{projectId:guid}/chat/messages", Send).Produces<Reply>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);

    /// <summary>Runs an explicit local feature search or prepares editable fields without changing project data.</summary>
    private static async Task<IResult> Send(Guid projectId, Message input, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"))) return Unavailable();
        var text = input.Text?.Trim();
        if (text is not { Length: > 0 and <= 2200 } || text.Contains('\0'))
            return Invalid("text", "Enter a message of at most 2200 characters.");
        try
        {
            if (!await db.Projects.AnyAsync(row => row.Id == projectId && row.OwnerId == LocalWorkspace.OperatorId, ct))
                return Results.NotFound();
            return input.Intent switch
            {
                "search" when text.Length <= 120 => Results.Ok(await Search(projectId, text, db, ct)),
                "search" => Invalid("text", "Enter a name or key of at most 120 characters."),
                "draft-feature" => Draft(text),
                "model" => Results.Problem(statusCode: 409, title: "AI inference is unavailable until an approved provider is verified"),
                _ => Invalid("intent", "Choose a supported chat action."),
            };
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException) { return Unavailable(); }
    }

    /// <summary>Returns existing references from only this project; only name and key are searched.</summary>
    private static async Task<Reply> Search(Guid projectId, string query, DevPrismDbContext db, CancellationToken ct)
    {
        var term = query.ToLowerInvariant();
        var matches = await db.Features.AsNoTracking().Where(row => row.ProjectId == projectId
                && (row.Key.Contains(term) || row.Name.ToLower().Contains(term)))
            .OrderBy(row => row.Key).Select(row => new Match(row.Id, row.Key, row.Name)).Take(MaxMatches + 1).ToArrayAsync(ct);
        return new("LocalSearch", matches.Take(MaxMatches).ToArray(), matches.Length > MaxMatches, null);
    }

    /// <summary>Turns explicit title/details into a draft. It adds neither acceptance criteria nor external actions.</summary>
    private static IResult Draft(string text)
    {
        var separator = text.IndexOf('\n');
        var name = (separator < 0 ? text : text[..separator]).Trim();
        var details = separator < 0 ? string.Empty : text[(separator + 1)..].Trim();
        if (name.Length is 0 or > 160 || name.Any(char.IsControl) || details.Length > 2000)
            return Invalid("text", "Use a title of 1–160 characters on the first line and up to 2000 characters of details.");
        var key = KeySeparators().Replace(name.ToLowerInvariant(), "-");
        key = key[..Math.Min(key.Length, 80)].Trim('-');
        return Results.Ok(new Reply("LocalDraft", [], false, new FeatureDraft(key, name, details)));
    }

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.NonBacktracking)]
    private static partial Regex KeySeparators();

    private static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Local project data is unavailable");

    internal sealed record Message(string? Intent, string? Text);
    internal sealed record Match(Guid Id, string Key, string Name);
    internal sealed record FeatureDraft(string Key, string Name, string Description);
    internal sealed record Reply(string Origin, Match[] Matches, bool Truncated, FeatureDraft? Draft);
}
