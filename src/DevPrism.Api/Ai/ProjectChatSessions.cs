// Spec: 09_CHAT_AND_ACTIONS and 11_API_AND_EVENTS. Persisted project chat sessions and idempotent local turns.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private const int MaxSessions = 30;
    private const int MaxTurns = 50;

    /// <summary>Manages a bounded log in PostgreSQL through the existing local-app boundary.</summary>
    private static void MapSessions(RouteGroupBuilder chat)
    {
        var sessions = chat.MapGroup("/sessions");
        sessions.MapGet("", ListSessions).Produces<Sessions>().Produces(404).ProducesProblem(503);
        sessions.MapPost("", CreateSession).AllowProjectMember().Produces<Session>(201).Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapGet("/{sessionId:guid}", GetSession).Produces<History>().Produces(404).ProducesProblem(503);
        sessions.MapDelete("/{sessionId:guid}", DeleteSession).AllowProjectMember().Produces(204).Produces(404).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/messages", SaveTurn).AllowProjectMember().Produces<Turn>().Produces(404)
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(422).ProducesProblem(429)
            .ProducesProblem(502).ProducesProblem(503).ProducesProblem(504);
        sessions.MapGet("/{sessionId:guid}/plans/{version:guid}/publish-design", ReadFeatureDesign)
            .Produces<WizardDelivery>().Produces(404).ProducesProblem(503);
    }

    /// <summary>Lists session metadata, newest activity first, without loading transcripts or contacting a provider.</summary>
    private static Task<IResult> ListSessions(Guid projectId, HttpContext context, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () => Results.Ok(new Sessions(
            await VisibleSessions(db, projectId, context.CanManageProject()).AsNoTracking()
                .OrderByDescending(row => row.UpdatedAt).ThenBy(row => row.Id)
                .Select(row => new Session(row.Id, row.CreatedAt, row.UpdatedAt, row.TurnCount)).Take(MaxSessions).ToArrayAsync(ct))));

    /// <summary>Starts a new independent thread, leaving earlier sessions intact.</summary>
    private static Task<IResult> CreateSession(Guid projectId, HttpContext context, DevPrismDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Lock a single project row while applying the project-wide limit.
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
                return Results.NotFound();
            if (await VisibleSessions(db, projectId, context.CanManageProject()).CountAsync(ct) >= MaxSessions)
                return Conflict("You have 30 chat sessions in this project. Delete an old session before starting a new one.");
            var now = DatabaseTime(clock);
            var session = new ProjectChatSessionRecord { Id = Guid.NewGuid(), ProjectId = projectId, WorkspaceUserId = db.WorkspaceUserId, CreatedAt = now, UpdatedAt = now };
            db.ChatSessions.Add(session);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Created($"/api/v1/projects/{projectId:D}/chat/sessions/{session.Id:D}", Summary(session));
        });

    /// <summary>Returns a single consistent scoped transcript, in turn order.</summary>
    private static Task<IResult> GetSession(Guid projectId, Guid sessionId, HttpContext context, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var session = await VisibleSessions(db, projectId, context.CanManageProject()).AsNoTracking().SingleOrDefaultAsync(row => row.Id == sessionId, ct);
            if (session is null) return Results.NotFound();
            var rows = await db.ChatTurns.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId)
                .OrderBy(row => row.Position).Take(MaxTurns).ToArrayAsync(ct);
            var receipts = await db.ChatPlanReceipts.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId)
                .OrderBy(row => row.CreatedAt).Take(MaxTurns).ToArrayAsync(ct);
            return Results.Ok(new History(Summary(session), rows.Select(ToTurn).ToArray(), receipts.Select(Receipt).ToArray()));
        });

    /// <summary>Deletes exactly one scoped transcript. Does not undo any separately saved feature.</summary>
    private static Task<IResult> DeleteSession(Guid projectId, Guid sessionId, HttpContext context, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
            await VisibleSessions(db, projectId, context.CanManageProject()).Where(row => row.Id == sessionId).ExecuteDeleteAsync(ct) == 0
                ? Results.NotFound() : Results.NoContent());

    /// <summary>Records one exchange. AI sends require explicit approval for this message and support replay of completed results.</summary>
    private static Task<IResult> SaveTurn(Guid projectId, Guid sessionId, PostTurn input, HttpContext context, DevPrismDbContext db, IConfiguration configuration,
        IbmProfiles profiles, OpenCodeModelProbe probe, TimeProvider clock, GitHubRepoReader repos, DotNetReactBootstrap runner,
        GitHubAuthorization github, GrafanaLocalSession grafana, ILoggerFactory logs, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!await VisibleSessions(db, projectId, context.CanManageProject()).AnyAsync(row => row.Id == sessionId, ct)) return Results.NotFound();
            var text = input.Text?.Trim();
            if (input.RequestId == Guid.Empty) return Invalid("requestId", "Supply a message ID.");
            if (text is not { Length: > 0 and <= 2200 } || text.Contains('\0')) return Invalid("text", "Enter a message of at most 2200 characters.");
            if (input.Intent is PlanIntent or IbmDraftIntent or "draft-feature") return UseFeatureWizard(projectId);
            if (input.Sources is not null) return Invalid("sources", "Folosește modul de verificare; sursele se aleg doar din proiectul curent.");
            if (input.Intent == "grafana-errors" && (input.AllowIbm == true || input.VerifySources || input.FocusFeatureId.HasValue))
                return Invalid("intent", "Citirea erorilor Grafana este o verificare locală la nivel de proiect.");
            if (input.Intent is ConversationIntent or "feature-facts" or "grafana-errors")
            {
                IbmProfiles.ProbeCredential? currentCredential = null;
                profiles.Find(IbmProfiles.CodingAgents)?.PrepareTest(out currentCredential);
                if (Sensitive(text, currentCredential?.ApiKey) || (grafana.Token is { } token && text.Contains(token, StringComparison.Ordinal)))
                    return DraftProblem(TestState.SensitiveInput);
                if (await Replay(projectId, sessionId, input, text, db, ct) is { } replay) return replay;
                var count = await VisibleSessions(db, projectId, context.CanManageProject()).Where(row => row.Id == sessionId)
                    .Select(row => (int?)row.TurnCount).SingleOrDefaultAsync(ct);
                if (count is null) return Results.NotFound();
                if (count >= MaxTurns) return SessionFull();
                var normalized = NormalizeChat(text);
                var (monitoring, clarification) = input.Intent == "grafana-errors" ? (new MonitoringQuestion(30, true), null)
                    : RouteMonitoringQuestion(normalized, null);
                if (monitoring is null && clarification is null && IsMonitoringFollowUp(normalized)
                    && await db.ChatTurns.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId)
                    .OrderByDescending(row => row.Position).Select(row => row.ReplyJson).FirstOrDefaultAsync(ct) is { } previous)
                    (monitoring, clarification) = RouteMonitoringQuestion(normalized, ReadSaved<Reply>(previous)?.Monitoring);
                if (monitoring is not null || clarification is not null)
                {
                    var configured = MonitoringDemo.Enabled(configuration, projectId);
                    if (input.Intent == "grafana-errors" && !configured) return Results.NotFound();
                    Reply reply;
                    if (clarification is not null)
                        reply = new("Clarify", [], false, null, Guidance: clarification, Monitoring: monitoring);
                    else if (!configured)
                        reply = new("MonitoringErrors", [], false, null,
                            Guidance: "Nu există o sursă Grafana de runtime configurată pentru proiectul curent. Nu pot confirma ce s-a întâmplat în aplicație.", Monitoring: monitoring);
                    else
                        reply = MonitoringReply(await MonitoringEndpoints.Observe(projectId, grafana, clock, ct, monitoring!.Minutes, monitoring.ErrorsOnly), monitoring);
                    return await PersistTurn(projectId, sessionId, input, text, db, clock,
                        reply with { VerifiedSources = input.VerifySources, RequestedFeatureId = input.FocusFeatureId }, ct, count);
                }
                if (CreatesWork(normalized))
                    return await PersistTurn(projectId, sessionId, input, text, db, clock,
                        WizardHandoff(projectId) with { VerifiedSources = input.VerifySources, RequestedFeatureId = input.FocusFeatureId }, ct, count);
                var focus = await ResolveAskFeature(projectId, sessionId, input.FocusFeatureId, text, db, ct);
                if (input.FocusFeatureId.HasValue && focus is null) return Results.NotFound();
                if (ImpactQuestion().IsMatch(normalized))
                {
                    var impact = await AskDecisionImpact(projectId, focus, text, db, ct);
                    return await PersistTurn(projectId, sessionId, input, text, db, clock,
                        impact with { VerifiedSources = input.VerifySources, RequestedFeatureId = input.FocusFeatureId }, ct, count);
                }
                if (focus is null && SearchFilter(text, normalized) is { } filter)
                    return await PersistTurn(projectId, sessionId, input, text, db, clock,
                        (await Search(projectId, filter, db, ct)) with { VerifiedSources = input.VerifySources }, ct, count);
                if (input.Intent == "feature-facts" || (focus is not null && FactTopic().IsMatch(normalized)))
                {
                    var facts = focus is null ? [] : await ReadAskFeatureFacts(focus, input.VerifySources, runner, db, ct, github, logs);
                    var reply = new Reply("FeatureFacts", [], false, null, Guidance: focus is null
                        ? "Nu am identificat un singur feature. Folosește numele exact, cheia sau «Ask about this feature»."
                        : SummarizeAskFacts(focus, text, facts),
                        VerifiedSources: input.VerifySources, Evidence: facts, FocusFeatureId: focus?.Id, RequestedFeatureId: input.FocusFeatureId);
                    return await PersistTurn(projectId, sessionId, input, text, db, clock, reply, ct, count);
                }
                if (input.AllowIbm != true) return Invalid("allowIbm", "Confirm IBM processing by sending from the conversation.");
                if (input.ExpectedModel is not { Length: > 0 and <= 160 } model)
                    return Invalid("expectedModel", "Send the OpenCode model displayed for this conversation.");
                return await SaveAskTurn(projectId, sessionId, input, model, text, db, profiles, probe, clock, repos, runner, github, logs, ct, focus, count.Value);
            }
            if (input.VerifySources) return Invalid("verifySources", "Verificarea este disponibilă numai în conversație.");
            return await PersistTurn(projectId, sessionId, input, text, db, clock, null, ct);
        });

    /// <summary>Serializes writes to a session. A prepared IBM reply is never fetched while holding a database lock.</summary>
    private static async Task<IResult> PersistTurn(Guid projectId, Guid sessionId, PostTurn input, string text,
        DevPrismDbContext db, TimeProvider clock, Reply? preparedReply, CancellationToken ct, int? expectedTurnCount = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize only turns in this session; different projects or sessions do not block each other.
        var sessions = await db.ChatSessions.FromSql($"SELECT * FROM project_chat_sessions WHERE project_id = {projectId} AND id = {sessionId} FOR UPDATE").ToArrayAsync(ct);
        if (sessions is not [var session]) return Results.NotFound();
        if (await Replay(projectId, sessionId, input, text, db, ct) is { } replay) return replay;
        if (session.TurnCount >= MaxTurns) return SessionFull();
        if (expectedTurnCount is int expected && expected != session.TurnCount)
            return Conflict("The conversation changed while processing your message. Read the new messages and retry.");
        if (preparedReply?.Plan is { } plan && await db.ChatPlanReceipts.AsNoTracking().AnyAsync(row => row.ProjectId == projectId
            && row.SessionId == sessionId && row.PlanId == plan.Id, ct)) return Conflict("The previous plan was just executed. Send a new request.");
        if (preparedReply is null)
        {
            var result = await Evaluate(projectId, input.Intent, text, db, ct);
            if (result.Error is not null) return result.Error;
            preparedReply = result.Reply ?? throw new InvalidOperationException("A chat action returned no reply.");
        }
        var row = new ProjectChatTurnRecord
        {
            ProjectId = projectId, SessionId = sessionId, Id = input.RequestId, Position = ++session.TurnCount,
            Intent = input.Intent!, Text = text, ReplyJson = JsonSerializer.Serialize(preparedReply), CreatedAt = DatabaseTime(clock),
        };
        db.ChatTurns.Add(row);
        session.UpdatedAt = row.CreatedAt;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(ToTurn(row));
    }

    /// <summary>Returns the existing result for the same request, or rejects reuse with different input.</summary>
    private static async Task<IResult?> Replay(Guid projectId, Guid sessionId, PostTurn input, string text, DevPrismDbContext db, CancellationToken ct)
    {
        var prior = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
            && row.SessionId == sessionId && row.Id == input.RequestId, ct);
        if (prior is null) return null;
        var turn = ToTurn(prior);
        return prior.Text == text && prior.Intent == input.Intent && turn.Reply.SourceRequest == input.Sources
            && turn.Reply.VerifiedSources == input.VerifySources && turn.Reply.RequestedFeatureId == input.FocusFeatureId ? Results.Ok(turn)
            : Conflict("The message ID was already used with different text or action.");
    }

    private static IResult SessionFull() => Conflict("This session reached 50 exchanges. Start a new session to continue.");

    /// <summary>Isolates new personal chats and preserves legacy chat access for project managers.</summary>
    private static IQueryable<ProjectChatSessionRecord> VisibleSessions(DevPrismDbContext db, Guid projectId, bool manager) =>
        db.ChatSessions.Where(row => row.ProjectId == projectId && (row.WorkspaceUserId == db.WorkspaceUserId || (manager && row.WorkspaceUserId == null)));

    /// <summary>Checks project scope and maps local database failures without exposing stored conversation data.</summary>
    private static async Task<IResult> InProject(Guid projectId, DevPrismDbContext db, IConfiguration configuration,
        CancellationToken ct, Func<Task<IResult>> operation)
    {
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"))) return Unavailable();
        try
        {
            return await SourceSelectionEndpoints.OwnsProject(db, projectId, ct) ? await operation() : Results.NotFound();
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or JsonException or DbUpdateException { InnerException: NpgsqlException })
        { return Unavailable(); }
    }

    /// <summary>Normalizes .NET ticks to PostgreSQL microseconds so a retry returns the same timestamp as the initial response.</summary>
    private static DateTimeOffset DatabaseTime(TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private static Session Summary(ProjectChatSessionRecord row) => new(row.Id, row.CreatedAt, row.UpdatedAt, row.TurnCount);
    private static Turn ToTurn(ProjectChatTurnRecord row) => new(row.Id, row.Text, row.CreatedAt, JsonSerializer.Deserialize<Reply>(row.ReplyJson)!);
    private static IResult Conflict(string title) => Results.Problem(statusCode: 409, title: title);

    internal sealed record PostTurn(Guid RequestId, string? Intent, string? Text, bool? AllowIbm = null, string? ExpectedModel = null,
        SourceOptions? Sources = null, bool VerifySources = false, Guid? FocusFeatureId = null);
    internal sealed record Session(Guid Id, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int TurnCount);
    internal sealed record Sessions(Session[] Items);
    internal sealed record Turn(Guid Id, string Text, DateTimeOffset CreatedAt, Reply Reply);
    internal sealed record History(Session Session, Turn[] Turns, PlanReceipt[] Receipts);
}
