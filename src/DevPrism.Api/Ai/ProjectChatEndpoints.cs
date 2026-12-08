// Spec: 09_CHAT_AND_ACTIONS and 11_API_AND_EVENTS. Bounded project-local reads and draft-only chat requests.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Features;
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
        "search" when text.Length <= 120 => (await Search(projectId, new(text, null), db, ct), null),
        "search" => (null, Invalid("text", "Enter a search term of at most 120 characters.")),
        "draft-feature" => Draft(text),
        "auto" => await RouteMessage(projectId, text, db, ct),
        "model" or IbmDraftIntent or PlanIntent or ConversationIntent => (null, Results.Problem(statusCode: 409, title: "Enable IBM AI in a saved project chat session first")),
        _ => (null, Invalid("intent", "Choose a supported chat action.")),
    };

    /// <summary>Routes supported local requests deterministically. Unknown language cannot trigger a provider call.</summary>
    private static async Task<(Reply? Reply, IResult? Error)> RouteMessage(Guid projectId, string text, DevPrismDbContext db, CancellationToken ct)
    {
        // Match Romanian and English command words without changing the case or spelling of criteria and draft content.
        var normalized = NormalizeChat(text);
        var draft = DraftIntent().Match(normalized);
        if (draft.Success && draft.Length < text.Length)
        {
            var remainder = text[draft.Length..].Trim();
            var kind = Kind(draft.Groups[1].Value) ?? FeatureRecord.Feature;
            // Treat a separate instruction about GitHub or code as a destination request, not acceptance criteria.
            var lineEnd = remainder.IndexOf('\n');
            if (lineEnd >= 0 && ActionRequest().IsMatch(remainder[(lineEnd + 1)..].TrimStart()))
                return Draft(remainder[..lineEnd].Trim().TrimEnd('?', '!'), kind);
            return Draft(remainder, kind);
        }
        if (SearchFilter(text, normalized) is { } filter)
            return (await Search(projectId, filter, db, ct), null);
        var external = ExternalIntent().IsMatch(normalized);
        var hint = external
            ? "I need a work item title to prepare an execution plan. GitHub publishing and automatic code changes are unavailable in this workspace."
            : "I couldn't match a local search or draft command. Try “arată-mi user stories despre rating” or enable IBM AI in this conversation to discuss a change in your own words.";
        return (new("Clarify", [], false, null, Guidance: hint, OfferIbmDraft: !external), null);
    }

    /// <summary>Recognizes only complete local search requests, so conversational planning can keep other text intact.</summary>
    private static RegistryFilter? SearchFilter(string text, string? normalized = null)
    {
        var list = ListIntent().Match(normalized ?? NormalizeChat(text));
        if (!list.Success) return null;
        var tail = text[list.Length..].Trim().TrimEnd('?', '.', '!').Trim();
        var criterion = Criterion().Match(tail);
        var term = criterion.Success ? criterion.Groups[1].Value.Trim() : "";
        return tail.Length == 0 || AllItems().IsMatch(tail) || criterion.Success && term.Length is > 0 and <= 120
            ? new(term, Kind(list.Groups[1].Value)) : null;
    }

    private static string NormalizeChat(string text) => text.ToLowerInvariant().Replace('ă', 'a').Replace('â', 'a').Replace('î', 'i')
        .Replace('ș', 's').Replace('ş', 's').Replace('ț', 't').Replace('ţ', 't');

    /// <summary>Returns a small saved snapshot and typed criteria for opening additional pages from the same registry.</summary>
    private static async Task<Reply> Search(Guid projectId, RegistryFilter filter, DevPrismDbContext db, CancellationToken ct)
    {
        var page = await FeatureEndpoints.SearchRegistry(db, projectId, filter.Search, filter.Kind, null, MaxMatches, ct);
        var matches = page.Items.Select(row => new Match(row.Id, row.Key, row.Name, row.Kind)).ToArray();
        return new("LocalSearch", matches, page.Truncated, null, Filter: filter);
    }

    private static string? Kind(string value) => value.StartsWith("user stor", StringComparison.Ordinal) ? FeatureRecord.UserStory
        : value.StartsWith("feature", StringComparison.Ordinal) || value.StartsWith("functionalitat", StringComparison.Ordinal) ? FeatureRecord.Feature : null;

    [GeneratedRegex(@"^(?:list|show(?: me)?|find|search for|da-mi|arata-mi|afiseaza|listeaza|gaseste(?:-mi)?|cauta)(?:\s+(?:the|all|my|toate|toti|lista|de))*\s+(feature-uri|features?|functionalitat(?:ile|i)|user stor(?:y|ies)|work items?|items|elemente(?:le)?)\b", RegexOptions.NonBacktracking)]
    private static partial Regex ListIntent();

    [GeneratedRegex(@"^(?:(?:hei|salut|hey|hi)[,\s]+)?(?:(?:poti\s+sa\s+(?:imi\s+)?|can\s+you\s+))?(?:create|draft|add|new|make|fac[iă]|fa(?:-mi)?|creaza|creeaza|adauga|vreau)(?:[ \t]+(?:a|an|new|un|o|nou|noua))*[ \t]+(feature|functionalitate|user story)\b(?:[ \t]*:[ \t]*|[ \t]+(?:named|called|numit[ae]?|denumit[ae]?)\b(?:[ \t]*:[ \t]*|[ \t]+))", RegexOptions.NonBacktracking)]
    private static partial Regex DraftIntent();

    [GeneratedRegex(@"^(?:about|matching|with|containing|named|despre|cu|care contin|pe tema|:)[ \t]+(.+)$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Criterion();

    [GeneratedRegex(@"^(?:all(?: of them)?|toate|toti)$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex AllItems();

    [GeneratedRegex(@"\b(?:github|cline|branch|pull request|publish|publica|implementeaza|implementezi|implement it|push)\b", RegexOptions.NonBacktracking)]
    private static partial Regex ExternalIntent();

    [GeneratedRegex(@"^(?:si[ \t]+|and[ \t]+)?(?:implementezi|implementeaza|implement|publish|publica|push)\b[^\r\n]*(?:\bgithub\b|\bcline\b|\bcode\b|\bcod\b|\bbranch\b)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex ActionRequest();

    /// <summary>Turns explicit title/details into a draft. It adds neither acceptance criteria nor external actions.</summary>
    private static (Reply? Reply, IResult? Error) Draft(string text, string kind = FeatureRecord.Feature)
    {
        var separator = text.IndexOf('\n');
        var name = (separator < 0 ? text : text[..separator]).Trim();
        var details = separator < 0 ? string.Empty : text[(separator + 1)..].Trim();
        if (name.Length is 0 or > 160 || name.Any(char.IsControl) || details.Length > 2000)
            return (null, Invalid("text", "Use a title of 1–160 characters on the first line and up to 2000 characters of details."));
        var key = FeatureKey(name);
        return (new Reply("LocalDraft", [], false, new FeatureDraft(key, name, details, kind)), null);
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
    internal sealed record Match(Guid Id, string Key, string Name, string? Kind = null);
    internal sealed record FeatureDraft(string Key, string Name, string Description, string? Kind = null);
    internal sealed record RegistryFilter(string Search, string? Kind);
    internal sealed record ModelUsage(string ModelId, long? ElapsedMs, int? InputTokens, int? OutputTokens);
    internal sealed record Reply(string Origin, Match[] Matches, bool Truncated, FeatureDraft? Draft, ModelUsage? Model = null,
        RegistryFilter? Filter = null, string? Guidance = null, bool OfferIbmDraft = false,
        PlanRevision? Plan = null, string? PlanningKind = null, PlanningSource[]? Context = null, bool ContextLimited = false,
        ChatSource[]? Sources = null, SourceOptions? SourceRequest = null);
}
