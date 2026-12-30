// Spec: 10_AGENT_ORCHESTRATION and 12_SECURITY_AND_OPERATIONS. Scoped Git workspace and broker operations.
namespace DevPrism.Api.Ai;

using System.Text;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using static RatingCodingPilot;

/// <summary>A per-project Git object store. No checkout, hooks, persistent provider credentials, or arbitrary remotes.</summary>
internal sealed class ManagedDeliveryWorkspace(IConfiguration config, GitHubAuthorization github)
{
    internal const string Main = "refs/heads/main";
    internal sealed record Target(string Git, string Directory, string Repository);
    internal sealed record Access(Target Target, Guid ProjectId, string Node, McpSessionState.AccessToken Grant);

    private string Storage => config["DeliveryWorkspace:Root"] ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevPrismAi", "delivery-workspaces");

    private string DirectoryFor(Guid id) => Path.Combine(Storage, id.ToString("N"));

    private string? Git => (config["Bootstrap:GitPath"] ?? config["GitHubRead:GitPath"]) is { } configured
        && Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Combine(directory, OperatingSystem.IsWindows() ? "git.exe" : "git")).FirstOrDefault(File.Exists);

    internal Target? Find(Guid id, string repo, Guid workspace)
    {
        if (!Path.IsPathFullyQualified(Storage) || Git is not { } git || GitHubRepoRef.Parse(repo) != repo) return null;
        var directory = DirectoryFor(id);
        var metadata = Path.Combine(directory, ".git");
        var owner = Path.Combine(metadata, "prism-workspace");
        try
        {
            return PlainDirectory(Storage) && PlainDirectory(directory) && PlainDirectory(metadata)
                && new FileInfo(owner) is { Exists: true, Length: 32 } file && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && File.ReadAllText(owner) == workspace.ToString("N") ? new(git, directory, repo) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal Guid[] Projects()
    {
        try
        {
            return Path.IsPathFullyQualified(Storage) && PlainDirectory(Storage)
                ? Directory.EnumerateDirectories(Storage).Select(Path.GetFileName).Where(name => Guid.TryParseExact(name, "N", out _))
                    .Select(name => Guid.ParseExact(name!, "N")).ToArray() : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    internal async Task<Target?> Prepare(Guid id, string repo, Guid workspace, CancellationToken ct)
    {
        if (Find(id, repo, workspace) is { } known) return known;
        if (!Path.IsPathFullyQualified(Storage) || Git is not { } git || GitHubRepoRef.Parse(repo) != repo) return null;
        Directory.CreateDirectory(Storage);
        if (!PlainDirectory(Storage)) return null;
        var destination = DirectoryFor(id);
        if (Directory.Exists(destination) || File.Exists(destination)) return null;
        var staging = Path.Combine(Storage, "prepare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var init = await Run(git, ["-C", staging, "init", "--quiet", "--template="], null, ct, managedGit: true);
            if (init.Exit != 0) return null;
            await File.WriteAllTextAsync(Path.Combine(staging, ".git", "prism-workspace"), workspace.ToString("N"), Encoding.ASCII, ct);
            Directory.Move(staging, destination);
            return Find(id, repo, workspace);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    private static bool PlainDirectory(string path) => Directory.Exists(path)
        && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    internal McpSessionState.AccessToken? GrantFor(string repository) => github.SetupGrantFor(repository.Split('/')[0]);
    internal bool Current(Access access) => GrantFor(access.Target.Repository) == access.Grant;

    internal async Task<Access?> Open(ProjectRecord project, CancellationToken ct)
    {
        if (ProjectEndpoints.ManagedSource(project) is not { } setup || Find(project.Id, setup.Repository, setup.Workspace) is not { } target
            || GrantFor(setup.Repository) is not { } grant) return null;
        var access = new Access(target, project.Id, setup.RepositoryNode, grant);
        return await IsVerified(access, ct) ? access : null;
    }

    internal async Task<bool> IsVerified(Access access, CancellationToken ct) => Current(access)
        && await GitHubRepositoryProvisioning.VerifiedNode(access.Target.Repository, access.ProjectId, access.Grant, ct) == access.Node
        && Current(access);

    internal Task<CommandResult> Local(Target target, string[] args, CancellationToken ct, int limit = 512, bool preserve = false) =>
        Run(target.Git, ["-C", target.Directory, .. args], null, ct, limit, utf8: true, preserveOutput: preserve, managedGit: true);

    private Task<CommandResult> Remote(Access access, string[] args, CancellationToken ct)
    {
        if (!Current(access)) return Task.FromResult(new CommandResult(1, ""));
        var remote = $"https://github.com/{access.Target.Repository}.git";
        // Git receives the header in the subprocess environment, not in argv, disk, or the sandbox.
        return Run(access.Target.Git, ["-C", access.Target.Directory, .. args], null, ct, 4096, utf8: true,
            managedGit: true, gitAuthorization: (remote, access.Grant.Value));
    }

    internal async Task<string?> Resolve(Access access, string reference, CancellationToken ct)
    {
        var remote = $"https://github.com/{access.Target.Repository}.git";
        var result = await Remote(access, ["ls-remote", remote, reference], ct);
        if (result is { Exit: 0, Output.Length: 0 }) return "";
        return result.Exit == 0 && result.Output.Split('\t') is [var commit, var observed]
            && reference == observed && GitHubRepoReader.ValidCommit(commit) ? commit : null;
    }

    internal async Task<string?> FetchMain(Access access, string? expected, CancellationToken ct)
    {
        if (await Resolve(access, Main, ct) is not { Length: 40 } commit || (expected is not null && commit != expected)) return null;
        var remote = $"https://github.com/{access.Target.Repository}.git";
        var result = await Remote(access, ["fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--no-auto-maintenance", "--no-write-fetch-head",
            "--depth=1", remote, commit], ct);
        if (result.Exit != 0 || (await Local(access.Target, ["cat-file", "-t", commit], ct)) != new CommandResult(0, "commit")
            || await Resolve(access, Main, ct) != commit) return null;
        return commit;
    }

    /// <summary>Creates a feature ref or advances an approved ref only from its exact current commit.</summary>
    internal async Task<bool> Publish(Access access, string reference, string commit, string expected, CancellationToken ct, bool advanceFeature = false)
    {
        if (!GitHubRepoReader.ValidCommit(commit)) return false;
        var advancing = reference == Main || advanceFeature;
        if (reference != Main && (!reference.StartsWith("refs/heads/", StringComparison.Ordinal) || !DotNetReactBootstrap.ValidPublishBranch(reference[11..]))) return false;
        if (advancing ? !GitHubRepoReader.ValidCommit(expected) : expected.Length != 0) return false;
        if (!await IsVerified(access, ct)) return false;
        if (advancing && await Local(access.Target, ["show", "-s", "--format=%P", commit], ct) != new CommandResult(0, expected)) return false;
        if (await Resolve(access, reference, ct) != expected) return false;
        var remote = $"https://github.com/{access.Target.Repository}.git";
        // A non-empty lease can only advance to an exact direct child. Empty leases are create-only.
        _ = await Remote(access, ["push", "--porcelain", "--force-with-lease=" + reference + ":" + expected, remote, commit + ":" + reference], ct);
        return await Resolve(access, reference, ct) == commit && await IsVerified(access, ct);
    }

    internal async Task<Dictionary<string, string>?> ReadFiles(Target target, string commit, IEnumerable<string> paths, CancellationToken ct)
    {
        if (!GitHubRepoReader.ValidCommit(commit)) return null;
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var item = await Local(target, ["ls-tree", "-l", commit, "--", path], ct, 4096);
            var parts = item.Output.Split('\t');
            if (item.Exit != 0 || parts is not [var fields, var found] || found != path
                || fields.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not ["100644", "blob", var blob, var length]
                || !GitHubRepoReader.ValidCommit(blob) || !int.TryParse(length, out var size) || size is <= 0 or > GitHubRepoReader.MaxFileBytes) return null;
            var data = await Local(target, ["cat-file", "blob", blob], ct, GitHubRepoReader.MaxFileBytes + 1, preserve: true);
            if (data.Exit != 0 || Encoding.UTF8.GetByteCount(data.Output) != size
                || data.Output.Any(ch => char.IsControl(ch) && ch is not ('\t' or '\r' or '\n'))) return null;
            files.Add(path, data.Output);
        }
        return files;
    }
}
