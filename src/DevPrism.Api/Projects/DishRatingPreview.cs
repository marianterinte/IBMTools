// Spec: 12_SECURITY_AND_OPERATIONS and ADR-26. Fixed rootless Podman profile for DishRating.
namespace DevPrism.Api.Projects;

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Mcp;

/// <summary>Runs and observes one operator-configured preview without inheriting Prism credentials.</summary>
internal sealed class DishRatingPreview(IConfiguration config, IHostApplicationLifetime lifetime, GitHubRepoReader reader)
{
    private const string OwnerLabel = "devprism.app-preview";
    private const string RevisionLabel = "devprism.preview-main";
    private const string AppUrl = "http://127.0.0.1:5181/";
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
    private string? pendingRestart;

    /// <summary>Limits main-based preview builds to the same project and repository as the configured delivery runner.</summary>
    internal bool CanRestartFromMain(Guid projectId, string? repository) => ProfileFor(projectId) is not null
        && Guid.TryParse(config["Bootstrap:ProjectId"], out var deliveryProject) && projectId == deliveryProject
        && GitHubRepoRef.Parse(repository) is { } repo
        && string.Equals(repo, GitHubRepoRef.Parse(config["Bootstrap:Repository"]), StringComparison.OrdinalIgnoreCase);

    /// <summary>Reports actual pod state and validates both the frontend and its API proxy.</summary>
    internal async Task<Status> Read(Guid projectId, string? repository, CancellationToken ct)
    {
        if (ProfileFor(projectId) is not { } profile) return NotConfigured();
        string? error;
        lock (gate)
        {
            if (transition is { } active) return active;
            error = lastError;
        }

        Status observed;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await CheckPodman(profile, deadline.Token);
            var pod = await FindPod(profile, deadline.Token);
            if (pod is null)
                observed = error is null ? new("Stopped", "The local preview is stopped.", null, true, false)
                    : new("Failed", error, null, true, false);
            else if (pod.State == "Running" && await IsReady(deadline.Token))
                observed = new("Ready", error ?? "The React frontend and .NET API are responding.", AppUrl, false, true, Revision: pod.Revision,
                    RefreshFailed: error is not null);
            else
                observed = new("Unavailable", error ?? "The preview exists but is not ready. Stop it, then start it again.", null, false, true);
        }
        catch (Exception ex) when (IsOperationFailure(ex) && !ct.IsCancellationRequested)
        {
            observed = new("Unavailable", Explain(ex, "Podman could not be checked. Start the rootless Podman machine and refresh."), null, false, false);
        }
        lock (gate) return transition ?? observed with { CanRestartFromMain = CanRestartFromMain(projectId, repository) };
    }

    /// <summary>Serializes lifecycle actions and keeps an accepted operation independent of browser navigation.</summary>
    internal Status Request(Guid projectId, bool start)
    {
        if (ProfileFor(projectId) is not { } profile) return NotConfigured();
        lock (gate)
        {
            if (transition is not null) return new("Busy", "Another preview operation is still running.");
            return Begin(profile, start, null);
        }
    }

    /// <summary>Queues an authorized main rebuild; a confirmed merge can follow an already-running operation.</summary>
    internal Status RestartFromMain(Guid projectId, string? repository, bool afterMerge = false)
    {
        if (ProfileFor(projectId) is not { } profile || !CanRestartFromMain(projectId, repository)) return NotConfigured();
        var repo = GitHubRepoRef.Parse(repository)!;
        lock (gate)
        {
            if (transition is null) return Begin(profile, true, repo);
            if (afterMerge) pendingRestart = repo;
            return new("Busy", "Another preview operation is still running.");
        }
    }

    /// <summary>Starts one lifecycle operation under the preview gate.</summary>
    private Status Begin(Profile profile, bool start, string? repository)
    {
        var receipt = repository is not null ? new Status("Restarting", "Rebuilding the frontend and API from GitHub main…", CanRestartFromMain: true)
            : start ? new("Starting", "Building and starting DishRating in Podman…") : new("Stopping", "Stopping the DishRating preview…");
        transition = receipt;
        lastError = null;
        _ = Task.Run(() => Change(profile, start, repository));
        return receipt;
    }

    /// <summary>Runs the accepted operation with a deadline and records sanitized failures for the status view.</summary>
    private async Task Change(Profile profile, bool start, string? repository)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(start ? TimeSpan.FromMinutes(3) : TimeSpan.FromSeconds(25));
        string? error = null;
        try
        {
            await CheckPodman(profile, deadline.Token);
            if (start) await Start(profile, repository, deadline.Token);
            else if (await FindPod(profile, deadline.Token) is { } pod) await Remove(profile, pod.Id, deadline.Token);
        }
        catch (Exception ex) when (IsOperationFailure(ex))
        {
            error = Explain(ex, start ? "The preview could not start. Check Podman and the local DishRating profile."
                : "The preview could not stop. Check Podman and try again.");
        }
        finally
        {
            lock (gate)
            {
                lastError = error;
                transition = null;
                var queued = pendingRestart;
                pendingRestart = null;
                if (queued is not null && !lifetime.ApplicationStopping.IsCancellationRequested) Begin(profile, true, queued);
            }
        }
    }

    /// <summary>Builds an offline source snapshot and starts its two services on an isolated network.</summary>
    private async Task Start(Profile profile, string? repository, CancellationToken ct)
    {
        var existing = await FindPod(profile, ct);
        if (repository is null && existing is not null)
        {
            if (existing.State == "Running" && await IsReady(ct)) return;
            throw new PreviewFailure("Stop the existing preview before starting it again.");
        }

        var context = Directory.CreateTempSubdirectory("prism-dishrating-");
        string? podId = null;
        try
        {
            string? revision = null;
            if (repository is null) StageCheckout(profile, context.FullName);
            else
            {
                var snapshot = await reader.ReadMainFiles(repository, SourceFiles, ct);
                if (snapshot is not { Status: "Ready", Commit: { } commit, Excerpts: { } excerpts })
                    throw new PreviewFailure($"Could not load GitHub main ({snapshot.Status}). Retry restarting the preview.");
                var files = excerpts.ToDictionary(file => file.Path, file => file.Text);
                if (!DotNetReactBootstrap.HasPreviewDependencies(files))
                    throw new PreviewFailure("GitHub main changed the build dependencies. Update the offline preview profile before retrying.");
                foreach (var (path, text) in files)
                {
                    var destination = Path.Combine(context.FullName, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.WriteAllText(destination, text);
                }
                revision = commit;
            }
            WriteBuildFiles(profile, context.FullName);
            await Require(profile, ["build", "--pull=never", "--network=none", "--http-proxy=false", "--memory=640m",
                "--target", "api", "--tag", profile.Name + "-api", context.FullName], "The DishRating .NET API build failed.", ct);
            await Require(profile, ["build", "--pull=never", "--network=none", "--http-proxy=false", "--memory=640m",
                "--target", "web", "--tag", profile.Name + "-web", context.FullName], "The DishRating React frontend build failed.", ct);
            await EnsureNetwork(profile, ct);
            // Keep the working preview until both replacements have built successfully.
            if (existing is not null) await Remove(profile, existing.Id, ct);
            string[] revisionLabel = revision is null ? [] : ["--label", $"{RevisionLabel}={revision}"];
            podId = await Require(profile, ["pod", "create", "--name", profile.Name, "--label", profile.Label,
                .. revisionLabel, "--network", profile.Name, "--publish", "127.0.0.1:5181:8080"], "Could not create the isolated DishRating pod.", ct);
            if (!IsId(podId)) throw new PreviewFailure("Podman did not return a valid preview pod ID.");
            await Require(profile, ["create", "--pod", podId, "--name", profile.Name + "-api", .. Restricted,
                "--memory=300m", "--cpus=1", "--workdir=/tmp", "--env=ASPNETCORE_URLS=http://127.0.0.1:5080",
                "--entrypoint=dotnet", "localhost/" + profile.Name + "-api", "/app/DishRating.Api.dll"], "Could not prepare the DishRating API container.", ct);
            await Require(profile, ["create", "--pod", podId, "--name", profile.Name + "-web", .. Restricted,
                "--memory=240m", "--cpus=1", "--workdir=/app", "--entrypoint=node", "localhost/" + profile.Name + "-web",
                "/starter/node_modules/vite/bin/vite.js", "preview", "--config", "/app/preview.config.mjs", "--configLoader", "native", "--host", "0.0.0.0",
                "--port", "8080", "--strictPort"], "Could not prepare the DishRating frontend container.", ct);
            await Require(profile, ["pod", "start", podId], "Could not start DishRating. Check whether local port 5181 is in use.", ct);
            for (var attempt = 0; attempt < 15; attempt++)
            {
                if (await IsReady(ct)) return;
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
    private static void WriteBuildFiles(Profile profile, string destination)
    {
        File.WriteAllText(Path.Combine(destination, "Containerfile"), $$"""
            FROM {{profile.DotNetImage}} AS api
            WORKDIR /src
            COPY --chown=1000:1000 api/ /src/
            RUN chown 1000:1000 /src && mkdir /app && chown 1000:1000 /app
            USER 1000:1000
            ENV HOME=/tmp DOTNET_CLI_HOME=/tmp DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_PROCESSOR_COUNT=2
            RUN dotnet publish DishRating.Api.csproj -c Release -o /app --disable-build-servers -p:NuGetAudit=false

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
    private static async Task<bool> IsReady(CancellationToken ct)
    {
        try
        {
            using var frontend = await Readiness.GetAsync(AppUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!frontend.IsSuccessStatusCode || frontend.Content.Headers.ContentType?.MediaType != "text/html") return false;
            using var backend = await Readiness.GetAsync(AppUrl + "api/health", ct);
            if (!backend.IsSuccessStatusCode || backend.Content.Headers.ContentType?.MediaType != "application/json") return false;
            using var body = JsonDocument.Parse(await backend.Content.ReadAsByteArrayAsync(ct));
            return body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("status", out var status)
                && status.ValueKind == JsonValueKind.String && status.GetString() == "ok";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or JsonException)
        { return false; }
    }

    /// <summary>Queries only the selected rootless Podman connection.</summary>
    private static async Task CheckPodman(Profile profile, CancellationToken ct)
    {
        var result = await Run(profile, ["info", "--format", "{{.Host.Security.Rootless}}"], ct);
        if (result is not { Exit: 0, Output: "true" })
            throw new PreviewFailure("Start the rootless Podman machine, then refresh this page.");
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
        return new(id!, entry.GetProperty("Status").GetString(), GitHubRepoReader.ValidCommit(revision) ? revision : null);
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
        _ = await Require(profile, ["pod", "rm", "--force", "--time", "5", id], "Could not stop the DishRating preview.", ct);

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
            && IsId(dotnet) && IsId(node) ? new(podman, checkout, dotnet!, node!, "prism-dishrating-" + id.ToString("N")) : null;
    }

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

    /// <summary>Invokes rootless Podman without a host shell, using bounded output and a minimal environment.</summary>
    private static async Task<(int Exit, string Output)> Run(Profile profile, string[] args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(profile.Podman) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "SystemRoot", "WINDIR", "PROGRAMDATA", "USERPROFILE", "HOME", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP", "XDG_RUNTIME_DIR" })
            if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
        foreach (var arg in new[] { "--connection", "podman-machine-default" }.Concat(args)) start.ArgumentList.Add(arg);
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

    private sealed record Profile(string Podman, string Checkout, string DotNetImage, string NodeImage, string Name)
    {
        internal string Label => $"{OwnerLabel}={Name}";
    }
    private sealed record Pod(string Id, string? State, string? Revision);
    private sealed class PreviewFailure(string message) : Exception(message);

    /// <summary>Safe preview state and available actions for the workspace; a URL is returned only when ready.</summary>
    internal sealed record Status(string State, string Message, string? Url = null, bool CanStart = false, bool CanStop = false,
        bool CanRestartFromMain = false, string? Revision = null, bool RefreshFailed = false);
}
