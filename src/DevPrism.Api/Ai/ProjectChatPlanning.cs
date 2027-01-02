// Spec: 07_PROJECT_BRAIN and 09_CHAT_AND_ACTIONS. Project-scoped AI planning and exact local approval.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Features;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private const string PlanIntent = "ai-plan";
    private const string ConversationIntent = "ai-chat";
    private const int MaxConversationExchanges = 12;
    private const int MaxConversationHistoryChars = 16_000;
    private const string PlaybookVersion = "software-delivery-v1";
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "this", "that", "please", "feature", "story", "user", "want", "would", "like", "new", "add",
        "can", "should", "could", "implement", "create", "with", "from", "after", "before", "make", "for",
        "vreau", "pentru", "poti", "poți", "putem", "care", "adaug", "adaugă", "creeaza", "creează", "numit",
        "nou", "noua", "nouă", "facem", "este", "intr-un", "într-un", "din", "faci",
    };

    /// <summary>Answers from the local registry or explicitly approved, project-scoped evidence. No action tools.</summary>
    private static async Task<IResult> SaveAskTurn(Guid projectId, Guid sessionId, PostTurn input, string expectedModel, string text,
        DevPrismDbContext db, IbmProfiles profiles, OpenCodeModelProbe probe, TimeProvider clock, GitHubRepoReader repos,
        DotNetReactBootstrap runner, GitHubAuthorization github, ILoggerFactory logs, CancellationToken ct, FeatureRecord? focus, int count)
    {
        var evidence = input.VerifySources ? await CollectEvidence(projectId, focus is null ? text : $"{focus.Name} {text}", db, repos, runner, github, logs, ct, focus) : null;
        var focused = focus is null || evidence is not null ? null : await ReadAskFeatureFacts(focus, verify: false, runner, db, ct);
        var local = evidence is null && focused is null ? await ReadPlanningContext(projectId, db, null, text, ct) : new PlanningContext([], []);
        var delivery = evidence is null && focused is null ? await ReadAskDeliveryFacts(projectId, local.Sources, db, ct) : [];
        var facts = evidence?.Facts ?? (focused is null ? [.. local.Facts, .. delivery]
            : focused.Select(row => new PlanningFact(row.Status, row.Url ?? row.Label, null,
                row.Label + ": " + row.Detail + (row.Revision is null ? "" : " Revision: " + row.Revision))).ToArray());
        var sources = evidence?.Sources ?? focused ?? local.Facts.Concat(delivery).Select(fact => new EvidenceSource(
            fact.Kind == "approved-decision" ? "Decizie aprobată" : fact.Kind == "local-delivery" ? "Verificări înregistrate" : "Înregistrare Prism",
            "recorded", fact.Summary, fact.Label, fact.Revision?.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        Task<IResult> Fallback(string reason) => PersistTurn(projectId, sessionId, input, text, db, clock,
            new("FeatureFacts", [], false, null, Guidance: reason, VerifiedSources: input.VerifySources, Evidence: sources,
                FocusFeatureId: focus?.Id, RequestedFeatureId: input.FocusFeatureId), ct, count);

        if (facts.Length == 0 || !sources.Any(source => source.Status is "read" or "recorded"))
            return await Fallback("Nu am găsit dovezi suficiente în proiect. La ce feature sau comportament te referi? Poți folosi numele, cheia sau o descriere scurtă.");
        if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile)
            return await Fallback("Profilul IBM nu este disponibil. Dovezile pe care le-am putut citi sunt mai jos.");
        var profileState = profile.PrepareTest(out var credential);
        if (credential is null) return await Fallback($"IBM nu este disponibil ({profileState}). Dovezile pe care le-am putut citi sunt mai jos.");
        if (credential.ModelId != expectedModel) return PlanningProblem(TestState.ModelChanged);
        if (Sensitive(text, credential.ApiKey)) return DraftProblem(TestState.SensitiveInput);
        // Keep legacy eligible exchanges; current answers contain snapshots and are not sent back as evidence.
        var recent = await db.ChatTurns.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId
                && row.Position <= count && row.Intent == ConversationIntent
                && EF.Functions.JsonContains(row.ReplyJson, """{"Origin":"IbmConversation"}""")
                && !EF.Functions.JsonContains(row.ReplyJson, """{"VerifiedSources":true}""")
                && (EF.Functions.JsonContains(row.ReplyJson, """{"Evidence":null}""") || !EF.Functions.JsonExists(row.ReplyJson, "Evidence"))
                && (EF.Functions.JsonContains(row.ReplyJson, """{"SourceRequest":null}""")
                     || !EF.Functions.JsonExists(row.ReplyJson, "SourceRequest"))
                && (EF.Functions.JsonContains(row.ReplyJson, """{"Context":null}""")
                     || !EF.Functions.JsonExists(row.ReplyJson, "Context")))
                .OrderByDescending(row => row.Position).Take(MaxConversationExchanges + 1).ToArrayAsync(ct);
        var (history, limited) = ConversationHistory(recent);
        var conversation = await probe.Converse(profile, expectedModel, text, history, ct, facts, verifySources: true,
            attribution: new(projectId, "Ask Prism", focus?.Id, input.RequestId));
        if (conversation is not { State: TestState.Succeeded, Answer: { } response, ModelId: { } model })
        {
            if (conversation.State is TestState.ModelChanged or TestState.SensitiveInput or TestState.UsageUnavailable)
                return PlanningProblem(conversation.State, conversation: true);
            return await Fallback($"IBM nu a produs un răspuns verificabil ({conversation.State}). Dovezile disponibile sunt mai jos.");
        }
        var reply = new Reply("IbmConversation", [], false, null, new(model, conversation.ElapsedMs, conversation.InputTokens, conversation.OutputTokens),
            Guidance: response.Message, ContextLimited: limited || local.Limited, VerifiedSources: input.VerifySources, Evidence: sources,
            FocusFeatureId: focus?.Id, RequestedFeatureId: input.FocusFeatureId);
        return await PersistTurn(projectId, sessionId, input, text, db, clock, reply, ct, count);
    }

    /// <summary>Adds only recorded check summaries for local feature matches, without reading GitHub or transmitting logs and diffs.</summary>
    private static async Task<PlanningFact[]> ReadAskDeliveryFacts(Guid projectId, PlanningSource[] context,
        DevPrismDbContext db, CancellationToken ct)
    {
        var features = context.Where(source => source.Kind == "work-item").ToDictionary(source => source.FeatureId);
        if (features.Count == 0) return [];
        var ids = features.Keys.ToArray();
        var records = await db.FeatureDeliveryPlans.AsNoTracking()
            .Where(row => row.ProjectId == projectId && row.FeatureId.HasValue && ids.Contains(row.FeatureId.Value))
            .Select(row => new { FeatureId = row.FeatureId!.Value, row.State, row.Evidence }).ToArrayAsync(ct);
        return records.Select(row =>
        {
            var evidence = row.Evidence is null ? null : JsonSerializer.Deserialize<WizardEvidence>(row.Evidence);
            var summary = evidence is null ? "No automated checks recorded yet." : $"{evidence.Run.Status}: {evidence.Run.Message}";
            if (GitHubRepoReader.ValidCommit(evidence?.Run.Commit)) summary += $" Tested commit: {evidence!.Run.Commit}.";
            return new PlanningFact("local-delivery", $"/projects/{projectId:D}/features/{row.FeatureId:D}?tab=delivery", null,
                $"Last recorded Prism state: {row.State}. {summary} This is not a current GitHub observation.");
        }).ToArray();
    }

    /// <summary>Keeps a contiguous recent window so a follow-up does not receive older turns with gaps in between.</summary>
    private static (PlanningExchange[] Exchanges, bool Limited) ConversationHistory(ProjectChatTurnRecord[] newestFirst)
    {
        var exchanges = new List<PlanningExchange>(MaxConversationExchanges);
        var remaining = MaxConversationHistoryChars;
        foreach (var row in newestFirst.Take(MaxConversationExchanges))
        {
            var answer = ToTurn(row).Reply.Guidance ?? "";
            var length = row.Text.Length + answer.Length;
            if (length > remaining) break;
            exchanges.Add(new(row.Text, answer));
            remaining -= length;
        }
        exchanges.Reverse();
        return (exchanges.ToArray(), exchanges.Count < newestFirst.Length);
    }

    /// <summary>Maps proposal format errors without exposing unvalidated content. Reuses existing provider diagnostics.</summary>
    private static IResult PlanningProblem(TestState state, bool conversation = false) => state switch
    {
        TestState.InvalidDraft or TestState.InvalidResponse or TestState.NoAssistantText =>
            Results.Problem(statusCode: 502, title: conversation ? "IBM did not return a usable reply."
                : "IBM's response could not be turned into a reviewable work item. Try a short request with the feature name and expected behavior."),
        TestState.TimedOut when conversation => Results.Problem(statusCode: 504, title: "IBM did not reply in time. No retry was made."),
        TestState.ProviderUnavailable or TestState.TransportFailed when conversation =>
            Results.Problem(statusCode: 502, title: "Could not get a reply from IBM. No retry was made."),
        TestState.ModelChanged => Conflict("The OpenCode model changed. Reopen this conversation and enable AI for the new model."),
        TestState.UsageUnavailable => Results.Problem(statusCode: 503, title: "Prism could not record model usage. No IBM request was sent."),
        _ => DraftProblem(state),
    };

    /// <summary>Retrieves only matching local item titles and approved rules scoped to those items. No repository or remote calls.</summary>
    private static async Task<PlanningContext> ReadPlanningContext(Guid projectId, DevPrismDbContext db, string? previousTopic,
        string message, CancellationToken ct)
    {
        var tokens = PlanningWord().Matches(message).Concat(PlanningWord().Matches(previousTopic ?? ""))
            .Select(match => match.Value.ToLowerInvariant()).Where(word => !CommonWords.Contains(word))
            .Distinct(StringComparer.Ordinal).Take(8).Select(word => "%" + word + "%").ToArray();
        if (tokens.Length == 0) return new([], []);
        // Use a single text expression for ILIKE ANY; different column lengths otherwise infer conflicting array mappings.
        var features = await db.Features.AsNoTracking().Where(row => row.ProjectId == projectId && row.ArchivedAt == null
            && tokens.Any(token => EF.Functions.ILike(row.Name + " " + row.Key + " " + row.Description, token)))
            .OrderBy(row => row.Key).Take(6).Select(row => new { row.Id, row.Key, row.Name, row.Kind, row.Version, row.Description }).ToArrayAsync(ct);
        var limited = features.Length > 5;
        features = features.Take(5).ToArray();
        var ids = features.Select(row => row.Id).ToArray();
        var decisions = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId)
            && row.State == DecisionState.Approved).OrderBy(row => row.Key).ThenBy(row => row.Id).Take(9)
            .Select(row => new { row.Id, row.FeatureId, row.Key, row.Revision, row.Statement }).ToArrayAsync(ct);
        limited |= decisions.Length > 8;
        decisions = decisions.Take(8).ToArray();
        var sources = features.Select(row => new PlanningSource("work-item", row.Id, row.Id, row.Key, row.Version))
            .Concat(decisions.Select(row => new PlanningSource("approved-decision", row.Id, row.FeatureId, row.Key, row.Revision))).ToArray();
        var facts = features.Select(row => new PlanningFact("work-item", $"/projects/{projectId:D}/features/{row.Id:D}", row.Version,
            row.Kind + ": " + row.Name + ". " + Brief(row.Description, 400)))
            .Concat(decisions.Select(row => new PlanningFact("approved-decision", $"/projects/{projectId:D}/features/{row.FeatureId:D}", row.Revision,
                "Scope: " + features.Single(feature => feature.Id == row.FeatureId).Key + ". " + row.Statement))).ToArray();
        return new(sources, facts, limited);
    }

    [GeneratedRegex(@"[\p{L}\p{Nd}][\p{L}\p{Nd}-]{2,27}", RegexOptions.NonBacktracking)]
    private static partial Regex PlanningWord();

    /// <summary>Approves the exact latest plan, then writes one feature and its idempotent receipt atomically.</summary>
    private static Task<IResult> ExecutePlan(Guid projectId, Guid sessionId, Guid version, ExecutePlanInput input,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap runner, GitHubRepoReader reader, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || version == Guid.Empty) return Invalid("approved", "Approve the displayed plan before executing it.");
            try
            {
                var priorReceipt = await db.ChatPlanReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                    && row.SessionId == sessionId && row.PlanVersion == version, ct);
                if (priorReceipt is not null) return Results.Ok(Receipt(priorReceipt));
                // Check GitHub outside the transaction. The runner rechecks before editing and again before publishing.
                var candidate = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                    && row.SessionId == sessionId && row.Id == version && row.Intent == PlanIntent, ct);
                if (candidate is not null && FeatureTarget(ToTurn(candidate).Reply) is { } target && runner.IsFeatureConfigured(projectId, target.Repository))
                {
                    var main = await reader.CheckMain(target.Repository, ct);
                    if (main is not { Status: "Ready" }) return Conflict($"Prism could not verify GitHub's main branch ({main.Status}). Try Execute again when the repository is available.");
                    if (main.Commit != target.Commit) return Conflict(DotNetReactBootstrap.MainMoved);
                }
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                // Serialize approvals that might reuse the same starter work item, and hold decision revisions stable.
                if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
                    return Results.NotFound();
                var sessions = await db.ChatSessions.FromSql($"SELECT * FROM project_chat_sessions WHERE project_id = {projectId} AND id = {sessionId} FOR UPDATE").ToArrayAsync(ct);
                if (sessions is not [var session]) return Results.NotFound();
                var old = await db.ChatPlanReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                    && row.SessionId == sessionId && row.PlanVersion == version, ct);
                if (old is not null) return Results.Ok(Receipt(old));
                var latest = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                    && row.SessionId == sessionId && row.Position == session.TurnCount, ct);
                if (latest?.Id != version || latest.Intent != PlanIntent || ToTurn(latest).Reply.Plan is not { } plan
                     || plan.PlaybookVersion != PlaybookVersion) return Conflict("The plan is no longer current. Review the latest proposal.");
                 if (plan.Design is not null) return Conflict("Accept the feature brief using its design action. Use the Features wizard for implementation.");
                if (plan.ProjectVersion is long projectVersion && !await db.Projects.AnyAsync(row => row.Id == projectId && row.Version == projectVersion, ct))
                    return Conflict("Project delivery settings changed. Draft a new plan before executing.");
                if (await db.ChatPlanReceipts.AsNoTracking().AnyAsync(row => row.ProjectId == projectId
                    && row.SessionId == sessionId && row.PlanId == plan.Id, ct)) return Conflict("This plan already created a work item.");
                if (!await PlanningSourcesCurrent(projectId, plan.Sources, db, ct))
                    return Conflict("A work item or approved decision used in this plan has changed. Ask Prism to revise the plan.");

                var proposal = plan.Proposal;
                var key = FeatureKey(proposal.Title);
                if (key.Length == 0) key = "work-item-" + plan.Id.ToString("N")[..12];
                var description = proposal.Description.Trim() + "\n\nAcceptance criteria:\n- " + string.Join("\n- ", proposal.AcceptanceCriteria)
                    + "\n\nProposed tasks:\n- " + string.Join("\n- ", proposal.Tasks.Select(task => task.Area + ": " + task.Title));
                if (FeatureEndpoints.Validate(projectId, new(key, proposal.Title, description, proposal.Kind), clock, out var feature) is { } error) return error;
                if (feature is null) throw new InvalidOperationException("Validated plan has no work item.");
                if (plan.RunProfile == DotNetReactBootstrap.Profile)
                {
                    var existing = await db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Key == key, ct);
                    if (existing is not null)
                    {
                        if (existing.Name != feature.Name || existing.Description != feature.Description || existing.Kind != feature.Kind)
                            return Conflict("A different work item already uses the starter key.");
                        feature = existing;
                    }
                    else db.Features.Add(feature);
                }
                else db.Features.Add(feature);
                if (db.Entry(feature).State == EntityState.Added)
                {
                    feature.CreatedBy = db.WorkspaceUserId;
                    await FeatureTrackerSync.Queue(feature, db, clock, ct);
                }
                var receipt = new ChatPlanReceiptRecord
                {
                    ProjectId = projectId, SessionId = sessionId, PlanId = plan.Id, PlanVersion = version,
                    FeatureId = feature.Id, FeatureName = feature.Name, CreatedAt = DatabaseTime(clock),
                };
                db.ChatPlanReceipts.Add(receipt);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return Results.Created($"/api/v1/projects/{projectId:D}/features/{feature.Id:D}", Receipt(receipt));
            }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_features_project_key" })
            { return Conflict("A work item already uses this key. Ask for a distinct title or open the existing item."); }
        });

    /// <summary>Confirms that referenced local items and approved rule revisions still match before a write.</summary>
    private static async Task<bool> PlanningSourcesCurrent(Guid projectId, PlanningSource[] sources, DevPrismDbContext db, CancellationToken ct)
    {
        var featureIds = sources.Where(source => source.Kind == "work-item").Select(source => source.Id).ToArray();
        var actual = await db.Features.AsNoTracking().Where(row => row.ProjectId == projectId && featureIds.Contains(row.Id))
            .Select(row => new { row.Id, row.Version }).ToDictionaryAsync(row => row.Id, row => row.Version, ct);
        if (sources.Where(source => source.Kind == "work-item").Any(source => !actual.TryGetValue(source.Id, out var revision)
            || revision != source.Revision)) return false;
        // A new rule on a consulted feature also makes the plan stale, even if previous rules remain approved.
        var rules = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && featureIds.Contains(row.FeatureId)
            && row.State == DecisionState.Approved).Take(9).Select(row => new { row.Id, row.Revision }).ToDictionaryAsync(row => row.Id, row => row.Revision, ct);
        var expected = sources.Where(source => source.Kind == "approved-decision").ToArray();
        return rules.Count == expected.Length && expected.All(source => rules.TryGetValue(source.Id, out var revision) && revision == source.Revision);
    }

    private static PlanReceipt Receipt(ChatPlanReceiptRecord row) => new(row.PlanId, row.PlanVersion, row.FeatureId, row.FeatureName, row.CreatedAt);

    internal sealed record PlanningSource(string Kind, Guid Id, Guid FeatureId, string Label, long Revision);
    private sealed record PlanningContext(PlanningSource[] Sources, PlanningFact[] Facts, bool Limited = false);
    internal sealed record PlanRevision(Guid Id, Guid Version, PlanningProposal Proposal, PlanningSource[] Sources, string PlaybookVersion,
        long? ProjectVersion = null, RepoCodeSelection? CodingTarget = null, string? RunProfile = null, RepoCodeSelection? FeatureBase = null, DesignTarget? Design = null);
    internal sealed record ExecutePlanInput(bool Approved);
    internal sealed record PlanReceipt(Guid PlanId, Guid Version, Guid FeatureId, string FeatureName, DateTimeOffset CreatedAt);
}
