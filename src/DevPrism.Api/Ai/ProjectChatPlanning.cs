// Spec: 07_PROJECT_BRAIN and 09_CHAT_AND_ACTIONS. Project-scoped AI planning and exact local approval.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Features;
using DevPrism.Api.Mcp;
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

    /// <summary>Builds one limited snapshot from the current session and project, then calls IBM outside the database transaction.</summary>
    private static async Task<IResult> SaveAiTurn(Guid projectId, Guid sessionId, PostTurn input, string expectedModel, string text,
        DevPrismDbContext db, IbmProfiles profiles, OpenCodeModelProbe probe, ChatContextServices services, CancellationToken ct)
    {
        if (!DraftSlot.Wait(0, ct)) return DraftProblem(TestState.Busy);
        try
        {
            if (await Replay(projectId, sessionId, input, text, db, ct) is { } replay) return replay;
            if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return DraftProblem(TestState.ContractUnverified);
            var count = await db.ChatSessions.AsNoTracking().Where(row => row.ProjectId == projectId && row.Id == sessionId)
                .Select(row => (int?)row.TurnCount).SingleOrDefaultAsync(ct);
            if (count is null) return Results.NotFound();
            if (count >= MaxTurns) return SessionFull();
            var profileState = profile.PrepareTest(out var credential);
            if (credential is null) return DraftProblem(profileState);
            if (credential.ModelId != expectedModel) return PlanningProblem(TestState.ModelChanged);
            if (Sensitive(text, credential.ApiKey)) return DraftProblem(TestState.SensitiveInput);
            var external = await ReadTurnContext(projectId, input.Sources, text, db, services, ct);
            if (external.Clarification is { } clarification)
                return await PersistTurn(projectId, sessionId, input, text, db, services.Clock,
                    new("Clarify", [], false, null, Guidance: clarification, SourceRequest: input.Sources), ct, count);

            // Use only exchanges already sent to IBM. Older local searches and source previews stay local.
            var aiTurns = db.ChatTurns.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId
                && row.Position <= count && (EF.Functions.JsonContains(row.ReplyJson, """{"Origin":"IbmPlanning"}""")
                     || EF.Functions.JsonContains(row.ReplyJson, """{"Origin":"IbmConversation"}"""))
                // Answers can quote provider content. Never implicitly replay it into a later request.
                && (EF.Functions.JsonContains(row.ReplyJson, """{"SourceRequest":null}""")
                    || !EF.Functions.JsonExists(row.ReplyJson, "SourceRequest"))
                // Answers grounded in local feature evidence are rebuilt from current records rather than replayed.
                && (EF.Functions.JsonContains(row.ReplyJson, """{"Origin":"IbmPlanning"}""")
                    || EF.Functions.JsonContains(row.ReplyJson, """{"Context":null}""")
                    || !EF.Functions.JsonExists(row.ReplyJson, "Context")));
            if (input.Intent == ConversationIntent)
            {
                var recent = await aiTurns.OrderByDescending(row => row.Position).Take(MaxConversationExchanges + 1).ToArrayAsync(ct);
                var (conversationHistory, limited) = ConversationHistory(recent);
                var local = await ReadPlanningContext(projectId, db, null, text, ct);
                var delivery = await ReadAskDeliveryFacts(projectId, local.Sources, db, ct);
                var conversation = await probe.Converse(profile, expectedModel, text, conversationHistory, ct, [.. external.Facts, .. local.Facts, .. delivery]);
                if (conversation is not { State: TestState.Succeeded, Answer: { } response, ModelId: { } conversationModel })
                    return PlanningProblem(conversation.State, conversation: true);
                var answerReply = new Reply("IbmConversation", [], false, null,
                    new(conversationModel, conversation.ElapsedMs, conversation.InputTokens, conversation.OutputTokens),
                    Guidance: response.Message, Context: local.Sources.Length == 0 ? null : local.Sources, ContextLimited: limited || local.Limited,
                    Sources: external.References, SourceRequest: input.Sources);
                return await PersistTurn(projectId, sessionId, input, text, db, services.Clock, answerReply, ct, count);
            }

            var planningHistory = await aiTurns.OrderByDescending(row => row.Position).Take(4).ToArrayAsync(ct);
            var exchanges = planningHistory.Reverse().Select(row => new PlanningExchange(row.Text, ToTurn(row).Reply.Guidance ?? "")).ToArray();
            var earlierProposal = await aiTurns.Where(row => EF.Functions.JsonContains(row.ReplyJson, """{"PlanningKind":"proposal"}"""))
                .OrderByDescending(row => row.Position).FirstOrDefaultAsync(ct);
            var previousPlan = earlierProposal is null ? null : ToTurn(earlierProposal).Reply.Plan;
            if (previousPlan is not null && (await db.ChatPlanReceipts.AsNoTracking().AnyAsync(
                row => row.ProjectId == projectId && row.SessionId == sessionId && row.PlanId == previousPlan.Id, ct)
                || await db.FeatureDeliveryPlans.AsNoTracking().AnyAsync(row => row.ProjectId == projectId
                    && row.Id == previousPlan.Version && row.FeatureId != null, ct))) previousPlan = null;
            var lastMessage = exchanges.LastOrDefault()?.User;
            var context = await ReadPlanningContext(projectId, db, previousPlan?.Proposal.Title ?? lastMessage, text, ct);
            if (previousPlan is not null && exchanges.Length > 0)
            {
                // Retain the last full proposal even if the latest reply was a question, so the next answer can revise it.
                exchanges[^1] = exchanges[^1] with { Assistant = exchanges[^1].Assistant + "\nCurrent proposal: " + JsonSerializer.Serialize(previousPlan.Proposal) };
            }
            var stack = await db.Projects.AsNoTracking().Where(row => row.Id == projectId)
                .Select(row => new { row.BackendStack, row.FrontendStack, row.Version }).SingleAsync(ct);
            var stackFacts = stack.BackendStack is null && stack.FrontendStack is null ? Array.Empty<PlanningFact>()
                : [new("project-stack", "Configured project stack", stack.Version,
                    $"Backend: {stack.BackendStack ?? "not configured"}. Frontend: {stack.FrontendStack ?? "not configured"}.")];
            var result = await probe.Plan(profile, expectedModel, text, exchanges, [.. context.Facts, .. stackFacts, .. external.Facts], ct);
            if (result is not { State: TestState.Succeeded, Answer: { } answer, ModelId: { } model }) return PlanningProblem(result.State);
            var design = input.Sources?.RepoCode is null ? await ResolveDesignTarget(projectId, db, ct) : null;
            var plan = answer.Proposal is { } proposal ? new PlanRevision(previousPlan?.Id ?? input.RequestId, input.RequestId,
                proposal, context.Sources, PlaybookVersion, stack.Version, external.CodingTarget, FeatureBase: external.FeatureBase, Design: design) : null;
            var reply = new Reply("IbmPlanning", [], false, null, new(model, result.ElapsedMs, result.InputTokens, result.OutputTokens),
                Guidance: answer.Message, Plan: plan, PlanningKind: answer.Kind, Context: context.Sources, ContextLimited: context.Limited,
                Sources: external.References, SourceRequest: input.Sources);
            return await PersistTurn(projectId, sessionId, input, text, db, services.Clock, reply, ct, count);
        }
        catch (ContextLimitException)
        { return Results.Problem(statusCode: 422, title: "Too many approved decisions match this request. Narrow the request before sending it to IBM."); }
        finally { DraftSlot.Release(); }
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
            return new PlanningFact("local-delivery", features[row.FeatureId].Label, null,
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
        var features = await db.Features.AsNoTracking().Where(row => row.ProjectId == projectId
            && tokens.Any(token => EF.Functions.ILike(row.Name + " " + row.Key, token)))
            .OrderBy(row => row.Key).Take(6).Select(row => new { row.Id, row.Key, row.Name, row.Kind, row.Version }).ToArrayAsync(ct);
        var limited = features.Length > 5;
        features = features.Take(5).ToArray();
        var ids = features.Select(row => row.Id).ToArray();
        var decisions = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId)
            && row.State == DecisionState.Approved).OrderBy(row => row.Key).ThenBy(row => row.Id).Take(9)
            .Select(row => new { row.Id, row.FeatureId, row.Key, row.Revision, row.Statement }).ToArrayAsync(ct);
        if (decisions.Length > 8) throw new ContextLimitException();
        var sources = features.Select(row => new PlanningSource("work-item", row.Id, row.Id, row.Key, row.Version))
            .Concat(decisions.Select(row => new PlanningSource("approved-decision", row.Id, row.FeatureId, row.Key, row.Revision))).ToArray();
        var facts = features.Select(row => new PlanningFact("work-item", row.Key, row.Version, row.Kind + ": " + row.Name))
            .Concat(decisions.Select(row => new PlanningFact("approved-decision", row.Key, row.Revision,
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
    private sealed class ContextLimitException : Exception;
}
