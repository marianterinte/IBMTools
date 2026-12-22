// Spec: 09_CHAT_AND_ACTIONS, 10_AGENT_ORCHESTRATION. Versioned .NET + React starter and offline checks.
namespace DevPrism.Api.Ai;

using System.Text;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using static RatingCodingPilot;

/// <summary>Builds an operator-approved starter and records the tested tree on a new local branch.</summary>
internal sealed partial class DotNetReactBootstrap(IConfiguration configuration, GitHubRepoReader reader, ManagedDeliveryWorkspace managedWorkspaces)
{
    internal const string Profile = "dotnet-react-starter-v1";
    private const string DotNetImage = "mcr.microsoft.com/dotnet/sdk@sha256:3ed389b7f22a334614d41972da79e3c924721630f7ce1c61a6fd850506071c99";
    private const string ResourcePrefix = "DishRatingStarter/";
    // Retain a finite process limit on rootless cgroups v1, where --pids-limit is ignored.
    private static readonly string[] RunnerIsolation = ["--network=none", "--read-only", "--http-proxy=false", "--cap-drop=all",
        "--security-opt=no-new-privileges", "--user=1000:1000", "--ipc=private", "--ulimit=nproc=256:256", "--ulimit=nofile=256:256",
        "--tmpfs=/work:rw,nosuid,nodev,size=128m,mode=1777", "--tmpfs=/tmp:rw,nosuid,nodev,size=32m,mode=1777"];
    private const string ApiChecks = """
        cd /work
        export HOME=/work DOTNET_CLI_HOME=/work DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_PROCESSOR_COUNT=2
        dotnet build api/DishRating.Api.csproj --nologo --configuration Release --disable-build-servers -p:NuGetAudit=false
        ASPNETCORE_URLS=http://127.0.0.1:5080 dotnet api/bin/Release/net10.0/DishRating.Api.dll >/work/api.log 2>&1 &
        pid=$!
        trap 'kill "$pid" 2>/dev/null || true' EXIT
        for i in 1 2 3 4 5 6 7 8 9 10; do
          if wget -qO /work/health http://127.0.0.1:5080/api/health 2>/dev/null; then break; fi
          sleep 1
        done
        grep -q '"status":"ok"' /work/health
        wget -qO /work/dishes http://127.0.0.1:5080/api/dishes
        grep -q 'Tomato soup' /work/dishes
        grep -q 'Mushroom risotto' /work/dishes
        printf '\nPrism: .NET build and 2 API smoke tests passed.\n'
        """;
    private const string WebChecks = """
        cd /work/web
        ln -s /starter/node_modules node_modules
        export HOME=/work UV_THREADPOOL_SIZE=2 RAYON_NUM_THREADS=2
        npm run build -- --configLoader native
        npm test
        printf '\nPrism: React build and 2 frontend tests passed.\n'
        """;

    /// <summary>Resolves the local clone only for the project and remote configured by the operator.</summary>
    private (string Git, string Directory, string Repository)? Target(Guid projectId, string? repository, bool feature = false)
    {
        var repo = GitHubRepoRef.Parse(repository);
        var git = configuration["Bootstrap:GitPath"];
        var directory = configuration[feature ? "Bootstrap:FeatureRepositoryPath" : "Bootstrap:RepositoryPath"];
        return Guid.TryParse(configuration["Bootstrap:ProjectId"], out var allowed) && allowed == projectId && repo is not null
            && string.Equals(repo, GitHubRepoRef.Parse(configuration["Bootstrap:Repository"]), StringComparison.OrdinalIgnoreCase)
            && git is not null && Path.IsPathFullyQualified(git) && File.Exists(git)
            && directory is not null && Path.IsPathFullyQualified(directory) && Directory.Exists(Path.Combine(directory, ".git"))
            ? (git, directory, repo) : null;
    }

    /// <summary>Pins the remote default commit and uses the local clone to verify this is still a README-only starter.</summary>
    internal async Task<Candidate> Check(Guid projectId, string? repository, CancellationToken ct)
    {
        if (Target(projectId, repository) is not { } target) return new(null, "The starter is not configured for this project's repository.");
        var remote = await reader.Check(target.Repository, ct);
        if (remote is not { Status: "Ready", Commit: { } commit }) return new(null, "The repository's default commit could not be verified.");
        return await CheckLocal(target, commit, ct)
            ? new(new(target.Repository, commit), null)
            : new(null, "The local clone must match the configured repository and its README-only remote starter commit. Existing application files are not overwritten.");
    }

    /// <summary>Checks a pinned base without relying on local HEAD or changing the working tree.</summary>
    private static async Task<bool> CheckLocal((string Git, string Directory, string Repository) target, string commit, CancellationToken ct)
        => await CheckOrigin(target, ct) && await Run(target.Git, ["-C", target.Directory, "ls-tree", "--name-only", commit], null, ct, 1024)
            is { Exit: 0, Output: "README.md" };

