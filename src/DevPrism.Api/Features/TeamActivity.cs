// Documentation V3/07-monitoring-team-activity.md — project and portfolio contributions from recorded evidence.
namespace DevPrism.Api.Features;

using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class TeamActivity
{
    internal static void MapTeamActivity(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{projectId:guid}/team");
        project.MapGet("/activity", Read).Produces<Report>().Produces(403).Produces(404);
        project.MapGet("/settings", Settings).Produces<SettingsView>().Produces(403);
        project.MapPut("/target-branch", Target).Produces(204).ProducesProblem(409);
        project.MapPut("/github-identity/{userId:guid}", Link).Produces(204).ProducesProblem(409);
    }

    private static async Task<IResult> Settings(Guid projectId, HttpContext context, DevPrismDbContext db, CancellationToken ct)
    {
        if (!context.CanManageProject()) return Results.StatusCode(403);
        var project = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct);
        var identities = await db.TeamGitHubIdentities.AsNoTracking().Where(item => item.ProjectId == projectId)
            .Select(item => new Mapping(item.UserId, item.Login)).ToArrayAsync(ct);
        return Results.Ok(new SettingsView(project.Version, project.TeamTargetBranch, identities));
    }

    private static async Task<IResult> Target(Guid projectId, TargetInput input, DevPrismDbContext db, CancellationToken ct)
    {
        var branch = input.Branch?.Trim();
        if (branch is { Length: > 0 } && !GitHubRepoReader.ValidBranch(branch))
            return Results.Problem(statusCode: 400, title: "Enter a valid Git branch name.");
        var changed = await db.Projects.Where(item => item.Id == projectId && item.Version == input.Version)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.TeamTargetBranch, string.IsNullOrEmpty(branch) ? null : branch)
                .SetProperty(item => item.Version, item => item.Version + 1), ct);
        return changed == 1 ? Results.NoContent() : Results.Problem(statusCode: 409, title: "Project settings changed.");
    }

    private static async Task<IResult> Link(Guid projectId, Guid userId, IdentityInput input, TeamGitHub github, DevPrismDbContext db, CancellationToken ct)
    {
        if (!await db.ProjectMemberships.AnyAsync(item => item.ProjectId == projectId && item.UserId == userId, ct)) return Results.NotFound();
        var login = input.Login?.Trim();
        var identity = await db.TeamGitHubIdentities.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.UserId == userId, ct);
        if (string.IsNullOrEmpty(login))
        {
            if (identity is not null) db.TeamGitHubIdentities.Remove(identity);
        }
        else
        {
            if (await github.ResolveUser(login, ct) is not { Bot: false } account)
                return Results.Problem(statusCode: 409, title: "GitHub did not confirm a human account for that login.");
            if (identity is null) db.TeamGitHubIdentities.Add(new() { ProjectId = projectId, UserId = userId, AccountId = account.Id, Login = account.Login });
            else { identity.AccountId = account.Id; identity.Login = account.Login; }
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { return Results.Problem(statusCode: 409, title: "This GitHub account or membership already has a mapping."); }
        return Results.NoContent();
    }

    /// <summary>Scopes every input source before computing details and distinct portfolio totals.</summary>
    private static async Task<IResult> Read(Guid projectId, int? days, bool? portfolio, Guid? userId, Guid? selectedProject, HttpContext context,
        DevPrismDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var actor = db.WorkspaceUserId!.Value;
        var manager = context.CanManageProject();
        if (!manager && (portfolio == true || userId is Guid requested && requested != actor)) return Results.StatusCode(403);
        if (days is not (null or 7 or 30 or 90)) return Results.Problem(statusCode: 400, title: "Choose 7, 30 or 90 days.");
        var access = db.ProjectMemberships.AsNoTracking().Where(item => item.UserId == actor);
        var projects = await (from member in access
                              join project in db.Projects.AsNoTracking() on member.ProjectId equals project.Id
                              where (portfolio == true ? member.CanManageProject : project.Id == projectId)
                                  && (selectedProject == null || project.Id == selectedProject)
                              orderby project.Name
                              select new { project.Id, project.Name, project.GitHubRepository }).ToArrayAsync(ct);
        if (selectedProject is not null && projects.Length == 0) return Results.NotFound();
        var ids = projects.Select(item => item.Id).ToArray();
        var visibleUsers = db.ProjectMemberships.AsNoTracking().Where(member => ids.Contains(member.ProjectId)).Select(member => member.UserId);
        var members = await db.WorkspaceUsers.AsNoTracking().Where(user => visibleUsers.Contains(user.Id) && (manager || user.Id == actor))
            .OrderBy(user => user.Name).ThenBy(user => user.Id).Select(user => new TeamDelivery.Member(user.Id, user.Name)).ToArrayAsync(ct);
        var identities = await db.TeamGitHubIdentities.AsNoTracking().Where(item => ids.Contains(item.ProjectId)).ToArrayAsync(ct);
        var mappings = identities.ToDictionary(item => (item.ProjectId, item.AccountId), item => item.UserId);
        var repos = projects.ToDictionary(item => item.Id, item => item.GitHubRepository);
        var end = clock.GetUtcNow();
        var start = end.AddDays(-(days ?? 30));
        var items = new List<Contribution>();
        var features = await (from feature in db.Features.AsNoTracking()
                              join work in db.TeamFeatureWork.AsNoTracking() on new { feature.ProjectId, FeatureId = feature.Id }
                                  equals new { work.ProjectId, work.FeatureId } into optional
                              from work in optional.DefaultIfEmpty()
                              where ids.Contains(feature.ProjectId) && (feature.CreatedAt >= start || work != null)
                              select new { feature.ProjectId, feature.Id, feature.Name, feature.CreatedAt, feature.CreatedBy, Work = work }).ToArrayAsync(ct);
        DateTimeOffset? lastObserved = null;
        foreach (var feature in features)
        {
            Add("Feature proposed", $"feature:{feature.Id}", feature.CreatedBy, feature.CreatedAt);
            if (feature.Work is { } row)
            {
                var work = TeamWorkData.Read(row);
                foreach (var review in work.Reviews)
                    Add("Review submitted", $"review:{feature.Id}:{review.Revision}:{review.PullId}:{review.Base}:{review.Head}:{review.Actor}",
                        review.Actor, review.At, review.Head, detail: review.SupersededAt is null ? null : "Superseded");
                foreach (var verdict in work.Verdicts)
                    Add("Manual verification", $"verdict:{feature.Id}:{verdict.CriterionId}:{verdict.Revision}:{verdict.PullId}:{verdict.Head}:{verdict.Actor}",
                        verdict.Actor, verdict.At, verdict.Head,
                        detail: $"{(verdict.Passed ? "Passed" : "Failed")} · {verdict.CriterionText ?? $"criterion revision {verdict.Revision}"}");
                foreach (var pull in work.PriorPulls.Concat(work.Pull is null ? [] : [work.Pull]))
                {
                    if (!string.Equals(pull.Repo, repos[feature.ProjectId], StringComparison.OrdinalIgnoreCase)) continue;
                    if (lastObserved is null || pull.ObservedAt > lastObserved) lastObserved = pull.ObservedAt;
                    Guid? author = pull.Author is { Bot: false } user && mappings.TryGetValue((feature.ProjectId, user.Id), out var member) ? member : null;
                    var key = $"github:{pull.RepoId}:{pull.PullId}";
                    Add("PR opened", key, author, pull.OpenedAt, pull.Head, pull.Url, pull.Author?.Login);
                    if (pull.MergedAt is { } merged) Add("PR merged", key, author, merged, pull.Head, pull.Url,
                        pull.MergedBy is { } merger ? $"Merged by {merger.Login}" : "Merge actor not reported");
                }
            }

            void Add(string kind, string key, Guid? who, DateTimeOffset when, string? head = null, string? url = null, string? detail = null)
            {
                if (when < start || when > end || (!manager && who != actor) || (userId is Guid filter && who != filter)) return;
                items.Add(new(kind, key, feature.ProjectId, feature.Id, feature.Name, who, when, head, url, detail));
            }
        }
        var details = items.OrderByDescending(item => item.At).ThenBy(item => item.FeatureId)
            .DistinctBy(item => (item.ProjectId, item.Kind, item.Key, item.Actor)).ToArray();
        var credit = details.GroupBy(item => (item.Kind, item.Key)).ToDictionary(group => group.Key, group =>
        {
            var attributed = group.Select(item => item.Actor).OfType<Guid>().Distinct().Take(2).ToArray();
            return attributed.Length == 1 ? (Guid?)attributed[0] : null;
        });
        var totals = credit.GroupBy(item => new { Actor = item.Value, item.Key.Kind })
            .Select(group => new Total(group.Key.Actor, group.Key.Kind, group.Count())).ToArray();
        // Keep per-project attribution in the detailed rows and expose the deduplicated portfolio credit separately.
        if (portfolio == true && selectedProject is null)
            details = details.Select(item => item with { PortfolioActor = credit[(item.Kind, item.Key)] }).ToArray();
        return Results.Ok(new Report(start, end, projects.Select(item => new Scope(item.Id, item.Name, item.GitHubRepository != null)).ToArray(),
            members, totals, details, lastObserved));
    }

    internal sealed record TargetInput(long Version, string? Branch);
    internal sealed record IdentityInput(string? Login);
    internal sealed record Mapping(Guid UserId, string Login);
    internal sealed record SettingsView(long Version, string? Branch, Mapping[] Identities);
    internal sealed record Scope(Guid Id, string Name, bool GitHubConfigured);
    internal sealed record Contribution(string Kind, string Key, Guid ProjectId, Guid FeatureId, string Feature, Guid? Actor, DateTimeOffset At,
        string? Head, string? Url, string? Detail, Guid? PortfolioActor = null);
    internal sealed record Total(Guid? Actor, string Kind, int Count);
    internal sealed record Report(DateTimeOffset Start, DateTimeOffset End, Scope[] Projects, TeamDelivery.Member[] Members, Total[] Totals,
        Contribution[] Items, DateTimeOffset? LastPullObservedAt);
}
