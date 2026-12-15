// Spec: Documentation V2.0/05-pornire-si-operare.md. Project-scoped review and confirmation for demo cleanup.
namespace DevPrism.Api.Projects;

using System.Text.Json;
using System.Security.Cryptography;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

internal static partial class DemoResetEndpoints
{
    /// <summary>Lists the proposed changes and ties confirmation to the observed GitHub and Prism contents.</summary>
    private static Task<IResult> ReviewGitHubReset(Guid projectId, HttpContext context, IConfiguration config, DevPrismDbContext db,
        RatingCodingPilot pilot, DotNetReactBootstrap runner, GitHubAuthorization github, IDataProtectionProvider protection, CancellationToken ct) =>
        WithGitHubReset(projectId, context, config, db, pilot, runner, github, ct, async (client, target, token) =>
        {
            var inventory = await client.Read(token);
            var baseline = await ReadBaseline(projectId, target, config, runner, token);
            if (!await MatchesTarget(projectId, target, db, token))
                return Results.Problem(statusCode: 409, title: "The demo destination changed. Open a new review.");
            var stamp = new ReviewStamp(projectId, db.WorkspaceUserId!.Value,
                inventory.Fingerprint(target.Repository, target.Board.Url, projectId), await LocalRevision(projectId, db, token), baseline);
            return Results.Ok(new GitHubResetReview(target.Repository, target.Board.Url,
                inventory.Issues.Select(item => new WorkPreview(item.Number, item.Title)).ToArray(),
                inventory.Pulls.Select(item => new WorkPreview(item.Number, item.Title)).ToArray(),
                inventory.Cards.Select(card => card.Title).ToArray(), ReviewProtector(protection).Protect(JsonSerializer.Serialize(stamp), TimeSpan.FromMinutes(10)),
                baseline is null ? null : new(baseline.Main, baseline.Starter, baseline.ChangesMain)));
        });