    private static async Task<bool> CheckOrigin((string Git, string Directory, string Repository) target, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var origin = await Run(target.Git, ["-C", target.Directory, "config", "--local", "--get", "remote.origin.url"], null, deadline.Token);
        var expected = "https://github.com/" + target.Repository;
        if (origin.Exit != 0 || (!origin.Output.Equals(expected, StringComparison.OrdinalIgnoreCase)
            && !origin.Output.Equals(expected + ".git", StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }

    /// <summary>Resolves a repository credential only for the configured, verified demo clone.</summary>
    internal async Task<string?> ReadDemoRepositoryCredential(Guid projectId, string repository, CancellationToken ct)
    {
        if (Target(projectId, repository, feature: true) is not { } target || !await CheckOrigin(target, ct)) return null;
        var result = await Run(target.Git, ["-C", target.Directory, "credential", "fill"],
            $"protocol=https\nhost=github.com\npath={target.Repository}.git\n\n", ct, 8192, nonInteractiveGit: true);
        return result.Exit == 0 ? result.Output.Split('\n').Select(line => line.TrimEnd('\r'))
            .FirstOrDefault(line => line.StartsWith("password=", StringComparison.Ordinal))?[9..] : null;
    }

    /// <summary>Runs fixed checks with no network, host mounts or model-generated commands before creating a local commit.</summary>
    internal async Task<Result> Execute(Guid projectId, Guid version, ProjectChatEndpoints.RepoCodeSelection approved, CancellationToken ct)
    {
        var check = await Check(projectId, approved.Repository, ct);
        if (check.Target != approved || Target(projectId, approved.Repository) is not { } target)
            return new("StaleBase", check.Error ?? "The remote commit moved. Draft and approve a fresh bootstrap plan.");

        var podman = configuration["Bootstrap:PodmanPath"];
        var nodeImage = configuration["Bootstrap:NodeImage"];
        if (podman is null || !Path.IsPathFullyQualified(podman) || !File.Exists(podman) || !ValidImageId(nodeImage))
            return new("RunnerUnavailable", "The offline .NET + React verification profile is not ready on this workstation.");

        var files = ReadTemplate();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(110));
        try
        {
            if (await Invoke(podman, ["info", "--format", "{{.Host.Security.Rootless}}"], null, deadline.Token) is not { Exit: 0, Output: "true" })
                return new("RunnerUnavailable", "The rootless Podman connection is not available.");
            var api = await Verify(podman, DotNetImage, files.Where(file => file.Key.StartsWith("api/")), ApiChecks, deadline.Token);
            if (api.Exit != 0) return new("ChecksFailed", "The .NET starter build or API smoke tests failed.", Output: api.Output);
            var web = await Verify(podman, nodeImage!, files.Where(file => file.Key.StartsWith("web/")), WebChecks, deadline.Token);
            if (web.Exit != 0) return new("ChecksFailed", "The React starter build or frontend tests failed.", Output: web.Output);
            var branch = await CreateBranch(target.Git, target.Directory, approved.Commit, version, files, deadline.Token);
            return branch is null ? new("BranchFailed", "The build and tests passed, but Prism could not save the local branch.")
                : new("Passed", ".NET and React builds passed; 2 API smoke tests and 2 frontend tests passed.", branch.Branch, branch.Commit,
                    $"{api.Output}\n{web.Output}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("TimedOut", "The starter verification timed out."); }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { return new("RunnerUnavailable", "Prism could not complete the offline verification or write to the configured clone."); }
    }

    private static bool ValidImageId(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    /// <summary>Loads built-in UTF-8 assets; no prompt or model content determines files or commands.</summary>
    private static Dictionary<string, string> ReadTemplate()
    {
        var assembly = typeof(DotNetReactBootstrap).Assembly;
        return assembly.GetManifestResourceNames().Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal)).ToDictionary(name =>
        {
            var path = name[ResourcePrefix.Length..].Replace('\\', '/');
            return path == "api/Main.txt" ? "api/Program.cs" : path;
        }, name =>
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            return reader.ReadToEnd().ReplaceLineEndings("\n");
        });
    }

    /// <summary>Checks that the preview's build inputs match its pre-provisioned offline dependencies.</summary>
    internal static bool HasPreviewDependencies(IReadOnlyDictionary<string, string> files)
    {
        var template = ReadTemplate();
        return new[] { "api/DishRating.Api.csproj", "web/package.json", "web/package-lock.json" }
            .All(path => files[path].ReplaceLineEndings("\n") == template[path]);
    }

    /// <summary>Stages verified starter files through stdin, then runs the fixed profile in a disposable container.</summary>
    private static async Task<CommandResult> Verify(string podman, string image, IEnumerable<KeyValuePair<string, string>> files, string script, CancellationToken ct)
    {
        var name = "prism-bootstrap-" + Guid.NewGuid().ToString("N");
        var input = new StringBuilder("set -eu\nexec 2>&1\numask 022\n");
        // Shell commands and their payload cannot share stdin: dotnet and npm are allowed to read it.
        input.AppendLine("exec </dev/null");
        foreach (var (path, content) in files)
        {
            input.Append($"mkdir -p '/work/{path[..path.LastIndexOf('/')]}'\n");
            input.Append($"printf '%s' '{Convert.ToBase64String(Encoding.UTF8.GetBytes(content))}' | base64 -d > '/work/{path}'\n");
        }
        input.AppendLine(script);
        try
        {
            return await Run(podman, ["--connection", "podman-machine-default", "run", "--rm", "--pull=never", "--name", name,
                .. RunnerIsolation, "--timeout=45",
                "--entrypoint=sh", "-i", image, "-c", "cat > /work/prism-checks.sh && exec sh /work/prism-checks.sh"],
                input.ToString().ReplaceLineEndings("\n"), ct, 8192, utf8: true);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await Invoke(podman, ["rm", "--force", "--ignore", name], null, cleanup.Token); }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException) { }
        }
    }

