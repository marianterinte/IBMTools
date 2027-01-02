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
        chat.MapPost("/messages", Send).AllowProjectMember().Produces<Reply>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        chat.MapPost("/evidence/check", InspectEvidence).AllowProjectMember().Produces<EvidenceSource[]>().ProducesValidationProblem().Produces(404).ProducesProblem(503);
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
            if (!await WorkspaceAccess.Visible(db).AnyAsync(row => row.Id == projectId, ct))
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
        "draft-feature" or IbmDraftIntent or PlanIntent => (null, UseFeatureWizard(projectId)),
        "auto" => await RouteMessage(projectId, text, db, ct),
        "model" or ConversationIntent => (null, Results.Problem(statusCode: 409, title: "Enable IBM AI in a saved project chat session first")),
        _ => (null, Invalid("intent", "Choose a supported chat action.")),
    };

    /// <summary>Routes supported local requests deterministically. Unknown language cannot trigger a provider call.</summary>
    private static async Task<(Reply? Reply, IResult? Error)> RouteMessage(Guid projectId, string text, DevPrismDbContext db, CancellationToken ct)
    {
        // Match Romanian and English command words without changing the case or spelling of criteria and draft content.
        var normalized = NormalizeChat(text);
        if (CreatesWork(normalized)) return (WizardHandoff(projectId), null);
        if (SearchFilter(text, normalized) is { } filter)
            return (await Search(projectId, filter, db, ct), null);
        return (new("Clarify", [], false, null, Guidance: "Try “arată-mi user stories despre rating” or ask about your project in a saved conversation."), null);
    }

    /// <summary>Recognizes explicit creation requests without routing questions about how Prism works into execution.</summary>
    private static bool CreatesWork(string normalized) => CreateWorkIntent().IsMatch(normalized);

    /// <summary>Points retired explicit draft clients to the project wizard.</summary>
    private static IResult UseFeatureWizard(Guid projectId) => Results.Problem(statusCode: 409,
        title: "Use New feature to create or implement work.", extensions: new Dictionary<string, object?>
        { ["wizardUrl"] = $"/projects/{projectId:D}/features/new" });

    /// <summary>Returns a local, informational handoff without creating any work or calling the model.</summary>
    private static Reply WizardHandoff(Guid projectId) => new("WizardHandoff", [], false, null,
        Guidance: "Use New feature to create or implement work. Ask Prism answers questions about this workspace.",
        WizardUrl: $"/projects/{projectId:D}/features/new");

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

    [GeneratedRegex(@"^(?:(?:hei|salut|hey|hi)[,\s]+)?(?:(?:te rog(?: sa)?|please|poti sa(?: imi)?|can you|vreau sa)\s+)?(?:create|draft|add|make|implement|faci|fa(?:-mi)?|creaza|creeaza|creezi|adaug|adauga|adaugi|implementeaza|implementez|implementezi|vreau)(?:[ \t]+(?:a|an|this|the|new|un|o|nou|noua|acest|aceasta))*[ \t]+(?:feature|functionalitate|user story|work item|issue|pull request)\b", RegexOptions.NonBacktracking)]
    private static partial Regex CreateWorkIntent();

    [GeneratedRegex(@"^(?:about|matching|with|containing|named|despre|cu|care contin|pe tema|:)[ \t]+(.+)$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Criterion();

    [GeneratedRegex(@"^(?:all(?: of them)?|toate|toti)$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex AllItems();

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
        ChatSource[]? Sources = null, SourceOptions? SourceRequest = null, string? WizardUrl = null,
        bool VerifiedSources = false, EvidenceSource[]? Evidence = null, Guid? FocusFeatureId = null,
        Guid? RequestedFeatureId = null, MonitoringQuestion? Monitoring = null);
}
