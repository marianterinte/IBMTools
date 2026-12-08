// Spec: 09_CHAT_AND_ACTIONS and 10_AGENT_ORCHESTRATION. Chat bootstrap for a configured .NET + React starter.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Recognizes an explicit starter request for both technologies; ordinary code changes still use the planner.</summary>
    private static bool IsBootstrapRequest(string message) => message.Contains(".net", StringComparison.OrdinalIgnoreCase)
        && message.Contains("react", StringComparison.OrdinalIgnoreCase) && StarterRequest().IsMatch(message);

    [GeneratedRegex(@"\b(?:bootstrap|scaffold|starter|initialize|initialise|ini[tț]ializeaz[aă]|ini[tț]ializare|(?:proiect\s+de\s+baz[aă])|(?:basic\s+project))\b", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex StarterRequest();

    /// <summary>Creates a fixed proposal from the saved stack; no model call or external-context fetch is needed.</summary>
    private static async Task<IResult> DraftBootstrap(Guid projectId, Guid sessionId, PostTurn input, string text,
        DevPrismDbContext db, DotNetReactBootstrap bootstrap, TimeProvider clock, CancellationToken ct)
    {
        if (await Replay(projectId, sessionId, input, text, db, ct) is { } replay) return replay;
        var count = await db.ChatSessions.AsNoTracking().Where(row => row.ProjectId == projectId && row.Id == sessionId)
            .Select(row => (int?)row.TurnCount).SingleOrDefaultAsync(ct);
        if (count is null) return Results.NotFound();
        if (count >= MaxTurns) return SessionFull();
        var settings = await db.Projects.AsNoTracking().Where(row => row.Id == projectId)
            .Select(row => new { row.BackendStack, row.FrontendStack, row.GitHubRepository, row.Version }).SingleAsync(ct);
        if (settings is not { BackendStack: ".NET", FrontendStack: "React" })
            return Conflict("Set .NET and React in Delivery settings before preparing this starter.");
        var candidate = await bootstrap.Check(projectId, settings.GitHubRepository, ct);
        if (candidate.Target is not { } target) return Conflict(candidate.Error ?? "The starter repository could not be verified.");
        OpenCodeModelProbe.PlanningProposal proposal = new("feature", "Bootstrap DishRating .NET + React",
            "Initialize the configured DishRating repository with an ASP.NET Core API, a React dish list and a verified build profile.",
            ["Both the API and React application build.", "The health and dishes endpoints and the React data loader pass checks.", "The tested starter is committed to a new local branch."],
            ["Use demo data; no database or sign-in is needed for the starter."],
            [new("api", "backend", "Set up the .NET API", "Add health and dish list endpoints.", []),
             new("web", "frontend", "Set up the React app", "Show the API's dishes and handle loading and errors.", ["api"]),
             new("checks", "qa", "Build and verify the starter", "Run the offline .NET and React build and test profile.", ["api", "web"])]);
        return await PersistTurn(projectId, sessionId, input, text, db, clock,
            new("LocalBootstrap", [], false, null, Guidance: "Prism will use your saved .NET + React stack and the verified DishRating starter. Approve once to generate it, run the checks, and save the local branch.",
                Plan: new(input.RequestId, input.RequestId, proposal, [], PlaybookVersion, settings.Version, target, DotNetReactBootstrap.Profile),
                PlanningKind: "proposal", SourceRequest: input.Sources), ct, count);
    }

    /// <summary>Runs only a saved bootstrap approval for the same project, session, and repository version.</summary>
    private static Task<IResult> RunBootstrap(Guid projectId, Guid sessionId, Guid version, ExecutePlanInput input,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap bootstrap, RatingCodingPilot pilot, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved) return Invalid("approved", "Approve the starter before running it.");
            if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is already running.");
            try
            {
                if (!await db.ChatPlanReceipts.AsNoTracking().AnyAsync(row => row.ProjectId == projectId && row.SessionId == sessionId && row.PlanVersion == version, ct))
                    return Conflict("Review and approve the starter plan first.");
                var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
                    && row.SessionId == sessionId && row.Id == version && row.Intent == PlanIntent, ct);
                if (turn is null || ToTurn(turn).Reply.Plan is not { RunProfile: DotNetReactBootstrap.Profile, CodingTarget: { } target } plan
                    || plan.PlaybookVersion != PlaybookVersion)
                    return Conflict("The approved plan is not a starter plan.");
                var current = await db.Projects.AsNoTracking().Where(row => row.Id == projectId)
                    .Select(row => new { row.Version, row.GitHubRepository }).SingleOrDefaultAsync(ct);
                if (current?.Version != plan.ProjectVersion || !string.Equals(GitHubRepoRef.Parse(current?.GitHubRepository),
                        target.Repository, StringComparison.OrdinalIgnoreCase))
                    return Conflict("Delivery settings changed. Draft a new starter plan.");
                return Results.Ok(await bootstrap.Execute(projectId, version, target, ct));
            }
            finally { pilot.Slot.Release(); }
        });

    private static Task<IResult> BootstrapDeliveryStatus(Guid projectId, Guid sessionId, Guid version,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap bootstrap, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var plan = await ApprovedBootstrap(projectId, sessionId, version, db, ct);
            if (plan?.CodingTarget is not { } target) return Results.NotFound();
            return await bootstrap.FindArtifact(projectId, version, target.Repository, ct) is { } artifact ? Results.Ok(artifact) : Results.NotFound();
        });

    /// <summary>Publishes only the exact approved starter and adds its issue to the reviewed active board.</summary>
    private static Task<IResult> PublishBootstrap(Guid projectId, Guid sessionId, Guid version, BootstrapPublishInput input,
        DevPrismDbContext db, IConfiguration configuration, DotNetReactBootstrap bootstrap, RatingCodingPilot pilot,
        GitHubAuthorization github, ILoggerFactory logs, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
        {
            if (!input.Approved || !DotNetReactBootstrap.ValidPublishBranch(input.Branch) || !GitHubRepoReader.ValidCommit(input.Commit))
                return Invalid("branch", "Approve the tested commit and choose a new prism/ or feature/ branch.");
            if (!pilot.Slot.Wait(0)) return Conflict("Another coding operation is already running.");
            try
            {
                var plan = await ApprovedBootstrap(projectId, sessionId, version, db, ct);
                if (plan?.CodingTarget is not { } target) return Conflict("Approve and build the starter before publishing.");
                var current = await db.Projects.AsNoTracking().Where(row => row.Id == projectId)
                    .Select(row => new { row.Version, row.GitHubRepository }).SingleOrDefaultAsync(ct);
                if (current?.Version != plan.ProjectVersion || !string.Equals(GitHubRepoRef.Parse(current?.GitHubRepository),
                    target.Repository, StringComparison.OrdinalIgnoreCase)) return Conflict("Delivery settings changed. Review a new starter plan.");
                var active = await ProjectTrackerEndpoints.LoadActive(projectId, db, ct);
                if (active is null || active.Version != input.TrackerVersion || active.Provider != SourceSelection.GitHub
                    || !SourceSelection.TryRead(active.Provider, active.ScopeKey, out var source)
                    || !GitHubProjectRef.TryParse(new Uri(source.SourceUrl), out var board))
                    return Conflict("The active GitHub board changed. Review the current board before publishing.");

                var result = await bootstrap.Deliver(projectId, version, target, input.Branch!, input.Commit!, board, github.Token, ct);
                if (result is { Status: "BoardPermissionRequired" or "BoardUnconfirmed", IssueUrl: { } issue })
                {
                    // The existing read grant can confirm that GitHub's native Auto-add workflow did the board write.
                    var observed = await GitHubProjectsEndpoints.ObserveSelection(projectId, active.Id, github, db, logs, ct);
                    if (observed.Observation?.Board?.Items.Any(item => string.Equals(item.Url, issue, StringComparison.OrdinalIgnoreCase)) == true)
                        result = result with { Status = "Delivered", Message = "Branch published and issue verified on the project board.", BoardUrl = board.Url };
                }
                await bootstrap.RecordDelivery(projectId, target.Repository, input.Branch!, input.Commit!, result, ct);
                return Results.Ok(result);
            }
            finally { pilot.Slot.Release(); }
        });

    private static async Task<PlanRevision?> ApprovedBootstrap(Guid projectId, Guid sessionId, Guid version, DevPrismDbContext db, CancellationToken ct)
    {
        if (!await db.ChatPlanReceipts.AsNoTracking().AnyAsync(row => row.ProjectId == projectId && row.SessionId == sessionId && row.PlanVersion == version, ct))
            return null;
        var turn = await db.ChatTurns.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId
            && row.SessionId == sessionId && row.Id == version && row.Intent == PlanIntent, ct);
        return turn is not null && ToTurn(turn).Reply.Plan is { RunProfile: DotNetReactBootstrap.Profile, PlaybookVersion: PlaybookVersion } plan ? plan : null;
    }

    internal sealed record BootstrapPublishInput(bool Approved, string? Branch, string? Commit, Guid TrackerVersion);
}
