// ADR-42. Check selected destinations, journal approved provisioning, and attach confirmed provider resources.
namespace DevPrism.Api.Projects;

using System.Collections.Concurrent;
using System.Text.Json;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class ProjectEndpoints
{
    internal sealed record SetupInput(string? GitHubOwner, Guid? PenpotTeam, long? GrafanaOrganization, bool? GitHubAutoSync = null);
    internal sealed record SetupOptions(string? GitHubOwner, PenpotLocal.DesignTeam[] PenpotTeams, long? GrafanaOrganization, string? GrafanaStatus = null);
    internal sealed record SetupLink(string Provider, string State, string Target, string? Url = null, Guid? ResourceId = null, string? BoardViewUrl = null,
        string? CanvasUrl = null, bool CanvasCreateStarted = false);
    private const string GitHubBoard = "GitHubBoard";
    private static readonly ConcurrentDictionary<Guid, byte> SetupInProgress = new();
    private sealed record SetupJournal(SetupInput Approved, SetupLink[] Links, string? BackendStack = null, string? FrontendStack = null,
        CleanupReceipt[]? Cleanup = null, DeliveryCheckpoint? Delivery = null);

    /// <summary>Each selected integration can be checked independently; the unfiltered route remains available.</summary>
    private static async Task<IResult> ReadSetup(string? provider, GitHubAuthorization github, PenpotLocalSession penpot, GrafanaLocalSession grafana, CancellationToken ct)
    {
        if (provider is not (null or "github" or "penpot" or "grafana"))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["provider"] = ["Choose github, penpot or grafana."] });
        var grant = github.RepositoryGrant;
        var penpotToken = penpot.Token;
        var grafanaToken = grafana.Token;
        var setup = await ObserveSetup(provider is null or "github" ? grant : null,
            provider is null or "penpot" ? penpotToken : null, provider is null or "grafana" ? grafanaToken : null, ct);
        return Results.Ok(setup with
        {
            GitHubOwner = grant == github.RepositoryGrant ? setup.GitHubOwner : null,
            PenpotTeams = penpotToken == penpot.Token ? setup.PenpotTeams : [],
            GrafanaOrganization = grafanaToken == grafana.Token ? setup.GrafanaOrganization : null,
            GrafanaStatus = provider is null or "grafana" ? grafanaToken == grafana.Token ? setup.GrafanaStatus : "TokenChanged" : null,
        });
    }

    private static async Task<SetupOptions> ObserveSetup(McpSessionState.AccessToken? github, string? penpot, string? grafana, CancellationToken ct)
    {
        var owner = github is null ? Task.FromResult<string?>(null) : GitHubRepositoryProvisioning.Owner(github, ct);
        var teams = penpot is null ? Task.FromResult<PenpotLocal.DesignTeam[]?>(null) : PenpotLocal.EditableTeams(penpot, ct);
        var org = grafana is null ? Task.FromResult(new GrafanaFolderProvisioning.FolderAccess("TokenRequired")) : GrafanaFolderProvisioning.CheckAccess(grafana, ct);
        await Task.WhenAll(owner, teams, org);
        var access = await org;
        return new(await owner, await teams ?? [], access.Organization, access.Status);
    }

    /// <summary>Persists the local project before any external command; the same operation never dispatches twice.</summary>
    private static async Task<IResult> CreateWithSetup(Guid? operation, string name, string slug, TechnologyStack stack, string? starter, SetupInput input,
        DevPrismDbContext db, IConfiguration config, TimeProvider clock, GitHubAuthorization github, PenpotLocalSession penpot,
        GrafanaLocalSession grafana, CancellationToken ct)
    {
        if (operation is not Guid id || id == Guid.Empty || name.Any(char.IsControl)
            || input is { GitHubOwner: null, PenpotTeam: null, GrafanaOrganization: null })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["setup"] = ["Review at least one integration and use a valid operation ID and name."] });
        if (!SetupInProgress.TryAdd(id, 0)) return SetupConflict("Project setup is still in progress. Check the project list before retrying.");

        try
        {
            var approved = input.GitHubOwner is not null && input.GitHubAutoSync is null ? input with { GitHubAutoSync = true } : input;
            var prior = await db.Projects.SingleOrDefaultAsync(row => row.Id == id && row.OwnerId == db.WorkspaceUserId, ct);
            if (prior is not null)
                return prior.Name == name && prior.Slug == slug && Journal(prior) is { } saved && (saved.Approved == input || saved.Approved == approved)
                    && saved.BackendStack == stack.Backend && saved.FrontendStack == stack.Frontend && prior.StarterTemplate == starter
                    ? Results.Ok(Summarize(prior, config, true)) : SetupConflict("This create request was already used for a different project.");

            var grant = github.RepositoryGrant;
            var penpotToken = penpot.Token;
            var grafanaToken = grafana.Token;
            var checkedSetup = await ObserveSetup(input.GitHubOwner is null ? null : grant,
                input.PenpotTeam is null ? null : penpotToken, input.GrafanaOrganization is null ? null : grafanaToken, ct);
            if (input.GitHubOwner is { } owner && (owner != checkedSetup.GitHubOwner || grant != github.RepositoryGrant))
                return SetupConflict("Authorize GitHub repository and project creation for the reviewed account first.");
            if (input.PenpotTeam is Guid team && (!checkedSetup.PenpotTeams.Any(item => item.Id == team) || penpotToken != penpot.Token))
                return SetupConflict("Connect Penpot and select a team with edit access first.");
            if (input.GrafanaOrganization is long organization && (organization != checkedSetup.GrafanaOrganization || grafanaToken != grafana.Token))
                return SetupConflict("Connect Grafana with folder creation permission in the reviewed organization first.");

            var links = new List<SetupLink>();
            if (input.GitHubOwner is { } login)
            {
                links.Add(new("GitHub", "Unconfirmed", $"{login}/{slug}"));
                links.Add(new(GitHubBoard, "Unconfirmed", ProvisionedTitle(name, id, 55)));
            }
            if (input.PenpotTeam is not null) links.Add(new("Penpot", "Unconfirmed", ProvisionedTitle(name, id)));
            if (input.GrafanaOrganization is not null) links.Add(new("Grafana", "Unconfirmed", ProvisionedTitle(name, id)));
            var journal = new SetupJournal(approved, [.. links], stack.Backend, stack.Frontend);
            var row = new ProjectRecord { Id = id, OwnerId = db.WorkspaceUserId!.Value, Name = name, Slug = slug,
                CreatedAt = clock.GetUtcNow(), Provisioning = JsonSerializer.Serialize(journal), BackendStack = stack.Backend,
                FrontendStack = stack.Frontend, StarterTemplate = starter };
            db.Projects.Add(row);
            db.ProjectMemberships.Add(new() { ProjectId = id, UserId = row.OwnerId, CanManageProject = true });
            await db.SaveChangesAsync(ct);

            // Each write is single-shot; even a lost response can be observed later by its recorded identity.
            foreach (var link in links)
            {
                var rejected = link.Provider switch
                {
                    "GitHub" when grant is not null && grant == github.RepositoryGrant => await GitHubRepositoryProvisioning.Create(link.Target, id, grant, CancellationToken.None),
                    GitHubBoard => await CreateProvisionedBoard(id, journal, link.Target, github, grant),
                    "Penpot" when penpotToken == penpot.Token => await PenpotLocal.CreateDesignProject(input.PenpotTeam!.Value, link.Target, penpotToken!, CancellationToken.None),
                    "Grafana" when grafanaToken == grafana.Token => await GrafanaFolderProvisioning.Create(FolderUid(id), link.Target, grafanaToken!, CancellationToken.None),
                    _ => true,
                };
                var observed = await ObserveLink(id, journal, link, github, penpot, grafana, CancellationToken.None);
                if (observed.Url is null && rejected) observed = observed with { State = "Rejected" };
                using var save = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                journal = await SaveLink(row, journal, observed, db, save.Token);
                if (observed.Provider == "Penpot" && penpotToken is not null && penpotToken == penpot.Token)
                    journal = await EnsurePenpotCanvas(row, journal, penpot, db, CancellationToken.None);
            }
            return Results.CreatedAtRoute("GetProject", new { projectId = id }, Summarize(row, config, true));
        }
        catch (DbUpdateConcurrencyException) { return SetupConflict("Project settings changed. Reopen the project and check the integration results."); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return SetupConflict("A project already uses this slug or create request. Open it from the project list."); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or OperationCanceledException or DbUpdateException { InnerException: NpgsqlException })
        { return Results.Problem(statusCode: 503, title: "Project setup could not be saved. Check the project list before trying again."); }
        finally { SetupInProgress.TryRemove(id, out _); }
    }

    /// <summary>Prepares the shared canvas in the already approved project. Unconfirmed writes are only read back.</summary>
    private static async Task<SetupJournal> EnsurePenpotCanvas(ProjectRecord row, SetupJournal journal, PenpotLocalSession session,
        DevPrismDbContext db, CancellationToken ct)
    {
        if (journal is not { Cleanup: null, Approved.PenpotTeam: Guid team }
            || journal.Links.FirstOrDefault(link => link.Provider == "Penpot") is not { State: "Created", ResourceId: Guid project, CanvasUrl: null } link
            || session.Token is not { } token) return journal;
        const string fileName = "Prism · Feature designs";
        var found = await PenpotLocal.FindDesignFile(project, fileName, token, ct);
        if (token != session.Token) return journal;
        if (found.Status == "Missing" && !link.CanvasCreateStarted)
        {
            link = link with { CanvasCreateStarted = true };
            journal = await SaveLink(row, journal, link, db, ct);
            if (token != session.Token) return journal;
            await PenpotLocal.CreateDesignFile(project, fileName, token, CancellationToken.None);
            found = await PenpotLocal.FindDesignFile(project, fileName, token, CancellationToken.None);
        }
        if (found.File is not Guid file || token != session.Token) return journal;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        return await SaveLink(row, journal, link with { CanvasUrl = PenpotLocal.DesignFileUrl(team, file) }, db, deadline.Token);
    }

    internal sealed record PenpotCanvasSetup(string? FileUrl = null);

    private static async Task<IResult> PreparePenpotCanvas(Guid projectId, PenpotCanvasSetup input, DevPrismDbContext db, IConfiguration config, PenpotLocalSession session, CancellationToken ct)
    {
        if (!SetupInProgress.TryAdd(projectId, 0)) return SetupConflict("Project setup is still in progress. Try again shortly.");
        try
        {
            var row = await WorkspaceAccess.Visible(db).SingleOrDefaultAsync(item => item.Id == projectId, ct);
            if (row is null) return Results.NotFound();
            if (Journal(row) is not { Cleanup: null, Approved.PenpotTeam: Guid team } journal
                || journal.Links.FirstOrDefault(link => link.Provider == "Penpot") is not { State: "Created", ResourceId: Guid penpotProject } link)
                return SetupConflict("This Prism project does not have a verified Penpot project.");
            if (session.Token is not { } token) return SetupConflict("Connect the local Penpot account first.");
            SetupJournal updated;
            if (input.FileUrl is { } url)
            {
                if (!SourceSelection.TryPenpotLink(url, out var file, out _, out var suppliedTeam) || suppliedTeam is Guid provided && provided != team)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["fileUrl"] = ["Enter a local Penpot editor file link."] });
                if (!await PenpotLocal.DesignProjectContainsFile(penpotProject, file, token, ct) || token != session.Token)
                    return SetupConflict("Choose an accessible file from this project's Penpot design space.");
                updated = await SaveLink(row, journal, link with { CanvasUrl = PenpotLocal.DesignFileUrl(team, file) }, db, ct);
            }
            else updated = await EnsurePenpotCanvas(row, journal, session, db, ct);
            return updated.Links.Any(link => link is { Provider: "Penpot", CanvasUrl: not null })
                ? Results.Ok(Summarize(row, config, true))
                : SetupConflict("Prism could not confirm the design file. Check your Penpot project and permissions before retrying.");
        }
        catch (DbUpdateConcurrencyException) { return SetupConflict("Project setup changed. Reload before trying again."); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException })
        { return DatabaseUnavailable(); }
        finally { SetupInProgress.TryRemove(projectId, out _); }
    }

    /// <summary>Dispatches board creation only for the repo just confirmed for this operation, under the same account.</summary>
    private static async Task<bool> CreateProvisionedBoard(Guid id, SetupJournal journal, string title,
        GitHubAuthorization github, McpSessionState.AccessToken? grant)
    {
        var repository = journal.Links.Single(item => item.Provider == "GitHub");
        if (grant is null || grant != github.RepositoryGrant || repository.State != "Created") return false;
        var account = await GitHubRepositoryProvisioning.Account(grant, CancellationToken.None);
        if (account is null || account.Login != journal.Approved.GitHubOwner || grant != github.RepositoryGrant) return false;
        var nodeId = await GitHubRepositoryProvisioning.VerifiedNode(repository.Target, id, grant, CancellationToken.None);
        if (nodeId is null || grant != github.RepositoryGrant) return false;
        return await GitHubBoardProvisioning.Create(account, repository.Target, nodeId, title, id, grant, CancellationToken.None);
    }

    private static async Task<IResult> RecheckSetup(Guid projectId, DevPrismDbContext db, IConfiguration config,
        GitHubAuthorization github, PenpotLocalSession penpot, GrafanaLocalSession grafana, CancellationToken ct)
    {
        if (!SetupInProgress.TryAdd(projectId, 0)) return SetupConflict("Project setup is still in progress. Try again shortly.");
        try
        {
            var row = await WorkspaceAccess.Visible(db).SingleOrDefaultAsync(item => item.Id == projectId, ct);
            if (row is null) return Results.NotFound();
            if (Journal(row) is { Cleanup: null } journal)
                foreach (var link in journal.Links.Where(link => link.State != "Created"))
                    journal = await SaveLink(row, journal, await ObserveLink(projectId, journal, link, github, penpot, grafana, ct), db, ct);
            return Results.Ok(Summarize(row, config, true));
        }
        catch (DbUpdateConcurrencyException) { return SetupConflict("Project setup changed. Reload before checking again."); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException })
        { return DatabaseUnavailable(); }
        finally { SetupInProgress.TryRemove(projectId, out _); }
    }

    /// <summary>Reads only the approved provider identity and its original resource marker.</summary>
    private static async Task<SetupLink> ObserveLink(Guid id, SetupJournal journal, SetupLink link,
        GitHubAuthorization github, PenpotLocalSession penpot, GrafanaLocalSession grafana, CancellationToken ct)
    {
        string? url = null;
        string? boardViewUrl = null;
        Guid? resourceId = null;
        var state = "Created";
        var approved = journal.Approved;
        switch (link.Provider)
        {
            case "GitHub" when github.RepositoryGrant is { } grant:
                if (await GitHubRepositoryProvisioning.Owner(grant, ct) == approved.GitHubOwner
                    && await GitHubRepositoryProvisioning.Verify(link.Target, id, grant, ct) is { } repository)
                    url = "https://github.com/" + repository;
                break;
            case GitHubBoard when github.RepositoryGrant is { } grant && approved.GitHubOwner is { } owner:
                var target = journal.Links.FirstOrDefault(item => item.Provider == "GitHub" && item.State == "Created")?.Target;
                if (target is not null && await GitHubBoardProvisioning.Verify(owner, target, link.Target, grant, ct) is { } board
                    && (link.Url is null || link.Url == board.Reference.Url))
                {
                    url = board.Reference.Url;
                    boardViewUrl = board.ViewUrl;
                    if (boardViewUrl is null) state = "ViewUnconfirmed";
                    else if (!board.HasReviewStatus) state = "ReviewStatusUnconfirmed";
                }
                break;
            case "Penpot" when penpot.Token is { } token && approved.PenpotTeam is Guid team:
                if (await PenpotLocal.VerifyDesignProject(team, link.Target, token, ct) is Guid project)
                {
                    url = PenpotLocal.DesignProjectUrl(team, project);
                    resourceId = project;
                }
                break;
            case "Grafana" when grafana.Token is { } token && approved.GrafanaOrganization is long org:
                if (await GrafanaFolderProvisioning.EditableOrganization(token, ct) == org
                    && await GrafanaFolderProvisioning.Verify(FolderUid(id), link.Target, token, ct))
                    url = GrafanaFolderProvisioning.FolderUrl(FolderUid(id), org);
                break;
        }
        return url is null ? link : link with { State = state, Url = url, ResourceId = resourceId, BoardViewUrl = boardViewUrl };
    }

    private static async Task<SetupJournal> SaveLink(ProjectRecord row, SetupJournal journal, SetupLink link, DevPrismDbContext db, CancellationToken ct)
    {
        if (journal.Links.Any(current => current == link)) return journal;
        var updated = journal with { Links = journal.Links.Select(current => current.Provider == link.Provider ? link : current).ToArray() };
        row.Provisioning = JsonSerializer.Serialize(updated);
        if (link is { Provider: "GitHub", State: "Created" } && row.GitHubRepository is null)
        {
            row.GitHubRepository = link.Target;
            row.Version++;
        }
        if (link.Provider == GitHubBoard && journal.Links.Single(item => item.Provider == GitHubBoard).Url is null
            && SourceSelection.TryParse(SourceSelection.GitHub, link.Url, out var source))
            await AttachProvisionedBoard(row.Id, source, journal.Approved.GitHubAutoSync == true, db, ct);
        await db.SaveChangesAsync(ct);
        return updated;
    }

    private static SetupJournal? Journal(ProjectRecord row) => row.Provisioning is { } json ? JsonSerializer.Deserialize<SetupJournal>(json) : null;

    /// <summary>Limits repository OAuth to the destination created and confirmed by this project's provisioning operation.</summary>
    internal static bool IsProvisionedRepository(ProjectRecord project, string repo) => Journal(project) is { Cleanup: null } journal
        && journal.Links.Any(link => link is { Provider: "GitHub", State: "Created" }
            && string.Equals(link.Target, repo, StringComparison.OrdinalIgnoreCase));

    internal static McpSessionState.AccessToken? ProvisionedRepositoryGrant(ProjectRecord project, string repo, GitHubAuthorization github) =>
        IsProvisionedRepository(project, repo) ? github.SetupGrantFor(repo.Split('/')[0]) : null;

    /// <summary>Allows the short-lived setup grant to read or update only this project's verified board.</summary>
    internal static async Task<McpSessionState.AccessToken?> BoardGrant(Guid projectId, GitHubProjectRef board,
        DevPrismDbContext db, GitHubAuthorization github, CancellationToken ct)
    {
        var standard = github.Token;
        if (board.OwnerType != "user" || github.SetupGrantFor(board.Owner) is not { CanWriteProjects: true } setup)
            return standard;

        var row = await db.Projects.AsNoTracking().SingleOrDefaultAsync(item => item.Id == projectId, ct);
        var provisioned = row is not null && Journal(row)?.Links.Any(link => link.Provider == GitHubBoard && link.Url == board.Url) == true;
        return provisioned && setup == github.SetupGrantFor(board.Owner) ? setup : github.Token;
    }

    /// <summary>Saves the verified board in Connections without replacing a tracker the operator already selected.</summary>
    private static async Task AttachProvisionedBoard(Guid projectId, SourceSelection source, bool autoSync, DevPrismDbContext db, CancellationToken ct)
    {
        var selection = await SourceSelectionEndpoints.SavedSelections(db, projectId)
            .SingleOrDefaultAsync(row => row.Provider == source.Provider && row.ScopeKey == source.ScopeKey, ct);
        if (selection is null)
        {
            selection = new() { Id = Guid.NewGuid(), ProjectId = projectId, Provider = source.Provider, ScopeKey = source.ScopeKey, Enabled = false };
            db.Connections.Add(selection);
        }
        if (!await db.ProjectTrackers.AnyAsync(row => row.ProjectId == projectId, ct))
            db.ProjectTrackers.Add(new() { ProjectId = projectId, SelectionId = selection.Id, Version = Guid.NewGuid(), AutoSync = autoSync });
    }
    /// <summary>Projects with a provisioned design space can write only to a file verified in that space.</summary>
    internal static async Task<bool> AllowsPenpotTarget(Guid projectId, PenpotCanvas.Target target, DevPrismDbContext db, PenpotLocalSession session, CancellationToken ct)
    {
        var row = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct);
        if (Journal(row) is not { } journal || journal.Links.FirstOrDefault(link => link.Provider == "Penpot") is not { State: "Created" } saved) return true;
        var token = session.Token;
        return token is not null && journal.Approved.PenpotTeam == target.Team && saved.ResourceId is Guid penpotProject
            && await PenpotLocal.DesignProjectContainsFile(penpotProject, target.File, token, ct) && token == session.Token;
    }

    /// <summary>Direct writes may only use the provisioned project's saved default file.</summary>
    internal static async Task<PenpotLocal.DirectCanvas> DirectPenpotTarget(Guid projectId, string? url, DevPrismDbContext db, string? token, CancellationToken ct)
    {
        var row = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct);
        if (Journal(row) is not { Cleanup: null } journal || journal.Approved.PenpotTeam is not Guid team
            || journal.Links.FirstOrDefault(link => link.Provider == "Penpot") is not { State: "Created", ResourceId: Guid space, CanvasUrl: { } canvas }
            || !SourceSelection.TryPenpotLink(canvas, out var file, out var defaultPage, out _)) return new("NoPenpotDesignFile");
        var page = defaultPage;
        if (!string.IsNullOrWhiteSpace(url))
        {
            if (!SourceSelection.TryPenpotLink(url, out var selected, out var selectedPage, out _) || selected != file) return new("DifferentTarget");
            page = selectedPage ?? defaultPage;
        }
        return token is null ? new("ConnectPenpotAccount") : await PenpotLocal.ReadDirectCanvas(space, team, file, page, token, ct);
    }
    /// <summary>Keeps provisioned names within both providers' limits without splitting a surrogate pair.</summary>
    private static string ProvisionedTitle(string name, Guid id, int limit = 140)
    {
        if (name.Length > limit)
        {
            var length = char.IsHighSurrogate(name[limit - 1]) ? limit - 1 : limit;
            name = name[..length].TrimEnd();
        }
        return $"{name} · Prism {id:N}";
    }
    private static string FolderUid(Guid id) => $"prism-{id:N}";
    private static IResult SetupConflict(string message) => Results.Problem(statusCode: 409, title: message);

    private static ProjectSummary Summarize(ProjectRecord row, IConfiguration config, bool canManage) => new(row.Id, row.Slug, row.Name,
        row.Version, row.BackendStack, row.FrontendStack, GitHubRepoRef.DeliveryTarget(row.GitHubRepository),
        DemoResetEndpoints.IsEnabled(row.Id, config), canManage, Journal(row)?.Links, row.StarterTemplate,
        canManage && !IsProtectedDemo(row.Id, config), IsProtectedDemo(row.Id, config) ? null : DeliverySetupFor(row));
}
