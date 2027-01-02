// Spec: 12_SECURITY_AND_OPERATIONS and ADR-26. Fixed rootless Podman profile for DishRating.
namespace DevPrism.Api.Projects;

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Ai;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;

/// <summary>Runs and observes one operator-configured preview without inheriting Prism credentials.</summary>
internal sealed partial class DishRatingPreview(IConfiguration config, IHostApplicationLifetime lifetime, GitHubRepoReader reader, DotNetReactBootstrap runner)
{
    private const string OwnerLabel = "devprism.app-preview";
    private const string RevisionLabel = "devprism.preview-main";
    private const string FeatureLabel = "devprism.preview-feature";
    private const string MachineName = "podman-machine-default";
    private const string ConnectionUnavailable = "The rootless Podman connection is unavailable. Check podman-machine-default in Podman Desktop, then check status again.";
    private static readonly SemaphoreSlim MachineStart = new(1);
    private static readonly HttpClient Readiness = new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
    }) { Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 4096 };

    private static readonly string[] SourceFiles = ["api/DishRating.Api.csproj", "api/Program.cs", "web/index.html",
        "web/package.json", "web/package-lock.json", "web/src/main.jsx", "web/src/dishes.js"];
    private static readonly string[] Restricted = ["--pull=never", "--http-proxy=false", "--read-only", "--cap-drop=all",
        "--security-opt=no-new-privileges", "--user=1000:1000", "--pids-limit=96", "--image-volume=ignore"];

    private readonly object gate = new();
    private Status? transition;
    private string? lastError;
    private string? lastMachineError;
    private string? pendingRestart;
    private readonly Dictionary<Guid, Status> branchTransitions = [];
    private readonly Dictionary<Guid, (Guid Feature, string Message)> branchErrors = [];

    /// <summary>Limits main-based preview builds to the same project and repository as the configured delivery runner.</summary>
    internal bool CanRestartFromMain(Guid projectId, string? repository) => ProfileFor(projectId) is not null
        && Guid.TryParse(config["Bootstrap:ProjectId"], out var deliveryProject) && projectId == deliveryProject
        && GitHubRepoRef.Parse(repository) is { } repo
        && string.Equals(repo, GitHubRepoRef.Parse(config["Bootstrap:Repository"]), StringComparison.OrdinalIgnoreCase);

    /// <summary>Reports actual pod state and validates both the frontend and its API proxy.</summary>
    internal async Task<Status> Read(Guid projectId, string? repository, CancellationToken ct)
    {
        if (ProfileFor(projectId) is not { } profile) return NotConfigured();
        string? error, machineError;
        lock (gate)
        {
            if (transition is { } active) return active;
            error = lastError;
            machineError = lastMachineError;
        }

        Status observed;
        var connectionReady = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            connectionReady = await IsRootlessConnectionReady(profile, deadline.Token);
            if (!connectionReady)
            {
                observed = await InspectMachineState(profile, deadline.Token) switch
                {
                    "stopped" => new("PodmanStopped", machineError ?? "The Podman machine is stopped. Start Podman to enable the preview controls."),
                    "starting" => new("Unavailable", "Podman is starting outside Prism. Check status once the machine is ready."),
                    _ => new("Unavailable", machineError ?? ConnectionUnavailable),
                };
            }
            else
            {
                var pod = await FindPod(profile, deadline.Token);
                if (pod is null)
                    observed = error is null ? new("Stopped", "The local preview is stopped.", CanStart: true)
                        : new("Failed", error, CanStart: true);
                else if (pod.State == "Running" && await IsReady(profile, deadline.Token))
                    observed = new("Ready", error ?? "The React frontend and .NET API are responding.", profile.Url, CanStop: true, Revision: pod.Revision,
                        RefreshFailed: error is not null);
                else
                    observed = new("Unavailable", error ?? "The preview exists but is not ready. Stop it, then start it again.", CanStop: true);
            }
        }
        catch (Exception ex) when (IsOperationFailure(ex) && !ct.IsCancellationRequested)
        {
            observed = new("Unavailable", Explain(ex, connectionReady ? "Podman is reachable, but the preview pod could not be checked."
                : ConnectionUnavailable));
        }
        lock (gate)
        {
            if (transition is { } active) return active;
            if (connectionReady && lastMachineError == machineError) lastMachineError = null;
            return observed with { CanRestartFromMain = (observed.CanStart || observed.CanStop) && CanRestartFromMain(projectId, repository) };
        }
    }

    /// <summary>Serializes lifecycle actions and keeps an accepted operation independent of browser navigation.</summary>
    internal Status Request(Guid projectId, bool start) => Request(projectId, start ? Operation.Start : Operation.Stop);

    /// <summary>On workstation startup, resume an owned stopped pod or create the configured preview from checkout.</summary>
    internal async Task<string> RestoreOnStartup(Guid projectId, string? repository, CancellationToken ct)
    {
        if (ProfileFor(projectId) is not { } profile) return "NotConfigured";
        var status = await Read(projectId, repository, ct);
        if (status.State == "Stopped") return Request(projectId, start: true).State;
        if (status.State != "Unavailable") return status.State;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            // After a machine restart the preview can still exist, with its images and exact revision intact.
            if (await FindPod(profile, deadline.Token) is not { State: "Exited" or "Stopped" } pod) return status.State;
            await Require(profile, ["pod", "start", pod.Id], "Could not resume the existing DishRating preview pod.", deadline.Token);
            return "Resumed";
        }
        catch (Exception error) when (!ct.IsCancellationRequested && IsOperationFailure(error)) { return "Unavailable"; }
    }

    /// <summary>Lets the configured preview project explicitly recover a stopped Windows Podman machine.</summary>
    internal Status RequestPodmanStart(Guid projectId) => OperatingSystem.IsWindows() ? Request(projectId, Operation.StartPodman)
        : new("NotConfigured", "This preview can only start the Podman machine on Windows.");

    private Status Request(Guid projectId, Operation operation)
    {
        if (ProfileFor(projectId) is not { } profile) return NotConfigured();
        lock (gate)
        {
            if (transition is not null) return new("Busy", "Another preview operation is still running.");
            return Begin(profile, operation);
        }
    }

    /// <summary>Queues an authorized main rebuild; a confirmed merge can follow an already-running operation.</summary>
    internal Status RestartFromMain(Guid projectId, string? repository, bool afterMerge = false)
    {
        if (ProfileFor(projectId) is not { } profile || !CanRestartFromMain(projectId, repository)) return NotConfigured();
        var repo = GitHubRepoRef.Parse(repository)!;
        lock (gate)
        {
            if (transition is null) return Begin(profile, Operation.Start, repo);
            if (afterMerge) pendingRestart = repo;
            return new("Busy", "Another preview operation is still running.");
        }
    }

    /// <summary>Observes the independent review pod without attributing another feature's runtime to this PR.</summary>
    internal async Task<Status> ReadBranch(ProjectRecord project, Guid featureId, CancellationToken ct)
    {
        if (BranchProfile(project) is not { } profile) return NotConfigured();
        lock (gate)
        {
            if (branchTransitions.TryGetValue(project.Id, out var active)) return active.FeatureId == featureId ? active : BranchBusy();
        }
        var starter = !IsDemoProject(project.Id);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ownsPod = false;
        try
        {
            if (!await IsRootlessConnectionReady(profile, deadline.Token))
                return new("Unavailable", "Start the local rootless Podman machine from App preview, then check this branch preview again.");
            var pod = await FindPod(profile, deadline.Token);
            ownsPod = pod?.FeatureId == featureId;
            Profile? running = null;
            if (ownsPod && pod is { State: "Running", Revision: not null })
            {
                var candidate = starter ? await ResolveStarterPort(profile, pod.Id, deadline.Token) : profile;
                if (await IsReady(candidate, deadline.Token, starter)) running = candidate;
            }
            lock (gate)
            {
                if (branchTransitions.TryGetValue(project.Id, out var active)) return active.FeatureId == featureId ? active : BranchBusy();
                var error = branchErrors.TryGetValue(project.Id, out var failed) && failed.Feature == featureId ? failed.Message : null;
                if (pod is null) return new(error is null ? "Stopped" : "Failed", error ?? "The branch preview is stopped.", CanStart: true);
                if (pod.FeatureId != featureId)
                    return new("Occupied", error ?? "Another feature is using the branch preview slot. Starting this preview replaces it after the build.", CanStart: true);
                return running is not null ? new("Ready", error ?? "The tested branch is running.", running.Url, CanStart: true, CanStop: true,
                    Revision: pod.Revision, RefreshFailed: error is not null, FeatureId: featureId)
                    : new("Unavailable", error ?? "The branch preview did not become ready.", CanStart: true, CanStop: true, FeatureId: featureId);
            }
        }
        catch (Exception ex) when (IsOperationFailure(ex) && !ct.IsCancellationRequested)
        {
            return new("Unavailable", Explain(ex, "The branch preview could not be checked."),
                CanStart: ownsPod, CanStop: ownsPod, FeatureId: ownsPod ? featureId : null);
        }
    }

    /// <summary>Admits a tested-branch build or stops the preview currently owned by this feature.</summary>
    internal Status RequestBranch(ProjectRecord project, Guid featureId, BranchSource? source = null, PreparedStarter? prepared = null)
    {
        var start = source is not null || prepared is not null;
        if (BranchProfile(project, forStop: !start) is not { } profile
            || source is not null && !CanRestartFromMain(project.Id, source.Repository)
            || prepared is not null && (IsDemoProject(project.Id) || !GitHubRepoReader.ValidCommit(prepared.Commit))) return NotConfigured();
        lock (gate)
        {
            if (branchTransitions.ContainsKey(project.Id)) return BranchBusy();
            if (prepared is not null && !starterBuild.Wait(0)) return new("Busy", "Another starter is building. Try again when it finishes.");
            var receipt = new Status(start ? "Starting" : "Stopping",
                start ? "Building the exact tested commit in Podman…" : "Stopping this branch preview…", FeatureId: featureId);
            branchErrors.Remove(project.Id);
            branchTransitions[project.Id] = receipt;
            _ = Task.Run(() => ChangeBranch(profile, featureId, source, prepared));
            return receipt;
        }
    }

    /// <summary>Builds or stops the independent review runtime with a bounded lifetime.</summary>
    private async Task ChangeBranch(Profile profile, Guid featureId, BranchSource? source, PreparedStarter? prepared)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(source is null && prepared is null ? TimeSpan.FromSeconds(25) : TimeSpan.FromMinutes(3));
        string? error = null;
        try
        {
            if (!await IsRootlessConnectionReady(profile, deadline.Token)) throw new PreviewFailure(ConnectionUnavailable);
            if (prepared is not null) await Start(profile, null, deadline.Token, featureId: featureId, prepared: prepared);
            else if (source is not null) await Start(profile, source.Repository, deadline.Token, source, featureId);
            else if (await FindPod(profile, deadline.Token) is { } pod && pod.FeatureId == featureId) await Remove(profile, pod.Id, deadline.Token);
        }
        catch (Exception ex) when (IsOperationFailure(ex))
        { error = Explain(ex, "The branch preview operation failed. Check Podman and try again."); }
        finally
        {
            lock (gate)
            {
                if (error is null) branchErrors.Remove(profile.ProjectId);
                else branchErrors[profile.ProjectId] = (featureId, error);
                branchTransitions.Remove(profile.ProjectId);
                if (prepared is not null) starterBuild.Release();
            }
        }
    }

    private static Status BranchBusy() => new("Busy", "Another branch preview operation is still running.");

    /// <summary>Starts one lifecycle operation under the preview gate.</summary>
    private Status Begin(Profile profile, Operation operation, string? repository = null)
    {
        Status receipt = operation switch
        {
            Operation.StartPodman => new("StartingPodman", "Starting the Podman machine and checking its rootless connection…"),
            Operation.Stop => new("Stopping", "Stopping the DishRating preview…"),
            _ => repository is null ? new("Starting", "Building and starting DishRating in Podman…")
                : new("Restarting", "Rebuilding the frontend and API from GitHub main…"),
        };
        transition = receipt;
        if (operation == Operation.StartPodman) lastMachineError = null;
        else lastError = null;
        _ = Task.Run(() => Change(profile, operation, repository));
        return receipt;
    }

    /// <summary>Runs the accepted operation with a deadline and records sanitized failures for the status view.</summary>
    private async Task Change(Profile profile, Operation operation, string? repository)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(operation switch
        {
            Operation.StartPodman => TimeSpan.FromMinutes(2),
            Operation.Stop => TimeSpan.FromSeconds(25),
            _ => TimeSpan.FromMinutes(3),
        });
        string? error = null;
        try
        {
            if (operation == Operation.StartPodman) await StartPodman(profile, deadline.Token);
            else
            {
                if (!await IsRootlessConnectionReady(profile, deadline.Token)) throw new PreviewFailure(ConnectionUnavailable);
                if (operation == Operation.Start) await Start(profile, repository, deadline.Token);
                else if (await FindPod(profile, deadline.Token) is { } pod) await Remove(profile, pod.Id, deadline.Token);
            }
        }
        catch (Exception ex) when (IsOperationFailure(ex))
        {
            error = Explain(ex, operation switch
            {
                Operation.StartPodman => "Prism could not start Podman. Start the existing machine in Podman Desktop, then check status again.",
                Operation.Stop => "The preview could not stop. Check Podman and try again.",
                _ => "The preview could not start. Check Podman and the local DishRating profile.",
            });
        }
        finally
        {
            lock (gate)
            {
                if (operation == Operation.StartPodman) lastMachineError = error;
                else lastError = error;
                transition = null;
                var queued = pendingRestart;
                pendingRestart = null;
                if (queued is not null && !lifetime.ApplicationStopping.IsCancellationRequested) Begin(profile, Operation.Start, queued);
            }
        }
    }

    /// <summary>Builds an offline source snapshot and starts its two services on an isolated network.</summary>
    private async Task Start(Profile profile, string? repository, CancellationToken ct, BranchSource? branch = null, Guid? featureId = null,
        (string Slug, string Name)? starterProject = null, PreparedStarter? prepared = null)
    {
        var starter = starterProject is not null || prepared is not null;
        var app = starter ? "starter" : "DishRating";
        var apiProject = starter ? ProjectStarter.ApiProject : "DishRating.Api.csproj";
        var existing = await FindPod(profile, ct);
        if (repository is null && existing is not null && (prepared is null || existing.Revision == prepared.Commit && existing.FeatureId == featureId))
        {
            var running = starter ? await ResolveStarterPort(profile, existing.Id, ct) : profile;
            if (existing.State == "Running" && await IsReady(running, ct, starter)) return;
            if (featureId is null) throw new PreviewFailure("Stop the existing preview before starting it again.");
        }

        var context = Directory.CreateTempSubdirectory("prism-preview-");
        string? podId = null;
        try
        {
            string? revision = null;
            if (prepared is not null)
            {
                revision = prepared.Commit;
                foreach (var (path, text) in prepared.Files.Where(file => file.Key != "README.md"))
                {
                    var destination = Path.Combine(context.FullName, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.WriteAllText(destination, text);
                }
            }
            else if (starterProject is { } source) ProjectStarter.Stage(context.FullName, source.Slug, source.Name);
            else if (repository is null) StageCheckout(profile, context.FullName);
            else
            {
                var snapshot = branch switch
                {
                    null => await reader.ReadMainFiles(repository, SourceFiles, ct),
                    { Local: true } => await runner.ReadLocalFeaturePreview(profile.ProjectId, repository, branch.Branch, branch.Head, SourceFiles, ct),
                    _ => await reader.ReadTestedBranchFiles(repository, branch.Branch, branch.Head, SourceFiles, ct),
                };
                if (snapshot is not { Status: "Ready", Commit: { } commit, Excerpts: { } excerpts })
                    throw new PreviewFailure($"Could not load {(branch is null ? "GitHub main" : branch.Local ? "the tested local branch" : "the tested PR branch")} ({snapshot.Status}). Check the source and retry.");
                var files = excerpts.ToDictionary(file => file.Path, file => file.Text);
                if (!DotNetReactBootstrap.HasPreviewDependencies(files))
                    throw new PreviewFailure("The source changed the build dependencies. Update the offline preview profile before retrying.");
                foreach (var (path, text) in files)
                {
                    var destination = Path.Combine(context.FullName, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.WriteAllText(destination, text);
                }
                revision = commit;
            }
            if (!starter && featureId is null && MonitoringDemo.Enabled(config, profile.ProjectId)) StageMonitoringDemo(context.FullName);
            WriteBuildFiles(profile, context.FullName, apiProject);
            string[] imageLabel = starter ? ["--label", profile.Label] : [];
            await Require(profile, ["build", "--pull=never", "--network=none", "--http-proxy=false", "--memory=640m",
                .. imageLabel, "--target", "api", "--tag", profile.Name + "-api", context.FullName], $"The {app} .NET API build failed.", ct);
            await Require(profile, ["build", "--pull=never", "--network=none", "--http-proxy=false", "--memory=640m",
                .. imageLabel, "--target", "web", "--tag", profile.Name + "-web", context.FullName], $"The {app} React frontend build failed.", ct);
            await EnsureNetwork(profile, ct);
            // Keep the working preview until both replacements have built successfully.
            if (existing is not null) await Remove(profile, existing.Id, ct);
            string[] revisionLabel = revision is null ? [] : ["--label", $"{RevisionLabel}={revision}"];
            string[] featureLabel = featureId is null ? [] : ["--label", $"{FeatureLabel}={featureId:D}"];
            var port = starter ? "127.0.0.1::8080" : $"127.0.0.1:{profile.Port}:8080";
            podId = await Require(profile, ["pod", "create", "--name", profile.Name, "--label", profile.Label,
                .. revisionLabel, .. featureLabel, "--network", profile.Name, "--publish", port], $"Could not create the isolated {app} pod.", ct);
            if (!IsId(podId)) throw new PreviewFailure("Podman did not return a valid preview pod ID.");
            var running = starter ? await ResolveStarterPort(profile, podId, ct) : profile;
            string[] projectEnv = starter ? ["--env", $"PRISM_STARTER_PROJECT={profile.ProjectId:D}"] : [];
            await Require(profile, ["create", "--pod", podId, "--name", profile.Name + "-api", .. Restricted,
                "--memory=300m", "--cpus=1", "--workdir=/tmp", "--env=ASPNETCORE_URLS=http://127.0.0.1:5080",
                .. projectEnv, "--entrypoint=dotnet", "localhost/" + profile.Name + "-api",
                "/app/" + Path.GetFileNameWithoutExtension(apiProject) + ".dll"], $"Could not prepare the {app} API container.", ct);
            await Require(profile, ["create", "--pod", podId, "--name", profile.Name + "-web", .. Restricted,
                "--memory=240m", "--cpus=1", "--workdir=/app", "--entrypoint=node", "localhost/" + profile.Name + "-web",
                "/starter/node_modules/vite/bin/vite.js", "preview", "--config", "/app/preview.config.mjs", "--configLoader", "native", "--host", "0.0.0.0",
                "--port", "8080", "--strictPort"], $"Could not prepare the {app} frontend container.", ct);
            await Require(profile, ["pod", "start", podId], $"Could not start the {app} preview. Check whether local port {running.Port} is in use.", ct);
            for (var attempt = 0; attempt < 15; attempt++)
            {
                if (await IsReady(running, ct, starter)) return;
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            throw new PreviewFailure("The frontend and API did not both become ready. Start the preview again to retry.");
        }
        catch
        {
            // Recover only the exact pod created by this attempt; leave unrelated workloads alone.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try
            {
                if (IsId(podId)) await Remove(profile, podId!, cleanup.Token);
            }
            catch (Exception ex) when (IsOperationFailure(ex)) { }
            throw;
        }
        finally
        {
            try { context.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Copies only the supported application inputs; no repository configuration, credentials or host mounts.</summary>
    private static void StageCheckout(Profile profile, string destination)
    {
        foreach (var relative in SourceFiles)
        {
            var path = profile.Checkout;
            foreach (var segment in relative.Split('/'))
            {
                path = Path.Combine(path, segment);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new PreviewFailure("The DishRating preview source must not contain linked files or directories.");
            }
            if (new FileInfo(path).Length > 256 * 1024)
                throw new PreviewFailure("A DishRating source file exceeds the preview size limit.");
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(path, target);
        }
    }

    /// <summary>Uses only Prism's build recipe and offline images for either source.</summary>
    private static void WriteBuildFiles(Profile profile, string destination, string apiProject)
    {
        File.WriteAllText(Path.Combine(destination, "Containerfile"), $$"""
            FROM {{profile.DotNetImage}} AS api
            WORKDIR /src
            COPY --chown=1000:1000 api/ /src/
            RUN chown 1000:1000 /src && mkdir /app && chown 1000:1000 /app
            USER 1000:1000
            ENV HOME=/tmp DOTNET_CLI_HOME=/tmp DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_PROCESSOR_COUNT=2
            RUN dotnet publish {{apiProject}} -c Release -o /app --disable-build-servers -p:NuGetAudit=false

            FROM {{profile.NodeImage}} AS web
            WORKDIR /app
            COPY --chown=1000:1000 web/ /app/
            RUN chown 1000:1000 /app && ln -s /starter/node_modules /app/node_modules
            USER 1000:1000
            ENV HOME=/tmp UV_THREADPOOL_SIZE=2 RAYON_NUM_THREADS=2
            RUN node /starter/node_modules/vite/bin/vite.js build --config /app/preview.config.mjs --configLoader native
            """);
        File.WriteAllText(Path.Combine(destination, "web", "preview.config.mjs"), """
            export default { preview: { proxy: { '/api': 'http://127.0.0.1:5080' } } };
            """);
    }

    /// <summary>Confirms the fixed loopback route serves HTML and returns DishRating's health shape through the frontend.</summary>
    private static async Task<bool> IsReady(Profile profile, CancellationToken ct, bool starter = false)
    {
        try
        {
            using var frontend = await Readiness.GetAsync(profile.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!frontend.IsSuccessStatusCode || frontend.Content.Headers.ContentType?.MediaType != "text/html") return false;
            using var backend = await Readiness.GetAsync(profile.Url + "api/health", ct);
            if (!backend.IsSuccessStatusCode || backend.Content.Headers.ContentType?.MediaType != "application/json") return false;
            using var body = JsonDocument.Parse(await backend.Content.ReadAsByteArrayAsync(ct));
            return body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("status", out var status)
                && status.ValueKind == JsonValueKind.String && status.GetString() == "ok"
                && (!starter || body.RootElement.TryGetProperty("projectId", out var project) && project.ValueKind == JsonValueKind.String
                    && project.TryGetGuid(out var id) && id == profile.ProjectId);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or JsonException)
        { return false; }
    }

    /// <summary>Queries only the selected Podman connection and never falls back to rootful.</summary>
    private static Task<bool> IsRootlessConnectionReady(Profile profile, CancellationToken ct) => IsRootlessConnectionReady(profile.Podman, ct);

    private static async Task<bool> IsRootlessConnectionReady(string podman, CancellationToken ct)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            return await Run(podman, ["info", "--format", "{{.Host.Security.Rootless}}"], probe.Token) is { Exit: 0, Output: "true" };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    /// <summary>Inspects the existing Windows machine with the local CLI, independently of its remote socket.</summary>
    private static Task<string?> InspectMachineState(Profile profile, CancellationToken ct) => InspectMachineState(profile.Podman, ct);

    private static async Task<string?> InspectMachineState(string podman, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var result = await Run(podman, ["machine", "inspect", "--format", "{{.State}}", MachineName], ct, machineCommand: true);
        return result.Exit == 0 ? result.Output : null;
    }

    internal static async Task<string?> ReadRunnerMachine(string podman, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        try { return await InspectMachineState(podman, deadline.Token); }
        catch (Exception error) when (IsOperationFailure(error) && !ct.IsCancellationRequested) { return null; }
    }

    internal static async Task<string?> StartRunnerMachine(string podman, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            await StartPodman(podman, deadline.Token);
            return null;
        }
        catch (Exception error) when (IsOperationFailure(error) && !ct.IsCancellationRequested)
        { return Explain(error, "Prism could not confirm Podman startup. Check the local machine and try again."); }
    }

    /// <summary>Starts only the pre-existing named VM; it never initializes, reconfigures, or stops a machine.</summary>
    private static Task StartPodman(Profile profile, CancellationToken ct) => StartPodman(profile.Podman, ct);

    private static async Task StartPodman(string podman, CancellationToken ct)
    {
        await MachineStart.WaitAsync(ct);
        try
        {
            if (await IsRootlessConnectionReady(podman, ct)) return;
            var state = await InspectMachineState(podman, ct);
            if (state == "stopped")
            {
                var result = await Run(podman, ["machine", "start", "--no-info", MachineName], ct, machineCommand: true);
                if (result.Exit != 0 && await InspectMachineState(podman, ct) is not ("running" or "starting"))
                    throw new PreviewFailure("Podman did not start. Retry here or start the existing machine in Podman Desktop.");
            }
            else if (state is not ("running" or "starting")) throw new PreviewFailure(ConnectionUnavailable);

            for (var attempt = 0; attempt < 12; attempt++)
            {
                if (await IsRootlessConnectionReady(podman, ct)) return;
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            throw new PreviewFailure("The Podman machine is running, but its rootless connection is not ready. Check podman-machine-default in Podman Desktop.");
        }
        finally { MachineStart.Release(); }
    }

    /// <summary>Resolves the owned pod by exact name and label, never adopting an unrelated workload.</summary>
    private static async Task<Pod?> FindPod(Profile profile, CancellationToken ct)
    {
        var output = await Require(profile, ["pod", "ps", "--filter", "name=^" + profile.Name + "$", "--format", "json"],
            "Podman could not list the preview pod.", ct);
        using var json = JsonDocument.Parse(output);
        if (json.RootElement.ValueKind == JsonValueKind.Null || json.RootElement.GetArrayLength() == 0) return null;
        var entry = json.RootElement[0];
        var id = entry.GetProperty("Id").GetString();
        if (!IsId(id) || entry.GetProperty("Name").GetString() != profile.Name
            || !entry.TryGetProperty("Labels", out var labels) || !Owns(labels, profile))
            throw new PreviewFailure("A different Podman workload uses the preview pod name.");
        var revision = labels.TryGetProperty(RevisionLabel, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        Guid? feature = labels.TryGetProperty(FeatureLabel, out var label) && label.ValueKind == JsonValueKind.String
            && Guid.TryParse(label.GetString(), out var parsed) ? parsed : null;
        return new(id!, entry.GetProperty("Status").GetString(), GitHubRepoReader.ValidCommit(revision) ? revision : null, feature);
    }

    /// <summary>Creates a dedicated internal network and verifies its owner and lack of an external route.</summary>
    private static async Task EnsureNetwork(Profile profile, CancellationToken ct)
    {
        var existing = await Run(profile, ["network", "exists", profile.Name], ct);
        if (existing.Exit == 1)
            await Require(profile, ["network", "create", "--internal", "--label", profile.Label, profile.Name], "Could not create the preview network.", ct);
        else if (existing.Exit != 0) throw new PreviewFailure("Could not check the preview network.");
        var result = await Require(profile, ["network", "inspect", "--format", "{{.Internal}}|{{json .Labels}}", profile.Name],
            "Could not inspect the preview network.", ct);
        if (!result.StartsWith("true|", StringComparison.Ordinal)) throw new PreviewFailure("The preview network must be internal.");
        using var labels = JsonDocument.Parse(result[5..]);
        if (!Owns(labels.RootElement, profile)) throw new PreviewFailure("A different workload uses the preview network name.");
    }

    /// <summary>Checks the ownership label rather than the display name alone.</summary>
    private static bool Owns(JsonElement labels, Profile profile) => labels.ValueKind == JsonValueKind.Object
        && labels.TryGetProperty(OwnerLabel, out var owner) && owner.GetString() == profile.Name;

    /// <summary>Removes only the already verified pod by its immutable ID, allowing graceful container shutdown.</summary>
    private static async Task Remove(Profile profile, string id, CancellationToken ct) =>
        _ = await Require(profile, ["pod", "rm", "--force", "--time", "5", id], "Could not stop the preview pod.", ct);

    /// <summary>Resolves the explicitly enabled project and pre-provisioned offline build images.</summary>
    private Profile? ProfileFor(Guid id)
    {
        if (!Guid.TryParse(config["AppPreview:ProjectId"], out var enabled) || id != enabled) return null;
        var podman = config["AppPreview:PodmanPath"];
        var checkout = config["AppPreview:Checkout"];
        var dotnet = config["AppPreview:DotNetImage"];
        var node = config["AppPreview:NodeImage"];
        return podman is not null && Path.IsPathFullyQualified(podman) && File.Exists(podman)
            && checkout is not null && Path.IsPathFullyQualified(checkout) && Directory.Exists(checkout)
            && IsId(dotnet) && IsId(node) ? new(id, podman, checkout, dotnet!, node!, "prism-dishrating-" + id.ToString("N")) : null;
    }

    /// <summary>Adds the workstation demo to the staged main preview only; repository files are not edited.</summary>
    private static void StageMonitoringDemo(string destination)
    {
        var apiPath = Path.Combine(destination, "api", "Program.cs");
        var api = File.ReadAllText(apiPath);
        var marker = Regex.Matches(api, @"^app\.Run\(\);\r?$", RegexOptions.Multiline | RegexOptions.NonBacktracking);
        var htmlPath = Path.Combine(destination, "web", "index.html");
        var html = File.ReadAllText(htmlPath);
        if (marker.Count != 1 || !html.Contains("</body>", StringComparison.OrdinalIgnoreCase))
            throw new PreviewFailure("This DishRating source does not support the local monitoring demo overlay.");
        File.WriteAllText(apiPath, api.Insert(marker[0].Index, ReadAsset("Failure.cs.txt") + "\n"));
        File.WriteAllText(htmlPath, html.Replace("</body>", "<script type=\"module\" src=\"/src/monitoring-demo.js\"></script></body>", StringComparison.OrdinalIgnoreCase));
        File.WriteAllText(Path.Combine(destination, "web", "src", "monitoring-demo.js"), "import './monitoring-demo.css'\n" + ReadAsset("button.js"));
        File.WriteAllText(Path.Combine(destination, "web", "src", "monitoring-demo.css"), ReadAsset("buttons.css"));

        static string ReadAsset(string name)
        {
            using var stream = typeof(DishRatingPreview).Assembly.GetManifestResourceStream("MonitoringDemo/" + name)
                ?? throw new PreviewFailure("A monitoring demo asset is missing from this Prism build.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }

    /// <summary>Returns only timestamped log lines from the configured and label-verified main preview pod.</summary>
    internal async Task<string?> ReadMonitoringLog(Guid projectId, CancellationToken ct)
    {
        if (ProfileFor(projectId) is not { } profile) return null;
        try
        {
            if (await FindPod(profile, ct) is not { State: "Running" } pod) return null;
            var identity = await Run(profile, ["container", "inspect", "--format", "{{.Id}}|{{.Pod}}", profile.Name + "-api"], ct);
            var parts = identity.Output.Split('|');
            if (identity.Exit != 0 || parts is not [var containerId, var podId] || !IsId(containerId) || podId != pod.Id) return null;
            var result = await Run(profile, ["logs", "--timestamps", "--since", "2m", "--tail", "50", containerId], ct);
            return result.Exit == 0 ? result.Output : null;
        }
        catch (Exception ex) when (IsOperationFailure(ex) && !ct.IsCancellationRequested) { return null; }
    }

    private Profile? BranchProfile(ProjectRecord project, bool forStop = false)
    {
        if (IsDemoProject(project.Id)) return ProfileFor(project.Id) is { } demo
            ? demo with { Name = demo.Name + "-review", Port = 5182 } : null;
        return (ProjectEndpoints.ManagedSource(project) is not null || forStop && ProjectStarter.IsInitialized(project))
            && StarterProfile(project.Id) is { } starter ? ReviewProfile(starter) : null;
    }

    private static Profile ReviewProfile(Profile starter) => starter with { Name = starter.Name + "-review" };

    /// <summary>Accepts only immutable SHA-256 IDs for resources and offline image inputs.</summary>
    private static bool IsId(string? id) => id is { Length: 64 } && id.All(char.IsAsciiHexDigitLower);

    /// <summary>Returns a sanitized diagnostic rather than forwarding arbitrary Podman output.</summary>
    private static string Explain(Exception error, string fallback) => error is PreviewFailure known ? known.Message : fallback;

    /// <summary>Limits friendly status handling to expected runtime and environment failures.</summary>
    private static bool IsOperationFailure(Exception error) => error is PreviewFailure or IOException or UnauthorizedAccessException
        or Win32Exception or InvalidOperationException or OperationCanceledException or JsonException or KeyNotFoundException;

    /// <summary>Requires a successful Podman result for a fixed operation.</summary>
    private static async Task<string> Require(Profile profile, string[] args, string failure, CancellationToken ct)
    {
        var result = await Run(profile, args, ct);
        return result.Exit == 0 ? result.Output : throw new PreviewFailure(failure);
    }

    /// <summary>Invokes Podman without a host shell, using bounded output and a minimal environment.</summary>
    private static Task<(int Exit, string Output)> Run(Profile profile, string[] args, CancellationToken ct) => Run(profile.Podman, args, ct);

    private static async Task<(int Exit, string Output)> Run(string podman, string[] args, CancellationToken ct, bool machineCommand = false)
    {
        var start = new ProcessStartInfo(podman) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "SystemRoot", "WINDIR", "PROGRAMDATA", "USERPROFILE", "HOME", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP", "XDG_RUNTIME_DIR" })
            if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
        if (!machineCommand)
        {
            start.ArgumentList.Add("--connection");
            start.ArgumentList.Add(MachineName);
        }
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new PreviewFailure("Podman could not start.");
        process.StandardInput.Close();
        var output = Drain(process.StandardOutput, 12_000, ct);
        var errors = Drain(process.StandardError, 0, ct);
        try
        {
            await process.WaitForExitAsync(ct);
            await errors;
            return (process.ExitCode, (await output).Trim());
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    /// <summary>Drains child-process streams without retaining unbounded logs.</summary>
    private static async Task<string> Drain(StreamReader reader, int limit, CancellationToken ct)
    {
        var result = new System.Text.StringBuilder();
        var buffer = new char[1024];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0) result.Append(buffer, 0, Math.Min(count, limit - result.Length));
        return result.ToString();
    }

    /// <summary>Explains missing workstation configuration without exposing paths.</summary>
    private static Status NotConfigured() => new("NotConfigured", "A local Podman preview profile is not configured for this project.");

    private enum Operation { Start, Stop, StartPodman }

    private sealed record Profile(Guid ProjectId, string Podman, string Checkout, string DotNetImage, string NodeImage, string Name, int Port = 5181)
    {
        internal string Label => $"{OwnerLabel}={Name}";
        internal string Url => $"http://127.0.0.1:{Port}/";
    }
    private sealed record Pod(string Id, string? State, string? Revision, Guid? FeatureId);
    private sealed class PreviewFailure(string message) : Exception(message);
    internal sealed record BranchSource(string Repository, string Branch, string Head, bool Local);

    /// <summary>Safe preview state and available actions for the workspace; a URL is returned only when ready.</summary>
    internal sealed record Status(string State, string Message, string? Url = null, bool CanStart = false, bool CanStop = false,
        bool CanRestartFromMain = false, string? Revision = null, bool RefreshFailed = false, Guid? FeatureId = null,
        string? Source = null, bool CanInitialize = false, bool RepositoryAuthorizationRequired = false);
}
