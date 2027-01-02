namespace DevPrism.Api.Mcp;

using System.Security.Cryptography;
using System.Security.Claims;
using System.Text.Json;
using DevPrism.Api.Local;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class GitHubProjectsEndpoints
{
    internal static void MapGitHubProjects(this RouteGroupBuilder api, WebApplication app)
    {
        var github = api.MapGroup("/mcp/github");
        github.MapGet("/status", CheckStatus).Produces<Status>();
        github.MapPut("/credentials", SaveCredentials).Produces<Status>().ProducesValidationProblem();
        github.MapDelete("/credentials", RemoveCredentials).Produces<Status>();
        github.MapPost("/connect", Connect).Produces<AuthorizationStart>();
        github.MapPost("/disconnect", Disconnect).Produces<Status>();
        api.MapPost("/projects/{projectId:guid}/mcp/github/boards/{selectionId:guid}/read", ReadBoard).AllowProjectMember()
            .Produces<GitHubProjectsRemote.Observation>()
            .Produces<GitHubProjectsRemote.Observation>(401).Produces<GitHubProjectsRemote.Observation>(403)
            .Produces<GitHubProjectsRemote.Observation>(404).Produces<GitHubProjectsRemote.Observation>(429)
            .Produces<GitHubProjectsRemote.Observation>(500).Produces<GitHubProjectsRemote.Observation>(502)
            .Produces<GitHubProjectsRemote.Observation>(504).ProducesProblem(409).ProducesProblem(503);
        app.MapGet(GitHubAuthorization.Callback, Complete).RequireAuthorization(policy => policy.RequireRole(WorkspaceAccess.Manager)).ExcludeFromDescription();
    }

    private static Status Describe(GitHubCredentials credentials, GitHubAuthorization auth, TimeProvider clock)
    {
        var configuration = credentials.Describe();
        var token = auth.Token;
        var observation = token is null ? null : auth.Observation(token);
        var state = token is null ? "NotConnected" : ConnectionVerification.VisibleState(observation?.State ?? "NotChecked", observation?.CheckedAt, clock.GetUtcNow());
        return new(configuration.Configured, configuration.CanEdit, configuration.Source, state == "Connected", token?.CanWriteProjects == true,
            token is not null, state, observation?.CheckedAt);
    }

    // Separate from the board/read/write gate: an automatic handshake must not block an operator action.
    private static async Task<Status> CheckStatus(GitHubCredentials credentials, GitHubAuthorization auth, TimeProvider clock,
        ILoggerFactory logs, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (auth.Token is { } token && Due(token) && auth.VerificationGate.Wait(0))
        {
            try
            {
                if (ReferenceEquals(token, auth.Token) && Due(token))
                {
                    var startedAt = clock.GetUtcNow();
                    var result = await GitHubProjectsRemote.Read(token, null, logs.CreateLogger("DevPrism.GitHubProjects"), ct);
                    auth.Observe(token, result.Status, startedAt);
                }
            }
            finally { auth.VerificationGate.Release(); }
        }
        return Describe(credentials, auth, clock);

        bool Due(McpSessionState.AccessToken candidate)
        {
            var observation = auth.Observation(candidate);
            return ConnectionVerification.IsDue(observation?.State ?? "NotChecked", observation?.CheckedAt, clock.GetUtcNow());
        }
    }

    private static async Task<IResult> SaveCredentials(HttpRequest request, GitHubCredentials credentials,
        GitHubAuthorization auth, TimeProvider clock, CancellationToken ct)
    {
        CredentialInput? input;
        try { input = request.HasJsonContentType() ? await request.ReadFromJsonAsync<CredentialInput>(ct) : null; }
        catch (JsonException) { input = null; }
        var id = input?.ClientId?.Trim();
        var secret = input?.ClientSecret;
        if (!LocalOAuthCredentials.Valid(id) || !LocalOAuthCredentials.Valid(secret))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["credentials"] = ["Enter a Client ID and Client Secret without spaces or control characters."] });
        return ChangeCredentials(credentials, auth, clock, () => credentials.Save(new(id!, secret!)));
    }

    private static IResult RemoveCredentials(GitHubCredentials credentials, GitHubAuthorization auth, TimeProvider clock) =>
        ChangeCredentials(credentials, auth, clock, credentials.Remove);

    private static IResult ChangeCredentials(GitHubCredentials credentials, GitHubAuthorization auth, TimeProvider clock, Action change)
    {
        if (!credentials.CanEdit) return Results.Problem(statusCode: 409, title: "GitHub credentials cannot be managed on this PC");
        if (!auth.Gate.Wait(0)) return McpOperations.Busy();
        try
        {
            change();
            auth.Clear();
            return Results.Ok(Describe(credentials, auth, clock));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { return Results.Problem(statusCode: 503, title: "Protected GitHub credential storage is unavailable"); }
        finally { auth.Gate.Release(); }
    }

    private static async Task<IResult> Connect(StartInput input, HttpContext context, GitHubCredentials credentials,
        GitHubAuthorization auth, DevPrismDbContext db, CancellationToken ct)
    {
        if (!auth.Gate.Wait(0)) return McpOperations.Busy();
        try
        {
            if (credentials.Current is null) return Results.Problem(statusCode: 409, title: "Set up a GitHub OAuth app on this PC first");
            if (input.ProjectId is Guid project && !await SourceSelectionEndpoints.OwnsProject(db, project, ct)) return Results.NotFound();
            if (input.PublicationFeature is Guid feature && (input.ProjectId is not Guid projectId
                || !await db.ProjectMemberships.AnyAsync(row => row.ProjectId == projectId && row.UserId == db.WorkspaceUserId && row.CanManageProject, ct)
                || !await db.Features.AnyAsync(row => row.ProjectId == projectId && row.Id == feature, ct))) return Results.NotFound();
            if ((input.ReturnToWizard || input.ReturnToSetup || input.ReturnToCode || input.ReturnToConnections || input.ReturnToSuggestions) && (!input.CreateRepository || input.ProjectId is not Guid managedProject
                || !await db.ProjectMemberships.AnyAsync(row => row.ProjectId == managedProject && row.UserId == db.WorkspaceUserId && row.CanManageProject, ct)))
                return Results.NotFound();
            if (input.ReturnToConnections || input.ReturnToSuggestions)
            {
                if (input.WriteProjects || input.PublicationFeature is not null || input.ReturnToWizard || input.ReturnToSetup
                    || input.ReturnToCode || input.ReturnToTeamReview || input.PreviewAction is not null || input.ReturnToConnections && input.ReturnToSuggestions)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["returnToConnections"] = ["Choose a single repository authorization destination."] });
                var destination = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == input.ProjectId, ct);
                if (destination is null || GitHubRepoRef.Parse(destination.GitHubRepository) is not { } repo
                    || !ProjectEndpoints.IsProvisionedRepository(destination, repo)) return Results.NotFound();
            }
            if (input.PreviewAction is not null)
            {
                if (input.PreviewAction is not ("start" or "restart") || !input.CreateRepository || input.WriteProjects || input.PublicationFeature is not null
                    || input.ReturnToWizard || input.ReturnToSetup || input.ReturnToCode || input.ReturnToTeamReview)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["previewAction"] = ["Choose a single App preview action."] });
                if (input.ProjectId is not Guid previewProject || !await db.ProjectMemberships.AnyAsync(row => row.ProjectId == previewProject
                    && row.UserId == db.WorkspaceUserId && row.CanManageProject, ct)) return Results.NotFound();
                var target = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == previewProject, ct);
                if (target is null || ProjectEndpoints.ManagedSource(target) is null) return Results.NotFound();
            }
            var (url, state) = auth.Start(input.ProjectId, input.WriteProjects, input.CreateRepository, publicationFeature: input.PublicationFeature,
                returnToTeamReview: input.ReturnToTeamReview, returnToWizard: input.ReturnToWizard, returnToSetup: input.ReturnToSetup, returnToCode: input.ReturnToCode,
                previewAction: input.PreviewAction, returnToConnections: input.ReturnToConnections, returnToSuggestions: input.ReturnToSuggestions);
            context.Response.Cookies.Append(GitHubAuthorization.Cookie, state, CallbackCookie());
            return Results.Ok(new AuthorizationStart(url));
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException) { return DatabaseUnavailable(); }
        finally { auth.Gate.Release(); }
    }

    private static async Task<IResult> Complete(HttpContext context, GitHubAuthorization auth, DevPrismDbContext db,
        ILoggerFactory logs, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        if (!auth.Gate.Wait(0)) return Return(null, "busy");
        try
        {
            var query = context.Request.Query;
            var state = query["state"];
            var attempt = state.Count == 1 ? auth.Take(state[0], context.Request.Cookies[GitHubAuthorization.Cookie]) : null;
            if (attempt is null) return Return(null, "expired");
            context.Response.Cookies.Delete(GitHubAuthorization.Cookie, CallbackCookie());
            IResult Finish(string status) => attempt.CleanupActor is not null && attempt.ProjectId is Guid cleanupProject
                ? Results.Redirect($"/projects/{cleanupProject:D}/details?cleanupAuth={status}")
                : attempt.ReturnToSetup && attempt.ProjectId is Guid setupProject
                    ? Results.Redirect(attempt.PublicationFeature is Guid delivery
                        ? $"/projects/{setupProject:D}/features/{delivery:D}?tab=delivery&repositoryAuth={status}"
                        : $"/projects/{setupProject:D}/details?repositoryAuth={status}")
                   : attempt.ReturnToCode && attempt.ProjectId is Guid codeProject
                       ? Results.Redirect($"/projects/{codeProject:D}/code?repositoryAuth={status}")
                   : attempt.ReturnToConnections && attempt.ProjectId is Guid connectionsProject
                       ? Results.Redirect($"/projects/{connectionsProject:D}/connections?settings=1&provider=github&repositoryAuth={status}")
                   : attempt.ReturnToSuggestions && attempt.ProjectId is Guid suggestionsProject
                       ? Results.Redirect($"/projects/{suggestionsProject:D}/features?view=suggestions&repositoryAuth={status}")
                  : attempt.PreviewAction is { } previewAction && attempt.ProjectId is Guid previewProject
                      ? Results.Redirect($"/projects/{previewProject:D}/preview?repositoryAuth={status}&previewAction={previewAction}")
                 : attempt.ReturnToWizard && attempt.ProjectId is Guid wizardProject
                    ? Results.Redirect($"/projects/{wizardProject:D}/features/new?repositoryAuth={status}"
                        + (attempt.PublicationFeature is Guid brief ? $"&brief={brief:D}" : ""))
                 : attempt.PublicationFeature is Guid feature && attempt.ProjectId is Guid publicationProject
                     ? Results.Redirect(attempt.ReturnToTeamReview
                         ? $"/projects/{publicationProject:D}/features/{feature:D}?tab=team-review&repositoryAuth={status}"
                         : $"/projects/{publicationProject:D}/features/{feature:D}?tab=overview&publicationAuth={status}")
                     : attempt.CreateRepository ? Results.Redirect("/projects?new=1&repositoryAuth=" + status) : Return(attempt.ProjectId, status);
            if (query.ContainsKey("error")) return Finish("cancelled");
            if (query["code"] is not { Count: 1 } codes || codes[0] is not { } code) return Finish("failed");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(35));
            try
            {
                // The OAuth callback is outside the workspace API group.
                var fromDelivery = attempt.ReturnToSetup && attempt.PublicationFeature is not null;
                var verifyRepository = fromDelivery || attempt.ReturnToConnections || attempt.ReturnToSuggestions || attempt.PreviewAction is not null;
                if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)
                    || verifyRepository && !context.User.IsInRole(WorkspaceAccess.Manager)
                    || attempt.CleanupActor is Guid expectedActor && actor != expectedActor) return Finish("failed");
                if (attempt.ProjectId is Guid project && !await db.ProjectMemberships.AnyAsync(row => row.ProjectId == project
                    && row.UserId == actor && (attempt.CleanupActor == null && attempt.PublicationFeature == null && !attempt.ReturnToWizard && !attempt.ReturnToSetup && !attempt.ReturnToCode && !verifyRepository
                        || row.CanManageProject), deadline.Token))
                    return Finish("failed");
                var token = await auth.Exchange(code, attempt, deadline.Token);
                if (token is null) return Finish("failed");
                if (attempt.CleanupActor is not null && attempt.ProjectId is Guid target)
                {
                    if (await GitHubRepositoryProvisioning.Owner(token, deadline.Token) is not { } owner
                        || await ProjectEndpoints.CleanupGitHubOwner(target, db, deadline.Token) is not { } approved
                        || !string.Equals(owner, approved, StringComparison.OrdinalIgnoreCase)) return Finish("unverified");
                    auth.AcceptDeletion(target, actor, owner, token);
                    return Finish("connected");
                }
                if (attempt.CreateRepository)
                {
                    if (await GitHubRepositoryProvisioning.Owner(token, deadline.Token) is not { } owner) return Finish("unverified");
                    if ((attempt.PublicationFeature is not null || attempt.ReturnToWizard || attempt.ReturnToSetup || attempt.ReturnToCode || verifyRepository)
                        && attempt.ProjectId is Guid publicationId)
                    {
                        var destination = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == publicationId, deadline.Token);
                        if (destination is null || GitHubRepoRef.Parse(destination.GitHubRepository) is not { } repo
                            || !ProjectEndpoints.IsProvisionedRepository(destination, repo)
                            || !string.Equals(repo.Split('/')[0], owner, StringComparison.OrdinalIgnoreCase)) return Finish("unverified");
                        if (verifyRepository)
                        {
                            var source = ProjectEndpoints.ManagedSource(destination);
                            if (source is null && (fromDelivery || attempt.PreviewAction is not null)) return Finish("unverified");
                            var node = await GitHubRepositoryProvisioning.VerifiedNode(repo, destination.Id, token, deadline.Token);
                            if (node is null || source is not null && node != source.RepositoryNode) return Finish("unverified");
                        }
                    }
                    auth.AcceptRepository(token, owner);
                    return Finish("connected");
                }
                var verification = await GitHubProjectsRemote.Read(token, null, logs.CreateLogger("DevPrism.GitHubProjects"), deadline.Token);
                if (verification.Status != "Connected") return Finish("unverified");
                auth.Accept(token);
                return Finish("connected");
            }
            catch (Exception) when (!ct.IsCancellationRequested) { return Finish("failed"); }
        }
        finally { auth.Gate.Release(); }
    }

    private static IResult Disconnect(GitHubCredentials credentials, GitHubAuthorization auth, TimeProvider clock)
    {
        if (!auth.Gate.Wait(0)) return McpOperations.Busy();
        try { auth.Clear(); return Results.Ok(Describe(credentials, auth, clock)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { return Results.Problem(statusCode: 503, title: "Could not remove the saved GitHub session on this PC."); }
        finally { auth.Gate.Release(); }
    }

    /// <summary>Reads a saved, project-scoped GitHub selection. Also used for the active tracker board.</summary>
    private static Task<IResult> ReadBoard(Guid projectId, Guid selectionId, GitHubAuthorization auth,
        DevPrismDbContext db, ILoggerFactory logs, CancellationToken ct) => ReadSelection(projectId, selectionId, auth, db, logs, ct);

    /// <summary>Optionally decorates a verified active-board observation with local metadata before returning it.</summary>
    internal static async Task<IResult> ReadSelection(Guid projectId, Guid selectionId, GitHubAuthorization auth,
        DevPrismDbContext db, ILoggerFactory logs, CancellationToken ct,
        Func<GitHubProjectsRemote.Board, Task<GitHubProjectsRemote.Board>>? decorate = null)
    {
        var result = await ObserveSelection(projectId, selectionId, auth, db, logs, ct, decorate);
        return result.Error ?? BoardResponse(result.Observation!);
    }

    /// <summary>Returns the same scoped read to callers that need a smaller projection than the board endpoint.</summary>
    internal static async Task<(GitHubProjectsRemote.Observation? Observation, IResult? Error)> ObserveSelection(Guid projectId,
        Guid selectionId, GitHubAuthorization auth, DevPrismDbContext db, ILoggerFactory logs, CancellationToken ct,
        Func<GitHubProjectsRemote.Board, Task<GitHubProjectsRemote.Board>>? decorate = null)
    {
        if (!auth.Gate.Wait(0)) return (null, McpOperations.Busy());
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return (null, Results.NotFound());
            var scoped = await SourceSelectionEndpoints.SavedSelections(db, projectId).AsNoTracking()
                .Where(row => row.Id == selectionId && row.Provider == SourceSelection.GitHub)
                .Select(row => row.ScopeKey).SingleOrDefaultAsync(ct);
            if (scoped is null || !SourceSelection.TryRead(SourceSelection.GitHub, scoped, out var selection)
                || !GitHubProjectRef.TryParse(new Uri(selection.SourceUrl), out var project)) return (null, Results.NotFound());
            if (await ProjectEndpoints.BoardGrant(projectId, project, db, auth, ct) is not { } token)
                return (new("SignInRequired"), null);
            var result = await GitHubProjectsRemote.Read(token, project, logs.CreateLogger("DevPrism.GitHubProjects"), ct);
            if (result.Status == "SignInRequired" && token == auth.Token) auth.ForgetToken();
            if (decorate is not null && result is { Status: "Connected", Board: { } board })
                result = result with { Board = await decorate(board) };
            return (result, null);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException) { return (null, DatabaseUnavailable()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { return (null, Results.Problem(statusCode: 503, title: "Could not remove the rejected GitHub session on this PC.")); }
        finally { auth.Gate.Release(); }
    }

    private static IResult BoardResponse(GitHubProjectsRemote.Observation observation) => Results.Json(observation,
        statusCode: observation.Status switch
        {
            "Connected" when observation.Board is not null => StatusCodes.Status200OK,
            "SignInRequired" => StatusCodes.Status401Unauthorized,
            "AccessDenied" => StatusCodes.Status403Forbidden,
            "BoardNotAccessible" => StatusCodes.Status404NotFound,
            "RateLimited" => StatusCodes.Status429TooManyRequests,
            "ReadTimedOut" => StatusCodes.Status504GatewayTimeout,
            "ReadFailed" => StatusCodes.Status500InternalServerError,
            _ => StatusCodes.Status502BadGateway,
        });

    private static IResult Return(Guid? projectId, string status) => Results.Redirect(
        (projectId is Guid id ? $"/projects/{id:D}/connections" : "/settings/mcp") + "?githubAuth=" + status);

    internal static CookieOptions CallbackCookie() => new()
    {
        Path = GitHubAuthorization.Callback, Secure = true, HttpOnly = true,
        SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromMinutes(10),
    };

    private static IResult DatabaseUnavailable() => Results.Problem(statusCode: 503, title: "The local project database is unavailable");
    internal sealed record Status(bool Configured, bool CanEdit, string Source, bool Connected, bool CanWriteProjects,
        bool SessionSaved, string State, DateTimeOffset? CheckedAt);
    private sealed record CredentialInput(string? ClientId, string? ClientSecret);
    private sealed record StartInput(Guid? ProjectId, bool WriteProjects = false, bool CreateRepository = false, Guid? PublicationFeature = null,
        bool ReturnToTeamReview = false, bool ReturnToWizard = false, bool ReturnToSetup = false, bool ReturnToCode = false,
        string? PreviewAction = null, bool ReturnToConnections = false, bool ReturnToSuggestions = false);
    private sealed record AuthorizationStart(string AuthorizationUrl);
}
