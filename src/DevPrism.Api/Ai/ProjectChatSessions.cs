// Spec: 09_CHAT_AND_ACTIONS and 11_API_AND_EVENTS. Persisted project chat sessions and idempotent local turns.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class ProjectChatEndpoints
{
    private const int MaxSessions = 30;
    private const int MaxTurns = 50;

    /// <summary>Manages a bounded log in PostgreSQL through the existing local-app boundary.</summary>
    private static void MapSessions(RouteGroupBuilder chat)
    {
        var sessions = chat.MapGroup("/sessions");
        sessions.MapGet("", ListSessions).Produces<Sessions>().Produces(404).ProducesProblem(503);
        sessions.MapPost("", CreateSession).Produces<Session>(201).Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapGet("/{sessionId:guid}", GetSession).Produces<History>().Produces(404).ProducesProblem(503);
        sessions.MapDelete("/{sessionId:guid}", DeleteSession).Produces(204).Produces(404).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/messages", SaveTurn).Produces<Turn>().Produces(404)
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(422).ProducesProblem(429)
            .ProducesProblem(502).ProducesProblem(503).ProducesProblem(504);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/execute", ExecutePlan)
            .Produces<PlanReceipt>(201).Produces<PlanReceipt>().Produces(404)
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/publish-design", PublishFeatureDesign)
            .Produces<WizardDelivery>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapGet("/{sessionId:guid}/plans/{version:guid}/publish-design", ReadFeatureDesign)
            .Produces<WizardDelivery>().Produces(404).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/coding-pilot", RunCodingPilot)
            .Produces<RatingCodingPilot.Result>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/coding-pilot/branch", CreatePilotBranch)
            .Produces<RatingCodingPilot.BranchResult>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/sources/{selectionId:guid}/read", ReadSource)
            .Produces<McpReadObservation>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        chat.MapPost("/repository/check", CheckRepository).Produces<RepositoryStatus>().Produces(404).ProducesProblem(503);
        chat.MapGet("/coding-pilot", CodingPilotStatus).Produces<CodingPilotAvailability>().Produces(404).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/repository-run", RunRepositoryPlan)
            .Produces<LocalRepoCoding.RepoResult>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/bootstrap", RunBootstrap)
            .Produces<DotNetReactBootstrap.Result>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapGet("/{sessionId:guid}/plans/{version:guid}/bootstrap/delivery", BootstrapDeliveryStatus)
            .Produces<DotNetReactBootstrap.Artifact>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/bootstrap/delivery", PublishBootstrap)
            .Produces<DotNetReactBootstrap.DeliveryResult>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/feature-delivery", RunFeatureDelivery)
            .Produces<FeatureExecution>().ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(503);
        sessions.MapGet("/{sessionId:guid}/plans/{version:guid}/feature-delivery", FeatureDeliveryStatus)
            .Produces<FeatureExecution>().Produces(404).ProducesProblem(503);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/feature-delivery/review", ReviewFeatureDelivery);
        sessions.MapPost("/{sessionId:guid}/plans/{version:guid}/feature-delivery/merge", MergeFeatureDelivery);
    }

    /// <summary>Lists session metadata, newest activity first, without loading transcripts or contacting a provider.</summary>
    private static Task<IResult> ListSessions(Guid projectId, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () => Results.Ok(new Sessions(
            await db.ChatSessions.AsNoTracking().Where(row => row.ProjectId == projectId)
                .OrderByDescending(row => row.UpdatedAt).ThenBy(row => row.Id)
                .Select(row => new Session(row.Id, row.CreatedAt, row.UpdatedAt, row.TurnCount)).Take(MaxSessions).ToArrayAsync(ct))));

    /// <summary>Starts a new independent thread, leaving earlier sessions intact.</summary>
    private static Task<IResult> CreateSession(Guid projectId, DevPrismDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Lock a single project row while applying the project-wide limit.
            if (await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is not [_])
                return Results.NotFound();
            if (await db.ChatSessions.CountAsync(row => row.ProjectId == projectId, ct) >= MaxSessions)
                return Conflict("This project has 30 chat sessions. Delete an old session before starting a new one.");
            var now = DatabaseTime(clock);
            var session = new ProjectChatSessionRecord { Id = Guid.NewGuid(), ProjectId = projectId, CreatedAt = now, UpdatedAt = now };
            db.ChatSessions.Add(session);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Created($"/api/v1/projects/{projectId:D}/chat/sessions/{session.Id:D}", Summary(session));
        });

    /// <summary>Returns a single consistent scoped transcript, in turn order.</summary>
    private static Task<IResult> GetSession(Guid projectId, Guid sessionId, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var session = await db.ChatSessions.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == sessionId, ct);
            if (session is null) return Results.NotFound();
            var rows = await db.ChatTurns.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId)
                .OrderBy(row => row.Position).Take(MaxTurns).ToArrayAsync(ct);
            var receipts = await db.ChatPlanReceipts.AsNoTracking().Where(row => row.ProjectId == projectId && row.SessionId == sessionId)
                .OrderBy(row => row.CreatedAt).Take(MaxTurns).ToArrayAsync(ct);
            return Results.Ok(new History(Summary(session), rows.Select(ToTurn).ToArray(), receipts.Select(Receipt).ToArray()));
        });

    /// <summary>Deletes exactly one scoped transcript. Does not undo any separately saved feature.</summary>
    private static Task<IResult> DeleteSession(Guid projectId, Guid sessionId, DevPrismDbContext db, IConfiguration configuration, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
            await db.ChatSessions.Where(row => row.ProjectId == projectId && row.Id == sessionId).ExecuteDeleteAsync(ct) == 0
                ? Results.NotFound() : Results.NoContent());

    /// <summary>Records one exchange. AI sends require explicit approval for this message and support replay of completed results.</summary>
    private static Task<IResult> SaveTurn(Guid projectId, Guid sessionId, PostTurn input, DevPrismDbContext db, IConfiguration configuration,
        IbmProfiles profiles, OpenCodeModelProbe probe, GitHubAuthorization github, McpSessionState mcp, FigmaPat pat, FigmaRest figma, GitHubRepoReader repos, LocalRepoCoding localRepo, GitHubRepositoryRun githubRun,
        DotNetReactBootstrap bootstrap, ILoggerFactory logs, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var text = input.Text?.Trim();
            if (input.RequestId == Guid.Empty) return Invalid("requestId", "Supply a message ID.");
            if (text is not { Length: > 0 and <= 2200 } || text.Contains('\0')) return Invalid("text", "Enter a message of at most 2200 characters.");
            if (input.Intent is PlanIntent or ConversationIntent)
            {
                if (input.Intent == PlanIntent && input.Sources?.RepoCode is not null && IsBootstrapRequest(text))
                    return await DraftBootstrap(projectId, sessionId, input with { Intent = PlanIntent }, text, db, bootstrap, clock, ct);
                if (input.AllowIbm != true) return Invalid("allowIbm", "Enable IBM AI for this conversation before sending context.");
                if (input.ExpectedModel is not { Length: > 0 and <= 160 } model)
                    return Invalid("expectedModel", "Enable AI for the displayed OpenCode model before sending this message.");
                if (input.Sources is { } sources && (sources.Figma is not (null or "rest" or "mcp")
                    || sources.Figma is null && sources.FigmaSelectionId is not null
                    || sources.RepoCode is { } repo && (!GitHubRepoReader.ValidCommit(repo.Commit)
                        || GitHubRepoRef.DeliveryTarget(repo.Repository) is not { } target || target != repo.Repository)))
                    return Invalid("sources", "Choose a supported chat source.");
                return await SaveAiTurn(projectId, sessionId, input, model, text, db, profiles, probe, new(github, mcp, pat, figma, repos, localRepo, githubRun, bootstrap, logs, clock), ct);
            }
            if (input.Sources is not null) return Invalid("sources", "Sources are supported only by AI chat and planning.");
            if (input.Intent == IbmDraftIntent)
            {
                if (input.AllowIbm != true) return Invalid("allowIbm", "Approve sending this message to IBM before drafting.");
                return await SaveIbmDraft(projectId, sessionId, input, text, db, profiles, probe, clock, ct);
            }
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
        return prior.Text == text && prior.Intent == input.Intent && turn.Reply.SourceRequest == input.Sources ? Results.Ok(turn)
            : Conflict("The message ID was already used with different text or action.");
    }

    private static IResult SessionFull() => Conflict("This session reached 50 exchanges. Start a new session to continue.");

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

    internal sealed record PostTurn(Guid RequestId, string? Intent, string? Text, bool? AllowIbm = null, string? ExpectedModel = null, SourceOptions? Sources = null);
    internal sealed record Session(Guid Id, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int TurnCount);
    internal sealed record Sessions(Session[] Items);
    internal sealed record Turn(Guid Id, string Text, DateTimeOffset CreatedAt, Reply Reply);
    internal sealed record History(Session Session, Turn[] Turns, PlanReceipt[] Receipts);
}