    /// <summary>Builds Git trees directly and creates one new branch; the user's checkout and main are untouched.</summary>
    private static async Task<BranchResult?> CreateBranch(string git, string directory, string basis, Guid version,
        Dictionary<string, string> files, CancellationToken ct, string? featureTitle = null, string? approvedBranch = null, bool managed = false)
    {
        Task<CommandResult> Git(string[] args, string? input = null, int limit = 512) => Run(git, ["-C", directory, "-c", "user.name=Prism",
            "-c", "user.email=prism@localhost", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", .. args], input, ct, limit, utf8: true, managedGit: managed);
        if (await BuildGitTree(basis, files, Git) is not { } tree) return null;
        foreach (var (path, text) in files)
        {
            var blob = Encoding.UTF8.GetBytes($"blob {Encoding.UTF8.GetByteCount(text)}\0{text}");
            var expected = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(blob));
            if (await Git(["rev-parse", $"{tree}:{path}"]) is not { Exit: 0, Output: var actual } || actual != expected) return null;
        }
        var branch = approvedBranch ?? (featureTitle is null ? LocalBranch(version) : FeatureBranch(version, featureTitle));
        var reference = "refs/heads/" + branch;
        var prior = await Git(["rev-parse", "--verify", reference]);
        if (prior.Exit == 0 && GitHubRepoReader.ValidCommit(prior.Output))
        {
            var shape = await Git(["show", "-s", "--format=%P %T", prior.Output]);
            return shape.Exit == 0 && shape.Output == $"{basis} {tree}" ? new(branch, prior.Output) : null;
        }
        var message = featureTitle is not null ? "Implement " + featureTitle : managed ? "Initialize Prism .NET and React starter" : "Bootstrap DishRating .NET and React starter";
        var commit = await Git(["commit-tree", tree, "-p", basis, "-m", message]);
        if (commit.Exit != 0 || !GitHubRepoReader.ValidCommit(commit.Output)) return null;
        return (await Git(["update-ref", reference, commit.Output, new string('0', 40)])).Exit == 0 ? new(branch, commit.Output) : null;
    }

    /// <summary>Builds a tree from ordinary files without changing a checkout or ref.</summary>
    private static async Task<string?> BuildGitTree(string basis, Dictionary<string, string> files,
        Func<string[], string?, int, Task<CommandResult>> run)
    {
        var listed = await run(["ls-tree", "-r", basis], null, 8193);
        if (listed.Exit != 0 || listed.Output.Length >= 8192) return null;
        var entries = new Dictionary<string, string>();
        foreach (var line in listed.Output.Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length != 2 || !parts[0].StartsWith("100644 blob ", StringComparison.Ordinal)) return null;
            entries.Add(parts[1], parts[0] + "\t" + parts[1].Split('/')[^1]);
        }
        foreach (var (path, content) in files)
        {
            var blob = await run(["hash-object", "-w", "--stdin"], content, 512);
            if (blob.Exit != 0 || !GitHubRepoReader.ValidCommit(blob.Output)) return null;
            entries[path] = $"100644 blob {blob.Output}\t{path.Split('/')[^1]}";
        }
        async Task<string?> Tree(string prefix)
        {
            var lines = new List<string>();
            foreach (var group in entries.Where(entry => entry.Key.StartsWith(prefix, StringComparison.Ordinal)).GroupBy(entry => entry.Key[prefix.Length..].Split('/')[0]))
            {
                if (entries.TryGetValue(prefix + group.Key, out var file)) lines.Add(file);
                else if (await Tree(prefix + group.Key + "/") is { } child) lines.Add($"040000 tree {child}\t{group.Key}");
                else return null;
            }
            var result = await run(["mktree"], string.Join('\n', lines) + "\n", 512);
            return result.Exit == 0 && GitHubRepoReader.ValidCommit(result.Output) ? result.Output : null;
        }
        return await Tree("");
    }

    internal sealed record Candidate(ProjectChatEndpoints.RepoCodeSelection? Target, string? Error);
    /// <summary>Safe implementation diagnostics. Never contains prompts or raw provider replies.</summary>
    internal sealed record ModelDiagnostic(string Code, string Detail, string NextStep, long? ElapsedMs = null);
    internal sealed record Result(string Status, string Message, string? Branch = null, string? Commit = null, string? Output = null,
        string? FailedStage = null, ModelDiagnostic? Diagnostic = null);
}
