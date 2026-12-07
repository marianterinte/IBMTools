// Spec: 07_PROJECT_BRAIN and 09_CHAT_AND_ACTIONS. Project-scoped AI planning and exact local approval.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Features;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private const string PlanIntent = "ai-plan";
    private const string PlaybookVersion = "software-delivery-v1";
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "this", "that", "please", "feature", "story", "user", "want", "would", "like", "new", "add",
        "can", "should", "could", "implement", "create", "with", "from", "after", "before", "make", "for",
        "vreau", "pentru", "poti", "poți", "putem", "care", "adaug", "adaugă", "creeaza", "creează", "numit",
        "nou", "noua", "nouă", "facem", "este", "intr-un", "într-un", "din", "faci",
    };

    /// <summary>Builds one limited snapshot from the current session and project, then calls IBM outside the database transaction.</summary>
    private static async Task<IResult> SavePlanningTurn(Guid projectId, Guid sessionId, PostTurn input, string expectedModel, string text,
        DevPrismDbContext db, IbmProfiles profiles, OpenCodeModelProbe probe, TimeProvider clock, CancellationToken ct)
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

            // Only prior AI-planning exchanges are eligible; local-only drafts and searches never leave this PC.
            var planningTurns = db.ChatTurns.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId
                && row.Intent == PlanIntent && row.Position <= count && EF.Functions.JsonContains(row.ReplyJson, """{"Origin":"IbmPlanning"}"""));
            var recent = await planningTurns.OrderByDescending(row => row.Position).Take(4).ToArrayAsync(ct);
            var history = recent.Reverse().Select(row => (row.Text, Reply: ToTurn(row).Reply)).ToArray();
            var earlierProposal = await planningTurns.Where(row => EF.Functions.JsonContains(row.ReplyJson, """{"PlanningKind":"proposal"}"""))
                .OrderByDescending(row => row.Position).FirstOrDefaultAsync(ct);
            var previousPlan = earlierProposal is null ? null : ToTurn(earlierProposal).Reply.Plan;
            if (previousPlan is not null && await db.ChatPlanReceipts.AsNoTracking().AnyAsync(
                row => row.ProjectId == projectId && row.SessionId == sessionId && row.PlanId == previousPlan.Id, ct)) previousPlan = null;
            var lastMessage = history.LastOrDefault().Text;
            var context = await ReadPlanningContext(projectId, db, previousPlan?.Proposal.Title ?? lastMessage, text, ct);
            var exchanges = history.Select(turn => new PlanningExchange(turn.Text, turn.Reply.Guidance ?? "")).ToArray();
            if (previousPlan is not null && exchanges.Length > 0)
            {
                // Retain the last full proposal even if the latest reply was a question, so the next answer can revise it.
                exchanges[^1] = exchanges[^1] with { Assistant = exchanges[^1].Assistant + "\nCurrent proposal: " + JsonSerializer.Serialize(previousPlan.Proposal) };
            }
            var result = await probe.Plan(profile, expectedModel, text, exchanges, context.Facts, ct);
            if (result is not { State: TestState.Succeeded, Answer: { } answer, ModelId: { } model }) return PlanningProblem(result.State);
            var plan = answer.Proposal is { } proposal ? new PlanRevision(previousPlan?.Id ?? input.RequestId, input.RequestId,
                proposal, context.Sources, PlaybookVersion) : null;
            var reply = new Reply("IbmPlanning", [], false, null, new(model, result.ElapsedMs, result.InputTokens, result.OutputTokens),
                Guidance: answer.Message, Plan: plan, PlanningKind: answer.Kind, Context: context.Sources, ContextLimited: context.Limited);
            return await PersistTurn(projectId, sessionId, input, text, db, clock, reply, ct, count);
        }
        catch (ContextLimitException)
        { return Results.Problem(statusCode: 422, title: "Too many approved decisions match this request. Narrow the request before sending it to IBM."); }
        finally { DraftSlot.Release(); }
    }

    /// <summary>Maps proposal format errors without exposing unvalidated content. Reuses existing provider diagnostics.</summary>
    private static IResult PlanningProblem(TestState state) => state switch
    {
        TestState.InvalidDraft or TestState.InvalidResponse or TestState.NoAssistantText =>
            Results.Problem(statusCode: 502, title: "IBM did not return a valid planning response. No work item was created."),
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
        DevPrismDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || version == Guid.Empty) return Invalid("approved", "Approve the displayed plan before executing it.");
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                // Decision approval locks the same project exclusively, so the checked rules stay current through commit.
                if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR SHARE").ToArrayAsync(ct) is not [_])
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
                var receipt = new ChatPlanReceiptRecord
                {
                    ProjectId = projectId, SessionId = sessionId, PlanId = plan.Id, PlanVersion = version,
                    FeatureId = feature.Id, FeatureName = feature.Name, CreatedAt = DatabaseTime(clock),
                };
                db.Features.Add(feature);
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
    internal sealed record PlanRevision(Guid Id, Guid Version, PlanningProposal Proposal, PlanningSource[] Sources, string PlaybookVersion);
    internal sealed record ExecutePlanInput(bool Approved);
    internal sealed record PlanReceipt(Guid PlanId, Guid Version, Guid FeatureId, string FeatureName, DateTimeOffset CreatedAt);
    private sealed class ContextLimitException : Exception;
}
