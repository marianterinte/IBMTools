// Spec: 10_AGENT_ORCHESTRATION and 12_SECURITY_AND_OPERATIONS. Checks and reads the bounded managed starter.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using static RatingCodingPilot;

internal sealed partial class DotNetReactBootstrap
{
    internal static readonly string[] ManagedFeaturePaths = ["api/Program.cs", "web/src/main.jsx"];
    internal static bool IsManagedFeaturePath(string path) => ManagedFeaturePaths.Contains(path) || ManagedFeatureSources.IsModule(path);
    private const string StarterApiChecks = """
        cd /work
        export HOME=/work DOTNET_CLI_HOME=/work DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_PROCESSOR_COUNT=2
        dotnet build api/Starter.Api.csproj --nologo -c Release --disable-build-servers -p:NuGetAudit=false
        ASPNETCORE_URLS=http://127.0.0.1:5080 dotnet api/bin/Release/net10.0/Starter.Api.dll >/work/api.log 2>&1 &
        pid=$!
        trap 'kill "$pid" 2>/dev/null || true' EXIT
        for i in 1 2 3 4 5 6 7 8 9 10; do
          if wget -qO /work/health http://127.0.0.1:5080/api/health 2>/dev/null; then break; fi
          sleep 1
        done
        grep -q '"status":"ok"' /work/health
        printf '\nPrism: .NET build and starter health smoke check passed.\n'
        """;
    private const string StarterWebChecks = """
        cd /work/web
        ln -s /starter/node_modules node_modules
        export HOME=/work UV_THREADPOOL_SIZE=2 RAYON_NUM_THREADS=2
        npm run build -- --configLoader native
        test -s dist/index.html
        grep -q 'id="root"' dist/index.html
        printf '\nPrism: React build and starter HTML smoke check passed.\n'
        """;

    private (string Podman, string NodeImage)? RunnerTools(bool managed)
    {
        var node = managed ? configuration["AppPreview:NodeImage"] : configuration["Bootstrap:NodeImage"];
        return FeaturePodmanPath(managed) is { } podman && ValidImageId(node) ? (podman, node!) : null;
    }

    internal string? FeaturePodmanPath(bool managed)
    {
        var podman = managed ? configuration["AppPreview:PodmanPath"] : configuration["Bootstrap:PodmanPath"];
        return podman is not null && Path.IsPathFullyQualified(podman) && File.Exists(podman) ? podman : null;
    }

    /// <summary>Uses the same immutable inputs for bootstrap, feature checks, and the published preview.</summary>
    internal async Task<Result> VerifyManagedSource(Dictionary<string, string> files, CancellationToken ct,
        Func<string, CancellationToken, Task>? progress = null)
    {
        if (RunnerTools(true) is not { } tools) return new("RunnerUnavailable", StartRunner);
        if (progress is not null) await progress("TestingApi", ct);
        var api = await Verify(tools.Podman, DotNetImage, files.Where(file => file.Key.StartsWith("api/", StringComparison.Ordinal)), StarterApiChecks, ct);
        if (api.Exit != 0) return new(api.Exit is 125 or 126 or 127 ? "RunnerUnavailable" : "ChecksFailed",
            "The starter .NET build or health check did not pass.", Output: api.Output, FailedStage: "TestingApi");
        if (progress is not null) await progress("TestingWeb", ct);
        var web = await Verify(tools.Podman, tools.NodeImage, files.Where(file => file.Key.StartsWith("web/", StringComparison.Ordinal)), StarterWebChecks, ct);
        if (web.Exit != 0) return new(web.Exit is 125 or 126 or 127 ? "RunnerUnavailable" : "ChecksFailed",
            "The starter React build or HTML check did not pass.", Output: web.Output, FailedStage: "TestingWeb");
        return new("Passed", "Both builds and the starter smoke checks passed.", Output: $"{api.Output}\n{web.Output}");
    }

    internal async Task<string?> SaveManagedBaseline(ManagedDeliveryWorkspace.Target target, string basis, Guid workspace,
        Dictionary<string, string> files, CancellationToken ct) =>
        (await CreateBranch(target.Git, target.Directory, basis, workspace, files, ct,
            approvedBranch: "prism/bootstrap-" + workspace.ToString("N"), managed: true))?.Commit;

    internal async Task<GitHubRepoReader.Observation> ReadManagedMain(ProjectRecord project, string? expected, CancellationToken ct)
    {
        if (await managedWorkspaces.Open(project, ct) is not { } access) return new("RepositoryAuthorization");
        var main = await managedWorkspaces.FetchMain(access, null, ct);
        if (main is null) return new("Unavailable");
        if (expected is not null && expected != main) return new("Changed");
        return await ReadManagedCommit(project, access.Target, main, ct);
    }

