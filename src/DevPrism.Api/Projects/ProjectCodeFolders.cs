// Spec: ADR-38. Commit one explicitly reviewed folder marker without checking out or rewriting a branch.
namespace DevPrism.Api.Projects;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class ProjectCode
{
    private static readonly HttpClient FolderGitHub = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Revalidates the reviewed head and workspace, then commits with GitHub's atomic expected-head check.</summary>
    private static async Task<IResult> CreateFolder(Guid projectId, FolderInput input, HttpContext context, DevPrismDbContext db,
        DotNetReactBootstrap runner, GitHubRepoReader reader, RatingCodingPilot pilot, CancellationToken ct)
    {
        if (!input.Approved || input.Path is not { Length: > 0 and <= 200 } path || !path.Split('/').All(ValidFolderSegment)
            || !GitHubRepoReader.ValidBranch(input.Branch) || !GitHubRepoReader.ValidCommit(input.Commit))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["folder"] = ["Confirm a branch, revision and a valid folder path. Hidden, reserved and trailing-dot names are not supported."] });
        var project = await WorkspaceAccess.Visible(db).AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectId, ct);
        if (project is null) return Results.NotFound();
        if (!context.CanManageProject()) return Results.Forbid();
        if (GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo || !string.Equals(repo, input.Repository, StringComparison.OrdinalIgnoreCase)
            || !runner.IsFeatureConfigured(projectId, repo)) return FolderConflict("Folder creation requires the repository configured for this project's workstation runner.");
        if (!pilot.Slot.Wait(0)) return FolderConflict("Another delivery operation is running. Wait for it to finish and try again.");
        try
        {
            using var preflight = CancellationTokenSource.CreateLinkedTokenSource(ct);
            preflight.CancelAfter(TimeSpan.FromSeconds(35));
            var branch = input.Branch!;
            var basis = input.Commit!.ToLowerInvariant();
            var observed = await reader.CheckNewFolder(repo, branch, basis, path, preflight.Token);
            if (observed.Status != "Ready") return FolderConflict(observed.Status switch
            {
                "FolderExists" => "That folder already exists or its path conflicts with an existing file.",
                "Changed" or "BranchMissing" or "MainMissing" => "The branch changed. Refresh the repository and review again.",
                _ => $"Prism could not verify the destination ({observed.Status}). Refresh and try again.",
            });
            var credential = await runner.ReadDemoRepositoryCredential(projectId, repo, preflight.Token);
            if (string.IsNullOrWhiteSpace(credential)) return FolderConflict("Sign in to GitHub through Git on this workstation to commit the folder.");
            if (!await WorkspaceAccess.Visible(db).AnyAsync(row => row.Id == projectId && row.GitHubRepository == project.GitHubRepository, preflight.Token))
                return FolderConflict("The configured repository changed. Refresh the repository and review again.");

            using var mutation = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            return await CommitFolder(FolderGitHub, repo, branch, basis, path, credential, mutation.Token);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException or OperationCanceledException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return Results.Problem(statusCode: 503, title: "GitHub did not confirm the folder commit. Refresh the branch before trying again."); }
        finally { pilot.Slot.Release(); }
    }

    /// <summary>Uses one conditional mutation; repeated confirmation for a moved head cannot write again.</summary>
    private static async Task<IResult> CommitFolder(HttpClient http, string repo, string branch, string basis, string path, string credential, CancellationToken ct)
    {
        const string query = """
            mutation($input: CreateCommitOnBranchInput!) {
              createCommitOnBranch(input: $input) { commit { oid parents(first: 1) { nodes { oid } } } }
            }
            """;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.github.com/graphql");
        request.Headers.UserAgent.ParseAdd("DevPrism/1.0");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        request.Content = JsonContent.Create(new
        {
            query, variables = new
            {
                input = new
                {
                    branch = new { repositoryNameWithOwner = repo, branchName = branch }, expectedHeadOid = basis,
                    message = new { headline = "Create folder " + path },
                    fileChanges = new { additions = new[] { new { path = path + "/.gitkeep", contents = "Cg==" } } },
                },
            },
        });
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return FolderConflict($"GitHub did not confirm the commit (HTTP {(int)response.StatusCode}). Check repository access and refresh the branch.");
        await using var stream = new McpBoundedStream(await response.Content.ReadAsStreamAsync(ct), 65_536);
        using var receipt = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (McpJson.Property(receipt.RootElement, "errors", out _) || !McpJson.Property(receipt.RootElement, "data", out var data)
            || !McpJson.Property(data, "createCommitOnBranch", out var operation) || !McpJson.Property(operation, "commit", out var commit)
            || McpJson.Text(commit, "oid") is not { } oid || !GitHubRepoReader.ValidCommit(oid) || oid == basis
            || !McpJson.Property(commit, "parents", out var parents) || !McpJson.Property(parents, "nodes", out var nodes)
            || nodes.ValueKind != JsonValueKind.Array || nodes.GetArrayLength() != 1 || McpJson.Text(nodes[0], "oid") != basis)
            return FolderConflict("GitHub did not confirm the folder commit. Check branch protection or a changed head, then refresh before retrying.");
        return Results.Ok(new FolderCommit(path, branch, oid, $"https://github.com/{repo}/commit/{oid}"));
    }

    private static bool ValidFolderSegment(string part) => part.Length <= 80 && FolderName().IsMatch(part)
        && !part.EndsWith('.') && !part.EndsWith(' ') && !DeviceName().IsMatch(part.Split('.')[0].TrimEnd())
        && !part.Equals("secrets", StringComparison.OrdinalIgnoreCase) && !part.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
        && !part.Equals("vendor", StringComparison.OrdinalIgnoreCase);

    private static IResult FolderConflict(string message) => Results.Problem(statusCode: 409, title: message);

    [GeneratedRegex(@"\A[A-Za-z0-9_-][A-Za-z0-9_. -]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex FolderName();
    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex DeviceName();

    internal sealed record FolderInput(string? Repository, string? Branch, string? Commit, string? Path, bool Approved);
    internal sealed record FolderCommit(string Path, string Branch, string Commit, string Url);
}
