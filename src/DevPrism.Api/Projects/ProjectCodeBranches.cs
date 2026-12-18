// ADR-43. Explicit, project-scoped review and serial deletion of GitHub branches.
namespace DevPrism.Api.Projects;

using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static partial class ProjectCode
{
    private const int MaxBranchDeletion = 10;
    private static readonly HttpClient BranchGitHub = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 64 * 1024 };

    /// <summary>Lists the exact revisions before any mutation is authorized.</summary>
    private static Task<IResult> ReviewBranchDeletion(Guid projectId, BranchSelection input, HttpContext context, DevPrismDbContext db,
        DotNetReactBootstrap runner, RatingCodingPilot pilot, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (input.Branches is not { Length: >= 1 and <= MaxBranchDeletion } branches || branches.Any(branch => !GitHubRepoReader.ValidBranch(branch))
            || branches.Distinct(StringComparer.Ordinal).Count() != branches.Length)
            return Task.FromResult<IResult>(BranchValidation("Select 1–10 different branches."));
        return WithBranchRepository(projectId, input.Repository, context, db, runner, pilot, ct, async (repo, credential, token) =>
        {
            var preferred = await ReadDefaultBranch(repo, credential, token);
            if (preferred is null) return FolderConflict("GitHub could not verify the default branch or write access to this repository.");
            var rows = await Task.WhenAll(branches.Select(branch => InspectBranch(repo, branch, preferred, credential, token)));
            var deletable = rows.Where(row => row.Status == "Ready").ToArray();
            var reviewToken = deletable.Length == 0 ? null : BranchProtector(protection).Protect(JsonSerializer.Serialize(
                new BranchStamp(Guid.NewGuid(), projectId, db.WorkspaceUserId!.Value, repo, deletable)), TimeSpan.FromMinutes(10));
            return Results.Ok(new BranchDeleteReview(repo, rows, reviewToken));
        });
    }

    /// <summary>Consumes the approved review once, then checks and deletes each eligible ref in selection order.</summary>
    private static Task<IResult> DeleteBranches(Guid projectId, BranchDeleteInput input, HttpContext context, DevPrismDbContext db,
        DotNetReactBootstrap runner, RatingCodingPilot pilot, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (!input.Confirmed || input.ReviewToken is not { Length: > 0 and <= 8192 })
            return Task.FromResult<IResult>(BranchValidation("Review and confirm the exact branches to delete."));
        BranchStamp? stamp;
        try { stamp = JsonSerializer.Deserialize<BranchStamp>(BranchProtector(protection).Unprotect(input.ReviewToken)); }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException) { stamp = null; }
        if (stamp is null || stamp.ProjectId != projectId || stamp.Actor != db.WorkspaceUserId)
            return Task.FromResult<IResult>(FolderConflict("The branch review is invalid or expired. Review the branches again."));
        return WithBranchRepository(projectId, stamp.Repository, context, db, runner, pilot, ct, async (repo, credential, token) =>
        {
            var preferred = await ReadDefaultBranch(repo, credential, token);
            if (preferred is null) return FolderConflict("GitHub could not verify the default branch or write access to this repository.");
            token.ThrowIfCancellationRequested();
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(localData)) return FolderConflict("Prism could not locate local storage for the deletion receipt.");
            var directory = Path.Combine(localData, "DevPrismAi", "branch-deletion");
            Directory.CreateDirectory(directory);
            var receipt = Path.Combine(directory, $"{stamp.Operation:N}.jsonl");
            FileStream journal;
            try { journal = new(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
            catch (IOException) when (File.Exists(receipt)) { return FolderConflict("This review was already used. Refresh the branch list to check the results."); }
            await using (journal)
            {
                await using var writer = new StreamWriter(journal);
                await WriteBranchJournal(writer, stamp);
                var results = new List<BranchDeleteRow>();
                foreach (var branch in stamp.Branches)
                {
                    var current = await DeleteOneBranch(projectId, repo, branch, preferred, credential, db, runner);
                    results.Add(current);
                    await WriteBranchJournal(writer, current);
                }
                return Results.Ok(new BranchDeleteResult(repo, [.. results]));
            }
        });
    }

    private static async Task<BranchDeleteRow> DeleteOneBranch(Guid projectId, string repo, BranchDeleteRow branch, string preferred,
        string credential, DevPrismDbContext db, DotNetReactBootstrap runner)
    {
        using var check = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        if (!await WorkspaceAccess.Visible(db).AnyAsync(row => row.Id == projectId && row.GitHubRepository == repo, check.Token))
            return branch with { Status = "RepositoryChanged" };
        var current = await InspectBranch(repo, branch.Name, preferred, credential, check.Token);
        if (current.Status != "Ready") return branch with { Status = current.Status };
        if (current.Head != branch.Head) return branch with { Status = "Changed" };

        using var write = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        bool confirmed;
        try { confirmed = await runner.DeleteReviewedBranch(projectId, repo, branch.Name, branch.Head!, write.Token); }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or OperationCanceledException)
        { confirmed = false; }

        // Confirm absence by independent readback. A lost or refused push is never retried automatically.
        using var readback = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var observed = await runner.ReadReviewedBranch(projectId, repo, branch.Name, readback.Token);
            return branch with { Status = observed switch
            {
                (true, null) => confirmed ? "Deleted" : "Absent",
                (true, var head) when head != branch.Head => "Changed",
                (true, _) when !confirmed => "Rejected",
                _ => "Unconfirmed",
            } };
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or OperationCanceledException)
        { return branch with { Status = "Unconfirmed" }; }
    }

    private static async Task<IResult> WithBranchRepository(Guid projectId, string? requestedRepo, HttpContext context, DevPrismDbContext db,
        DotNetReactBootstrap runner, RatingCodingPilot pilot, CancellationToken ct, Func<string, string, CancellationToken, Task<IResult>> callback)
    {
        if (!context.CanManageProject()) return Results.Forbid();
        if (!pilot.Slot.Wait(0)) return FolderConflict("Another delivery operation is running. Try again when it finishes.");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var saved = await WorkspaceAccess.Visible(db).Where(row => row.Id == projectId).Select(row => row.GitHubRepository).SingleOrDefaultAsync(deadline.Token);
            if (GitHubRepoRef.Parse(saved) is not { } repo || repo != saved || repo != requestedRepo || !runner.IsFeatureConfigured(projectId, repo))
                return FolderConflict("Branch deletion is only available for the repository configured for this project's workstation runner.");
            var credential = await runner.ReadDemoRepositoryCredential(projectId, repo, deadline.Token);
            if (string.IsNullOrWhiteSpace(credential)) return FolderConflict("Sign in to GitHub through Git on this workstation first.");
            return await callback(repo, credential, deadline.Token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or JsonException
            or HttpRequestException or OperationCanceledException or NpgsqlException or TimeoutException)
        { return Results.Problem(statusCode: 503, title: "Prism could not confirm the branch operation. Refresh the branch list before trying again."); }
        finally { pilot.Slot.Release(); }
    }

    private static async Task<string?> ReadDefaultBranch(string repo, string credential, CancellationToken ct)
    {
        var (status, data) = await ReadBranchGitHub(repo, "", credential, ct);
        return status == HttpStatusCode.OK && string.Equals(McpJson.Text(data, "full_name"), repo, StringComparison.OrdinalIgnoreCase)
            && McpJson.Property(data, "permissions", out var permissions) && McpJson.Property(permissions, "push", out var push) && push.ValueKind == JsonValueKind.True
            && McpJson.Text(data, "default_branch") is { } name && GitHubRepoReader.ValidBranch(name) ? name : null;
    }

    private static async Task<BranchDeleteRow> InspectBranch(string repo, string branch, string preferred, string credential, CancellationToken ct)
    {
        if (branch == preferred || branch.Equals("main", StringComparison.OrdinalIgnoreCase) || branch.Equals("master", StringComparison.OrdinalIgnoreCase))
            return new(branch, null, "Protected");
        var (status, data) = await ReadBranchGitHub(repo, "/branches/" + Uri.EscapeDataString(branch), credential, ct);
        if (status == HttpStatusCode.NotFound) return new(branch, null, "Missing");
        if (status != HttpStatusCode.OK || McpJson.Text(data, "name") != branch || !McpJson.Property(data, "protected", out var protection)
            || !McpJson.Property(data, "commit", out var commit) || McpJson.Text(commit, "sha") is not { } head || !GitHubRepoReader.ValidCommit(head))
            return new(branch, null, "Unavailable");
        return new(branch, head, protection.ValueKind switch { JsonValueKind.False => "Ready", JsonValueKind.True => "Protected", _ => "Unavailable" });
    }

    private static async Task<(HttpStatusCode Status, JsonElement Data)> ReadBranchGitHub(string repo, string suffix, string credential, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}{suffix}");
            request.Headers.UserAgent.ParseAdd("DevPrism/1.0");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            using var response = await BranchGitHub.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return (response.StatusCode, default);
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return (response.StatusCode, body.RootElement.Clone());
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException) { return (0, default); }
    }

    private static async Task WriteBranchJournal<T>(StreamWriter writer, T entry)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(entry));
        await writer.FlushAsync();
    }

    private static IResult BranchValidation(string text) => Results.ValidationProblem(new Dictionary<string, string[]> { ["branches"] = [text] });
    private static ITimeLimitedDataProtector BranchProtector(IDataProtectionProvider provider) =>
        provider.CreateProtector("Prism.BranchDeletion.v1").ToTimeLimitedDataProtector();

    internal sealed record BranchSelection(string? Repository, string[]? Branches);
    internal sealed record BranchDeleteInput(bool Confirmed, string? ReviewToken);
    internal sealed record BranchDeleteRow(string Name, string? Head, string Status);
    internal sealed record BranchDeleteReview(string Repository, BranchDeleteRow[] Branches, string? ReviewToken);
    internal sealed record BranchDeleteResult(string Repository, BranchDeleteRow[] Branches);
    private sealed record BranchStamp(Guid Operation, Guid ProjectId, Guid Actor, string Repository, BranchDeleteRow[] Branches);
}