    internal async Task<GitHubRepoReader.Observation> ReadManagedCommit(ProjectRecord project, ManagedDeliveryWorkspace.Target target,
        string commit, CancellationToken ct)
    {
        var template = ProjectStarter.Source(project);
        if (!GitHubRepoReader.ValidCommit(commit)) return new("UnsupportedBase");
        var tree = await managedWorkspaces.Local(target, ["ls-tree", "-r", "--name-only", commit], ct, 8192);
        if (tree.Exit != 0 || tree.Output.Length >= 8192) return new("UnsupportedBase", commit);
        var paths = tree.Output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var modules = paths.Where(path => !template.ContainsKey(path)).ToArray();
        if (!template.Keys.All(paths.Contains) || modules.Length > 2 * ManagedFeatureSources.MaxModules
            || modules.Any(path => !ManagedFeatureSources.IsModule(path))
            || paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            return new("UnsupportedBase", commit);
        var files = await managedWorkspaces.ReadFiles(target, commit, paths.Where(path => path != "README.md"), ct);
        if (files is null || !ManagedFeatureSources.Fits(files.Where(file => IsManagedFeaturePath(file.Key)))
            || files.Any(file => !IsManagedFeaturePath(file.Key) && file.Value.ReplaceLineEndings("\n") != template[file.Key]))
            return new("UnsupportedBase", commit);
        return new("Ready", commit, files.Select(file => new GitHubRepoReader.Excerpt(file.Key, file.Value)).ToArray());
    }

    internal bool CanRunManaged(ProjectRecord project) => project.GitHubRepository is { } repo && ManagedTarget(project.Id, repo, project) is not null;

    internal Task<ManagedDeliveryWorkspace.Access?> OpenManagedDelivery(ProjectRecord project, CancellationToken ct) => managedWorkspaces.Open(project, ct);

    private ManagedDeliveryWorkspace.Target? ManagedTarget(Guid id, string repo, ProjectRecord project) =>
        project.Id == id && ProjectEndpoints.ManagedSource(project) is { } setup && setup.Repository == repo
            ? managedWorkspaces.Find(id, repo, setup.Workspace) : null;

    private Task<ManagedDeliveryWorkspace.Access?> OpenManaged(Guid id, string repo, ProjectRecord project, CancellationToken ct) =>
        project.Id == id && ProjectEndpoints.ManagedSource(project)?.Repository == repo
            ? managedWorkspaces.Open(project, ct) : Task.FromResult<ManagedDeliveryWorkspace.Access?>(null);

    private async Task<string?> ReadDeliveryMain(Guid id, string repo, ManagedDeliveryWorkspace.Access? access, CancellationToken ct)
    {
        if (access is not null) return await managedWorkspaces.Resolve(access, ManagedDeliveryWorkspace.Main, ct);
        if (Target(id, repo, feature: true) is not { } target) return null;
        var head = await Run(target.Git, ["-C", target.Directory, "ls-remote", "https://github.com/" + repo + ".git", "refs/heads/main"],
            null, ct, nonInteractiveGit: true);
        var sha = head.Output.Split('\t')[0];
        return head.Exit == 0 && GitHubRepoReader.ValidCommit(sha) ? sha : null;
    }

    internal async Task<DishRatingPreview.Status> StartManagedPreview(ProjectRecord project, DishRatingPreview preview, CancellationToken ct,
        Func<CancellationToken, Task<bool>> stillCurrent)
    {
        if (project.GitHubRepository is not { } repository || ManagedTarget(project.Id, repository, project) is null)
            return new("NotConfigured", "This project's local delivery workspace is missing. Open Project details to check its delivery setup.");
        var source = await ReadManagedMain(project, null, ct);
        if (source.Status == "RepositoryAuthorization")
            return new("RepositoryAuthorization", "Authorize access to this project's private GitHub repository. The GitHub Projects connection is separate.");
        if (source is not { Status: "Ready", Commit: { } commit, Excerpts: { } excerpts })
            return new("NotConfigured", "The current main could not be verified against this project's starter profile.");
        // A preview launched from a newer main checks its exact source again; the prior runtime stays up until the replacement builds.
        var files = excerpts.ToDictionary(file => file.Path, file => file.Text);
        if (ProjectEndpoints.ManagedSource(project)?.Commit != commit
            && (await VerifyManagedSource(files, ct)).Status != "Passed")
            return new("NotConfigured", "The current main did not pass the starter checks. The existing preview was not changed.");
        if (!await stillCurrent(ct)) return new("NotConfigured", "Project settings changed while verifying the preview. Reopen App preview.");
        return preview.RequestPreparedStarter(project, files, commit);
    }
}
