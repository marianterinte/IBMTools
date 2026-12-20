// ADR-44. Reviews and journals deletion of resources originally provisioned by this project.
namespace DevPrism.Api.Projects;

using System.Security.Cryptography;
using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class ProjectEndpoints
{
    internal sealed record CleanupAuthorization(string AuthorizationUrl);
    internal sealed record CleanupItem(string Provider, string Target, string? Url, string Status, string? Identity = null, string? Revision = null);
    internal sealed record CleanupReview(CleanupItem[] Resources, string? ReviewToken = null, string? Message = null);
    internal sealed record CleanupInput(string? Slug, string? ReviewToken);
    private sealed record CleanupStamp(Guid Project, Guid Actor, long Version, CleanupItem[] Resources);
    private sealed record CleanupReceipt(string Provider, string Identity, string Status);
    private sealed record CleanupCredentials(McpSessionState.AccessToken? GitHub, string? Penpot, string? Grafana);

    internal static async Task<string?> CleanupGitHubOwner(Guid id, DevPrismDbContext db, CancellationToken ct) =>
        await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct) is { } row
            ? Journal(row)?.Approved.GitHubOwner : null;

    private static async Task<IResult> AuthorizeCleanupGitHub(Guid projectId, DevPrismDbContext db, IConfiguration config, HttpContext context,
        GitHubCredentials credentials, GitHubAuthorization github, CancellationToken ct)
    {
        if (!context.CanManageProject()) return Results.Forbid();
        if (IsProtectedDemo(projectId, config) || await CleanupGitHubOwner(projectId, db, ct) is null) return Results.NotFound();
        if (credentials.Current is null) return DeleteConflict("Configure the GitHub OAuth app in Connectivity first.");
        if (!github.Gate.Wait(0)) return McpOperations.Busy();
        try
        {
            var (url, state) = github.Start(projectId, writeProjects: true, cleanupActor: db.WorkspaceUserId!.Value);
            context.Response.Cookies.Append(GitHubAuthorization.Cookie, state, GitHubProjectsEndpoints.CallbackCookie());
            return Results.Ok(new CleanupAuthorization(url));
        }
        finally { github.Gate.Release(); }
    }

    private static Task<IResult> ReviewCleanup(Guid projectId, HttpContext context, DevPrismDbContext db, IConfiguration config,
        RatingCodingPilot pilot, GitHubAuthorization github, PenpotLocalSession penpot, GrafanaLocalSession grafana,
        IDataProtectionProvider protection, CancellationToken ct) => WithCleanup(projectId, context, db, config, pilot, ct,
        async (project, journal, token) =>
        {
            var actor = db.WorkspaceUserId!.Value;
            var credentials = CleanupTokens(projectId, actor, journal, github, penpot, grafana);
            var resources = await ObserveCleanup(projectId, journal, credentials, db, token);
            var signed = resources.All(item => item.Status is "Ready" or "Deleted")
                ? CleanupProtector(protection).Protect(JsonSerializer.Serialize(new CleanupStamp(projectId, actor, project.Version, resources)), TimeSpan.FromMinutes(5)) : null;
            return Results.Ok(new CleanupReview(resources, signed));
        });

    private static Task<IResult> ExecuteCleanup(Guid projectId, CleanupInput input, HttpContext context, DevPrismDbContext db, IConfiguration config,
        RatingCodingPilot pilot, DishRatingPreview preview, GitHubAuthorization github, PenpotLocalSession penpot, GrafanaLocalSession grafana,
        IDataProtectionProvider protection, CancellationToken ct) => WithCleanup(projectId, context, db, config, pilot, ct,
        async (project, journal, token) =>
        {
            if (!string.Equals(input.Slug, project.Slug, StringComparison.Ordinal) || input.ReviewToken is not { Length: > 0 and <= 16384 })
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["slug"] = ["Type the exact project slug and confirm a fresh review."] });
            CleanupStamp? stamp;
            try { stamp = JsonSerializer.Deserialize<CleanupStamp>(CleanupProtector(protection).Unprotect(input.ReviewToken)); }
            catch (Exception error) when (error is CryptographicException or FormatException or JsonException) { stamp = null; }
            var actor = db.WorkspaceUserId!.Value;
            if (stamp is null || stamp.Project != projectId || stamp.Actor != actor || stamp.Version != project.Version)
                return DeleteConflict("The cleanup review expired, was used, or project settings changed. Review it again.");

            var credentials = CleanupTokens(projectId, actor, journal, github, penpot, grafana);
            var resources = await ObserveCleanup(projectId, journal, credentials, db, token);
            if (!resources.SequenceEqual(stamp.Resources) || resources.Any(item => item.Status is not ("Ready" or "Deleted")))
                return Results.Ok(new CleanupReview(resources, Message: "The reviewed resources changed. Open a new review."));

            // Consume the review before dispatch; after this point finish recording even if the browser closes.
            journal = journal with { Cleanup = journal.Cleanup ?? [] };
            await SaveCleanup(project, journal, db);
            for (var index = 0; index < resources.Length; index++)
            {
                var item = resources[index];
                if (item.Status == "Deleted") continue;
                using var step = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var current = CleanupTokens(projectId, actor, journal, github, penpot, grafana);
                if (credentials != current || !await db.ProjectMemberships.AnyAsync(member => member.ProjectId == projectId
                        && member.UserId == actor && member.CanManageProject, step.Token)
                    || await DemoResetEndpoints.HasActiveWork(projectId, db, step.Token)
                    || await SharedCleanupTarget(projectId, item.Provider, journal, db, step.Token)
                    || await InspectCleanup(projectId, journal, item.Provider, credentials, step.Token) != new CleanupObservation("Ready", item.Identity, item.Revision))
                {
                    resources[index] = item with { Status = "Changed" };
                    return Results.Ok(new CleanupReview(resources, Message: "Cleanup stopped. The project remains in Prism; review the remaining resources."));
                }

                // Record the exact target before issuing any destructive request.
                journal = await SaveCleanupReceipt(project, journal, new(item.Provider, item.Identity!, "Unconfirmed"), db);
                var outcome = await RemoveCleanupResource(item, credentials);
                if (outcome == "Accepted")
                {
                    journal = await SaveCleanupReceipt(project, journal, new(item.Provider, item.Identity!, "Accepted"), db);
                    outcome = await ConfirmCleanupRemoval(projectId, journal, item.Provider, credentials);
                }
                journal = await SaveCleanupReceipt(project, journal, new(item.Provider, item.Identity!, outcome), db);
                resources[index] = item with { Status = outcome == "Accepted" ? "DeletionNeedsVerification" : outcome };
                if (outcome != "Deleted")
                    return Results.Ok(new CleanupReview(resources, Message: "Cleanup stopped. The project remains in Prism; check the provider and review again."));
            }
            using var verification = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var verified = await ObserveCleanup(projectId, journal, CleanupTokens(projectId, actor, journal, github, penpot, grafana), db, verification.Token);
            if (verified.Any(item => item.Status != "Deleted"))
                return Results.Ok(new CleanupReview(verified, Message: "Prism could not reverify all provider deletions. The local project was kept."));
            return await DeleteLocal(projectId, new(project.Slug, project.Version), db, preview, CancellationToken.None);
        });

    /// <summary>Shares the delivery slot with local deletion and rejects protected or busy projects before provider access.</summary>
    private static async Task<IResult> WithCleanup(Guid id, HttpContext context, DevPrismDbContext db, IConfiguration config, RatingCodingPilot pilot,
        CancellationToken ct, Func<ProjectRecord, SetupJournal, CancellationToken, Task<IResult>> action)
    {
        if (!context.CanManageProject()) return Results.Forbid();
        if (!DatabaseConfigured(config)) return DatabaseUnavailable();
        if (IsProtectedDemo(id, config)) return DeleteConflict("This workstation demo project is protected from deletion.");
        if (!pilot.Slot.Wait(0)) return DeleteConflict("Wait for the active design or delivery operation to finish.");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var project = await WorkspaceAccess.Visible(db).SingleOrDefaultAsync(row => row.Id == id, deadline.Token);
            if (project is null) return Results.NotFound();
            if (Journal(project) is not { Links.Length: > 0 } journal) return DeleteConflict("This project has no resources provisioned by Prism.");
            if (SetupInProgress.ContainsKey(id) || await DemoResetEndpoints.HasActiveWork(id, db, deadline.Token))
                return DeleteConflict("Wait for project setup, sync or delivery work to finish.");
            return await action(project, journal, deadline.Token);
        }
        catch (DbUpdateConcurrencyException) { return DeleteConflict("Project settings changed. Reload and review the cleanup again."); }
        catch (Exception error) when (error is NpgsqlException or DbUpdateException or TimeoutException or OperationCanceledException or IOException or HttpRequestException or JsonException)
        { return Results.Problem(statusCode: 503, title: "Prism could not confirm cleanup. Review the project and provider results before trying again."); }
        finally { pilot.Slot.Release(); }
    }

    private static CleanupCredentials CleanupTokens(Guid project, Guid actor, SetupJournal journal, GitHubAuthorization github,
        PenpotLocalSession penpot, GrafanaLocalSession grafana) => new(
        journal.Approved.GitHubOwner is { } owner ? github.DeletionGrant(project, actor, owner) : null, penpot.Token, grafana.Token);

    private static async Task<CleanupItem[]> ObserveCleanup(Guid id, SetupJournal journal, CleanupCredentials credentials, DevPrismDbContext db, CancellationToken ct)
    {
        var resources = new List<CleanupItem>();
        // Keep GitHub last, with the board before its repository.
        foreach (var link in journal.Links.OrderBy(link => link.Provider switch { "GitHub" => 2, GitHubBoard => 1, _ => 0 }))
        {
            var receipt = journal.Cleanup?.SingleOrDefault(item => item.Provider == link.Provider);
            var observed = await SharedCleanupTarget(id, link.Provider, journal, db, ct) ? new("Shared")
                : await InspectCleanup(id, journal, link.Provider, credentials, ct);
            if (receipt is { Status: "Deleted" or "Accepted" } && observed.Status is not ("AuthorizeGitHub" or "PermissionRequired" or "Shared"))
                observed = observed.Status == "Missing" ? new("Deleted", receipt.Identity) : new("DeletionNeedsVerification", receipt.Identity);
            else if (receipt is { Status: "Unconfirmed" } && observed.Status is not ("AuthorizeGitHub" or "PermissionRequired" or "Shared"))
                observed = observed.Status == "Missing" && link.Provider == "Penpot"
                    ? new("Deleted", receipt.Identity) : new("DeletionUnconfirmed", receipt.Identity);
            else if (receipt is not null && observed is { Status: "Ready" } && receipt.Identity != observed.Identity)
                observed = new("IdentityChanged");
            resources.Add(new(link.Provider, link.Target, link.Url, observed.Status, observed.Identity, observed.Revision));
        }
        return [.. resources];
    }

    private static async Task<bool> SharedCleanupTarget(Guid id, string provider, SetupJournal journal, DevPrismDbContext db, CancellationToken ct)
    {
        var link = journal.Links.Single(item => item.Provider == provider);
        if (provider == "GitHub")
        {
            var repo = link.Target.ToLowerInvariant();
            return await db.Projects.AnyAsync(row => row.Id != id && row.GitHubRepository != null && row.GitHubRepository.ToLower() == repo, ct);
        }
        return provider == GitHubBoard && SourceSelection.TryParse(SourceSelection.GitHub, link.Url, out var source)
            && await db.Connections.AnyAsync(row => row.ProjectId != id && row.Provider == SourceSelection.GitHub && row.ScopeKey == source.ScopeKey, ct);
    }

    private static Task<CleanupObservation> InspectCleanup(Guid id, SetupJournal journal, string provider, CleanupCredentials credentials, CancellationToken ct)
    {
        var link = journal.Links.Single(item => item.Provider == provider);
        return provider switch
        {
            "GitHub" or GitHubBoard when credentials.GitHub is null => Task.FromResult(new CleanupObservation("AuthorizeGitHub")),
            "Penpot" when credentials.Penpot is null => Task.FromResult(new CleanupObservation("PermissionRequired")),
            "Grafana" when credentials.Grafana is null => Task.FromResult(new CleanupObservation("PermissionRequired")),
            "GitHub" when link.Url == "https://github.com/" + link.Target && GitHubRepoRef.Parse(link.Target) == link.Target
                && link.Target.StartsWith(journal.Approved.GitHubOwner + "/", StringComparison.OrdinalIgnoreCase)
                => GitHubRepositoryProvisioning.InspectDeletion(link.Target, id, credentials.GitHub!, ct),
            GitHubBoard when Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) && GitHubProjectRef.TryParse(uri, out var board)
                && board.OwnerType == "user" && string.Equals(board.Owner, journal.Approved.GitHubOwner, StringComparison.OrdinalIgnoreCase)
                => GitHubBoardProvisioning.InspectDeletion(board, link.Target, journal.Links.Single(item => item.Provider == "GitHub").Target, credentials.GitHub!, ct),
            "Penpot" when link.ResourceId is Guid penpotId && journal.Approved.PenpotTeam is Guid team
                && link.Url == PenpotLocal.DesignProjectUrl(team, penpotId) => PenpotLocal.InspectDeletion(team, penpotId, link.Target, credentials.Penpot!, ct),
            "Grafana" when journal.Approved.GrafanaOrganization is long org && link.Url == GrafanaFolderProvisioning.FolderUrl(FolderUid(id), org)
                => GrafanaFolderProvisioning.InspectDeletion(FolderUid(id), link.Target, org, credentials.Grafana!, ct),
            _ => Task.FromResult(new CleanupObservation("SetupUnconfirmed")),
        };
    }

    private static async Task<string> RemoveCleanupResource(CleanupItem item, CleanupCredentials credentials)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = deadline.Token;
        try
        {
            var outcome = await (item.Provider switch
            {
                "GitHub" => GitHubRepositoryProvisioning.DeleteProvisioned(item.Target, credentials.GitHub!, ct),
                GitHubBoard => GitHubBoardProvisioning.DeleteProvisioned(item.Identity!, credentials.GitHub!, ct),
                "Penpot" => PenpotLocal.DeleteProvisioned(Guid.Parse(item.Identity!), credentials.Penpot!, ct),
                "Grafana" => GrafanaFolderProvisioning.DeleteProvisioned(item.Identity!, credentials.Grafana!, ct),
                _ => Task.FromResult("Rejected"),
            });
            return outcome == "Deleted" ? "Accepted" : outcome;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException) { return "Unconfirmed"; }
    }

    private static async Task<string> ConfirmCleanupRemoval(Guid id, SetupJournal journal, string provider, CleanupCredentials credentials)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var observed = await InspectCleanup(id, journal, provider, credentials, deadline.Token);
            return observed.Status == "Missing" ? "Deleted" : "Accepted";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException) { return "Accepted"; }
    }

    private static async Task<SetupJournal> SaveCleanupReceipt(ProjectRecord project, SetupJournal journal, CleanupReceipt receipt, DevPrismDbContext db)
    {
        journal = journal with { Cleanup = [.. journal.Cleanup!.Where(item => item.Provider != receipt.Provider), receipt] };
        await SaveCleanup(project, journal, db);
        return journal;
    }

    private static async Task SaveCleanup(ProjectRecord project, SetupJournal journal, DevPrismDbContext db)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        project.Provisioning = JsonSerializer.Serialize(journal);
        project.Version++;
        await db.SaveChangesAsync(deadline.Token);
    }

    private static ITimeLimitedDataProtector CleanupProtector(IDataProtectionProvider provider) =>
        provider.CreateProtector("Prism.ProjectCleanup.v1").ToTimeLimitedDataProtector();
}