    /// <summary>Rechecks the reviewed plan, verifies remote completion, then commits local cleanup.</summary>
    private static Task<IResult> ResetGitHubAndLocal(Guid projectId, GitHubResetInput input, HttpContext context, IConfiguration config,
        DevPrismDbContext db, RatingCodingPilot pilot, DotNetReactBootstrap runner, GitHubAuthorization github, IDataProtectionProvider protection,
        DishRatingPreview preview, CancellationToken ct)
    {
        if (!IsEnabled(projectId, config) || ReadTarget(config) is null) return Task.FromResult<IResult>(Results.NotFound());
        if (!input.Confirmed || input.ReviewToken is not { Length: > 0 and <= 4096 })
            return Task.FromResult<IResult>(Results.ValidationProblem(new Dictionary<string, string[]>
                { ["confirmation"] = ["Review and explicitly confirm this exact GitHub and Prism reset."] }));
        ReviewStamp? stamp;
        try { stamp = JsonSerializer.Deserialize<ReviewStamp>(ReviewProtector(protection).Unprotect(input.ReviewToken)); }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException) { stamp = null; }
        if (stamp is null || stamp.ProjectId != projectId || stamp.Actor != db.WorkspaceUserId)
            return Task.FromResult<IResult>(Results.Problem(statusCode: 409, title: "The reset review expired or is invalid. Open a new review."));
        return WithGitHubReset(projectId, context, config, db, pilot, runner, github, ct, async (client, target, token) =>
        {
            var inventory = await client.Read(token);
            var baseline = await ReadBaseline(projectId, target, config, runner, token);
            if (stamp.Fingerprint != inventory.Fingerprint(target.Repository, target.Board.Url, projectId)
                || stamp.Baseline != baseline || !await MatchesTarget(projectId, target, db, token)
                || stamp.LocalRevision != await LocalRevision(projectId, db, token))
                return Results.Problem(statusCode: 409, title: "The reviewed work or destination changed. Open a new review before resetting.");

            // Once writes begin, verify the outcome even if the browser closes. Never retry a write batch implicitly.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            string? restoredMain = null;
            if (baseline is not null)
            {
                try { restoredMain = await runner.RestoreDemoBaseline(projectId, target.Repository, baseline, cleanup.Token); }
                catch (Exception error) when (IsRemoteFailure(error))
                {
                    return IncompleteGitHubReset(error is DemoGitHubReset.Blocked ? error.Message
                        : "Prism could not confirm the restore on main. Open a new review.");
                }
            }
            string? writeFailure = null;
            try
            {
                await client.Clear(inventory, cleanup.Token);
            }
            catch (Exception error) when (IsRemoteFailure(error))
            {
                writeFailure = error is DemoGitHubReset.Blocked ? error.Message : "GitHub did not confirm all changes.";
            }

            // A missing write receipt or transient inventory response is not proof that work remains open.
            using var readback = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var verificationFailure = await VerifyGitHubReset(client, inventory, readback.Token);
            if (verificationFailure is not null)
                return IncompleteGitHubReset(writeFailure is null ? verificationFailure : $"{writeFailure} {verificationFailure}");
            if (restoredMain is not null)
            {
                using var gitReadback = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                try
                {
                    if (await runner.ReadDemoMain(projectId, target.Repository, gitReadback.Token) != restoredMain)
                        return IncompleteGitHubReset("GitHub main changed again during cleanup. Open a new review.");
                }
                catch (Exception error) when (IsRemoteFailure(error))
                { return IncompleteGitHubReset("Prism could not recheck main after cleanup. Open a new review."); }
            }

            using var localDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var result = await ClearLocal(projectId, db, localDeadline.Token, stamp.LocalRevision, target);
            if (result is not IStatusCodeHttpResult { StatusCode: 204 })
                return Results.Problem(statusCode: result is IStatusCodeHttpResult { StatusCode: 409 } ? 409 : 503,
                    title: "GitHub cleanup was verified, but Prism did not confirm local cleanup. Open a new review before retrying.");
            var previewQueued = restoredMain is not null && preview.CanRestartFromMain(projectId, target.Repository)
                && preview.RestartFromMain(projectId, target.Repository, afterMerge: true).State is "Restarting" or "Busy";
            return Results.Ok(new GitHubResetResult(inventory.Issues.Length, inventory.Pulls.Length, inventory.Cards.Length,
                restoredMain, baseline?.ChangesMain == true, previewQueued));
        });
    }

    /// <summary>Requires a full, explicitly configured commit SHA to opt the demo into code restoration.</summary>
    private static async Task<DotNetReactBootstrap.DemoBaselineReview?> ReadBaseline(Guid projectId, ResetTarget target, IConfiguration config,
        DotNetReactBootstrap runner, CancellationToken ct)
    {
        var starter = config["DemoReset:StarterCommit"];
        if (string.IsNullOrWhiteSpace(starter)) return null;
        if (!GitHubRepoReader.ValidCommit(starter)) throw new DemoGitHubReset.Blocked("Demo reset requires a full starter commit SHA.");
        return await runner.ReadDemoBaseline(projectId, target.Repository, starter, ct);
    }

    /// <summary>Retries only inventory reads and accepts completion solely for the original repo and board.</summary>
    private static async Task<string?> VerifyGitHubReset(DemoGitHubReset client, DemoGitHubReset.Inventory inventory, CancellationToken ct)
    {
        const string unverified = "The final GitHub inventory could not be confirmed. Open a new review before retrying.";
        var detail = unverified;
        for (var attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
                var remaining = await client.Read(ct);
                if (remaining.RepositoryId != inventory.RepositoryId || remaining.BoardId != inventory.BoardId)
                    return "The GitHub destination changed during verification. Open a new review.";
                if (remaining.Empty) return null;
                detail = "GitHub still has open work or active cards. Review the remaining work before retrying.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception error) when (IsRemoteFailure(error))
            {
                detail = error is DemoGitHubReset.Blocked ? error.Message : unverified;
            }
        }
        return detail;
    }

    /// <summary>Restricts remote cleanup to a workstation admin managing the pinned project and holds the delivery slot.</summary>
    private static async Task<IResult> WithGitHubReset(Guid projectId, HttpContext context, IConfiguration config, DevPrismDbContext db,
        RatingCodingPilot pilot, DotNetReactBootstrap runner, GitHubAuthorization github, CancellationToken ct,
        Func<DemoGitHubReset, ResetTarget, CancellationToken, Task<IResult>> action)
    {
        if (!IsEnabled(projectId, config) || ReadTarget(config) is not { } target) return Results.NotFound();
        if (!context.CanManageProject()) return Results.Forbid();
        if (!pilot.Slot.Wait(0)) return Busy();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(40));
        var token = deadline.Token;
        try
        {
            if (!await db.WorkspaceUsers.AnyAsync(user => user.Id == db.WorkspaceUserId && user.CanManageWorkstation, token)) return Results.Forbid();
            if (!await MatchesTarget(projectId, target, db, token))
                return Results.Problem(statusCode: 409, title: "Select the dedicated repository and board configured for demo reset. They cannot be shared with another Prism project.");
            if (await HasActiveWork(projectId, db, token)) return Busy();
            if (github.Token is not { CanWriteProjects: true } boardAccess)
                return Results.Problem(statusCode: 409, title: "Authorize GitHub Projects board writing in Connectivity before reviewing this reset.");
            var credential = await runner.ReadDemoRepositoryCredential(projectId, target.Repository, token);
            if (string.IsNullOrWhiteSpace(credential))
                return Results.Problem(statusCode: 409, title: "The configured demo clone or its workstation Git credential is unavailable.");
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DevPrism/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return await action(new DemoGitHubReset(http, target.Repository, target.Board, credential, boardAccess.Value), target, token);
        }
        catch (DemoGitHubReset.Blocked error) { return Results.Problem(statusCode: 409, title: error.Message); }
        catch (Exception error) when (IsRemoteFailure(error) || error is NpgsqlException or DbUpdateException)
        { return Results.Problem(statusCode: 503, title: "Prism could not verify the reset. Open a new review before retrying."); }
        finally { pilot.Slot.Release(); }
    }

    /// <summary>Uses only the configured remote identities, never targets from the request.</summary>
    private static ResetTarget? ReadTarget(IConfiguration config) => GitHubRepoRef.Parse(config["DemoReset:Repository"]) is { } repo
        && Uri.TryCreate(config["DemoReset:Board"], UriKind.Absolute, out var url) && GitHubProjectRef.TryParse(url, out var board)
        ? new(repo, board) : null;

    /// <summary>Checks the currently saved delivery repository, active board, and reuse by other workspaces.</summary>
    private static async Task<bool> MatchesTarget(Guid projectId, ResetTarget target, DevPrismDbContext db, CancellationToken ct)
    {
        var repo = await db.Projects.AsNoTracking().Where(row => row.Id == projectId).Select(row => row.GitHubRepository).SingleOrDefaultAsync(ct);
        if (!string.Equals(repo, target.Repository, StringComparison.OrdinalIgnoreCase)
            || await ProjectTrackerEndpoints.LoadActive(projectId, db, ct) is not { } tracker
            || !ProjectChatEndpoints.TryWizardBoard(tracker, out var board) || board != target.Board) return false;
        var key = target.Repository.ToUpperInvariant();
        if (await db.Projects.AnyAsync(row => row.Id != projectId && row.GitHubRepository != null && row.GitHubRepository.ToUpper() == key, ct)) return false;
        var others = await db.Connections.AsNoTracking().Where(row => row.ProjectId != projectId && row.Provider == SourceSelection.GitHub)
            .Select(row => row.ScopeKey).ToListAsync(ct);
        return !others.Any(scope => SourceSelection.TryRead(SourceSelection.GitHub, scope, out var selected)
            && GitHubProjectRef.TryParse(new Uri(selected.SourceUrl), out var other) && other == target.Board);
    }

    /// <summary>Detects changes to the local records in scope without exposing their contents.</summary>
    private static Task<string> LocalRevision(Guid projectId, DevPrismDbContext db, CancellationToken ct) => db.Database.SqlQuery<string>($"""
        SELECT md5(COALESCE(string_agg(digest, ',' ORDER BY digest), '')) AS "Value"
        FROM (
            SELECT md5(to_jsonb(p)::text) AS digest FROM projects p WHERE id = {projectId}
            UNION ALL SELECT md5(to_jsonb(t)::text) FROM project_trackers t WHERE project_id = {projectId}
            UNION ALL SELECT md5(to_jsonb(f)::text) FROM features f WHERE project_id = {projectId}
            UNION ALL SELECT md5(to_jsonb(d)::text) FROM decision_versions d WHERE project_id = {projectId}
            UNION ALL SELECT md5(to_jsonb(b)::text) FROM feature_board_links b WHERE project_id = {projectId}
            UNION ALL SELECT md5(to_jsonb(p)::text) FROM feature_delivery_plans p WHERE "ProjectId" = {projectId}
            UNION ALL SELECT md5(to_jsonb(s)::text) FROM project_chat_sessions s WHERE project_id = {projectId}
            UNION ALL SELECT md5(to_jsonb(c)::text) FROM feature_comments c WHERE "ProjectId" = {projectId}
            UNION ALL SELECT md5(to_jsonb(r)::text) FROM rating_conflict_reviews r WHERE "ProjectId" = {projectId}
            UNION ALL SELECT md5(to_jsonb(j)::text) FROM sync_runs j WHERE project_id = {projectId}
        ) AS reviewed
        """).SingleAsync(ct);

    private static bool IsRemoteFailure(Exception error) => error is DemoGitHubReset.Blocked or JsonException or IOException or HttpRequestException
        or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException;

    private static IResult IncompleteGitHubReset(string detail) => Results.Problem(statusCode: 409,
        title: $"GitHub cleanup was not fully confirmed. Prism data was kept. {detail}");

    /// <summary>Protects the operator's review without storing remote payloads in PostgreSQL.</summary>
    private static ITimeLimitedDataProtector ReviewProtector(IDataProtectionProvider protection) =>
        protection.CreateProtector("Prism.GitHubDemoReset.v1").ToTimeLimitedDataProtector();

    private sealed record ResetTarget(string Repository, GitHubProjectRef Board);
    private sealed record ReviewStamp(Guid ProjectId, Guid Actor, string Fingerprint, string LocalRevision,
        DotNetReactBootstrap.DemoBaselineReview? Baseline = null);
    internal sealed record GitHubResetInput(bool Confirmed, string? ReviewToken);
    internal sealed record WorkPreview(int Number, string Title);
    internal sealed record GitHubResetReview(string Repository, string Board, WorkPreview[] Issues, WorkPreview[] Pulls, string[] Cards,
        string ReviewToken, GitBaselinePreview? Baseline = null);
    internal sealed record GitBaselinePreview(string Main, string Starter, bool ChangesMain);
    internal sealed record GitHubResetResult(int IssuesClosed, int PullsClosed, int CardsArchived,
        string? RestoredMain = null, bool RestoreCommitCreated = false, bool PreviewQueued = false);
}
