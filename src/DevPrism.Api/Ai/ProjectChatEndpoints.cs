// Spec: 09_CHAT_AND_ACTIONS and 11_API_AND_EVENTS. Bounded project-local reads and draft-only chat requests.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Returns typed search results and proposed feature fields. No message can create or publish a feature.</summary>
internal static partial class ProjectChatEndpoints
{
    private const int MaxMatches = 8;
    private const string IbmDraftIntent = "ai-draft";

    /// <summary>Scopes each request to an explicitly selected project.</summary>
    internal static void MapProjectChat(this RouteGroupBuilder api)
    {
        var chat = api.MapGroup("/projects/{projectId:guid}/chat");
        chat.MapPost("/messages", Send).Produces<Reply>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        MapSessions(chat);
    }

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
            var result = await Evaluate(projectId, input.Intent, text, db, ct);
            return result.Error ?? Results.Ok(result.Reply);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException) { return Unavailable(); }
    }

    /// <summary>Evaluates one explicit local action with no inferred approval or external request.</summary>
    private static async Task<(Reply? Reply, IResult? Error)> Evaluate(Guid projectId, string? intent, string text,
        DevPrismDbContext db, CancellationToken ct) => intent switch
    {
        "search" when text.Length <= 120 => (await Search(projectId, text, db, ct), null),
        "search" => (null, Invalid("text", "Enter a name or key of at most 120 characters.")),
        "draft-feature" => Draft(text),
        "model" or IbmDraftIntent => (null, Results.Problem(statusCode: 409, title: "Choose Draft a feature with IBM in a saved project chat session")),
        _ => (null, Invalid("intent", "Choose a supported chat action.")),
    };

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
    private static (Reply? Reply, IResult? Error) Draft(string text)
    {
        var separator = text.IndexOf('\n');
        var name = (separator < 0 ? text : text[..separator]).Trim();
        var details = separator < 0 ? string.Empty : text[(separator + 1)..].Trim();
        if (name.Length is 0 or > 160 || name.Any(char.IsControl) || details.Length > 2000)
            return (null, Invalid("text", "Use a title of 1–160 characters on the first line and up to 2000 characters of details."));
        return (new Reply("LocalDraft", [], false, new FeatureDraft(FeatureKey(name), name, details)), null);
    }

    /// <summary>Derives an editable ASCII key from the title, never asking a model for an internal identifier.</summary>
    private static string FeatureKey(string name)
    {
        var key = KeySeparators().Replace(name.ToLowerInvariant(), "-");
        return key[..Math.Min(key.Length, 80)].Trim('-');
    }

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.NonBacktracking)]
    private static partial Regex KeySeparators();

    private static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Local project data is unavailable");

    internal sealed record Message(string? Intent, string? Text);
    internal sealed record Match(Guid Id, string Key, string Name);
    internal sealed record FeatureDraft(string Key, string Name, string Description);
    internal sealed record ModelUsage(string ModelId, long? ElapsedMs, int? InputTokens, int? OutputTokens);
    internal sealed record Reply(string Origin, Match[] Matches, bool Truncated, FeatureDraft? Draft, ModelUsage? Model = null);
}
