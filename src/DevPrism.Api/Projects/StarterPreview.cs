namespace DevPrism.Api.Projects;

using System.Text.Json;
using DevPrism.Infrastructure.Persistence;

internal sealed partial class DishRatingPreview
{
    private const string StarterSource = "Starter";
    private readonly Dictionary<Guid, Status> starterOperations = [];
    private readonly SemaphoreSlim starterBuild = new(1);

    internal bool IsDemoProject(Guid id) => Guid.TryParse(config["AppPreview:ProjectId"], out var demo) && id == demo;

    internal async Task<Status> ReadStarter(ProjectRecord project, CancellationToken ct)
    {
        var managed = ProjectEndpoints.ManagedSource(project);
        if (managed is null && ProjectEndpoints.DeliverySetupFor(project) is not null)
            return new("NotConfigured", "Complete Delivery setup in Project details to run this repository's verified code.");
        if (!ProjectStarter.IsInitialized(project))
        {
            var supported = ProjectStarter.Supports(project.BackendStack, project.FrontendStack);
            return new("NotConfigured", supported ? "Initialize a local starter to enable this project's preview."
                : "No preview source is configured. The local starter currently supports .NET + React.", CanInitialize: supported);
        }
        if (StarterProfile(project.Id) is not { } profile) return StarterUnavailable();

        var previous = StarterOperation(project.Id);
        if (previous?.State is "Starting" or "Stopping" or "StartingPodman") return previous;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        Status observed;
        try
        {
            if (!await IsRootlessConnectionReady(profile, deadline.Token))
                observed = await InspectMachineState(profile, deadline.Token) == "stopped"
                    ? new("PodmanStopped", previous?.Message ?? "Start the local rootless Podman machine to run the starter.")
                    : new("Unavailable", ConnectionUnavailable);
            else if (await FindPod(profile, deadline.Token) is not { } pod)
                observed = previous is { State: "Failed" } ? previous with { CanStart = true }
                    : new("Stopped", managed is not null ? "Start the verified GitHub main in Podman."
                        : "The local .NET + React starter is ready to build.", CanStart: true);
            else if (pod.State == "Running" && await ResolveStarterPort(profile, pod.Id, deadline.Token) is { } running
                && await IsReady(running, deadline.Token, starter: true))
                observed = new("Ready", "The React frontend and .NET API are responding.", running.Url, CanStop: true, Revision: pod.Revision,
                    CanRestartFromMain: ProjectEndpoints.ManagedSource(project) is not null);
            else
                observed = new("Unavailable", "The starter pod is not ready. Stop it, then start it again.", CanStop: true);
        }
        catch (Exception ex) when (IsOperationFailure(ex) && !ct.IsCancellationRequested)
        { observed = new("Unavailable", Explain(ex, "Could not check the starter preview."), CanStop: true); }

        var current = StarterOperation(project.Id);
        return current?.State is "Starting" or "Stopping" or "StartingPodman" ? current : observed with { Source = StarterSource };
    }

    internal bool CanBuildStarter(Guid id) => StarterProfile(id) is not null;

    internal sealed record PreparedStarter(Dictionary<string, string> Files, string Commit);

    internal Status RequestPreparedStarter(ProjectRecord project, Dictionary<string, string> files, string commit) =>
        RequestStarter(project, "start", new(files, commit));

    internal Status RequestStarter(ProjectRecord project, string action, PreparedStarter? prepared = null)
    {
        if (action == "start" && prepared is null && ProjectEndpoints.DeliverySetupFor(project) is not null)
            return new("NotConfigured", "Open Delivery setup or start the verified repository version from App preview.");
        if (!ProjectStarter.IsInitialized(project)) return NotConfigured();
        if (StarterProfile(project.Id) is not { } profile) return StarterUnavailable() with { State = "NotConfigured" };
        var operation = action switch { "start" => Operation.Start, "stop" => Operation.Stop, _ => Operation.StartPodman };
        lock (gate)
        {
            if (starterOperations.TryGetValue(project.Id, out var active) && active.State != "Failed")
                return new("Busy", "Another operation for this starter is in progress.");
            if (operation == Operation.Start && !starterBuild.Wait(0))
                return new("Busy", "Another starter is building. Try again when it finishes.");
            var receipt = operation switch
            {
                Operation.Start => new Status("Starting", "Building the .NET + React starter in Podman…", Source: StarterSource),
                Operation.Stop => new Status("Stopping", "Stopping the starter preview…", Source: StarterSource),
                _ => new Status("StartingPodman", "Starting the rootless Podman machine…", Source: StarterSource),
            };
            starterOperations[project.Id] = receipt;
            _ = Task.Run(() => ChangeStarter(profile, (project.Slug, project.Name), operation, prepared));
            return receipt;
        }
    }

    private Status? StarterOperation(Guid id)
    {
        lock (gate) return starterOperations.GetValueOrDefault(id);
    }

    private async Task ChangeStarter(Profile profile, (string Slug, string Name) project, Operation operation, PreparedStarter? prepared)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(operation == Operation.Stop ? TimeSpan.FromSeconds(25) : TimeSpan.FromMinutes(3));
        Status? failure = null;
        try
        {
            if (operation == Operation.StartPodman) await StartPodman(profile, deadline.Token);
            else
            {
                if (!await IsRootlessConnectionReady(profile, deadline.Token)) throw new PreviewFailure(ConnectionUnavailable);
                if (operation == Operation.Start) await Start(profile, null, deadline.Token, starterProject: project, prepared: prepared);
                else if (await FindPod(profile, deadline.Token) is { } pod) await Remove(profile, pod.Id, deadline.Token);
            }
        }
        catch (Exception ex) when (IsOperationFailure(ex) || ex is System.Resources.MissingManifestResourceException)
        { failure = new("Failed", Explain(ex, "The starter preview operation failed. Check Podman and try again."), Source: StarterSource); }
        finally
        {
            lock (gate)
            {
                if (failure is null) starterOperations.Remove(profile.ProjectId);
                else starterOperations[profile.ProjectId] = failure;
                if (operation == Operation.Start) starterBuild.Release();
            }
        }
    }

    /// <summary>Removes only resources owned by this starter. The project row is locked against new preview requests.</summary>
    internal async Task<string?> RemoveStarter(Guid projectId, CancellationToken ct)
    {
        lock (gate)
        {
            if (starterOperations.GetValueOrDefault(projectId) is { State: not "Failed" } || branchTransitions.ContainsKey(projectId))
                return "Wait for the preview operation to finish before deleting the project.";
        }

        var podman = config["AppPreview:PodmanPath"];
        if (string.IsNullOrWhiteSpace(podman)) return null;
        if (!Path.IsPathFullyQualified(podman) || !File.Exists(podman)) return ConnectionUnavailable;
        var profile = new Profile(projectId, podman, "", "", "", "prism-starter-" + projectId.ToString("N"));
        try
        {
            if (!await IsRootlessConnectionReady(profile, ct)) return ConnectionUnavailable;
            await RemoveStarterResources(ReviewProfile(profile), ct);
            await RemoveStarterResources(profile, ct);
            lock (gate)
            {
                starterOperations.Remove(projectId);
                branchErrors.Remove(projectId);
            }
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsOperationFailure(ex))
        { return Explain(ex, "Could not remove the starter preview. Check Podman and try again."); }
    }

    private static async Task RemoveStarterResources(Profile profile, CancellationToken ct)
    {
        if (await FindPod(profile, ct) is { } pod) await Remove(profile, pod.Id, ct);

        var network = await Run(profile, ["network", "exists", profile.Name], ct);
        if (network.Exit == 0)
        {
            var labels = await Require(profile, ["network", "inspect", "--format", "{{json .Labels}}", profile.Name],
                "Could not verify the starter network.", ct);
            using var metadata = JsonDocument.Parse(labels);
            if (Owns(metadata.RootElement, profile))
                await Require(profile, ["network", "rm", profile.Name], "Could not remove the starter network.", ct);
        }
        else if (network.Exit != 1) throw new PreviewFailure("Could not check the starter network.");

        foreach (var target in new[] { "api", "web" })
        {
            var image = $"localhost/{profile.Name}-{target}:latest";
            var exists = await Run(profile, ["image", "exists", image], ct);
            if (exists.Exit == 1) continue;
            if (exists.Exit != 0) throw new PreviewFailure("Could not check the starter image.");
            var label = await Require(profile, ["image", "inspect", "--format", "{{json .Labels}}", image],
                "Could not verify the starter image.", ct);
            using var metadata = JsonDocument.Parse(label);
            if (Owns(metadata.RootElement, profile))
                await Require(profile, ["image", "rm", image], "Could not remove the starter image.", ct);
        }
    }

    private Profile? StarterProfile(Guid projectId)
    {
        var podman = config["AppPreview:PodmanPath"];
        var dotnet = config["AppPreview:DotNetImage"];
        var node = config["AppPreview:NodeImage"];
        return podman is not null && Path.IsPathFullyQualified(podman) && File.Exists(podman) && IsId(dotnet) && IsId(node)
            ? new(projectId, podman, "", dotnet!, node!, "prism-starter-" + projectId.ToString("N")) : null;
    }

    private static async Task<Profile> ResolveStarterPort(Profile profile, string podId, CancellationToken ct)
    {
        var output = await Require(profile, ["pod", "inspect", "--format", "{{json .InfraConfig.PortBindings}}", podId],
            "Could not find the starter preview's local port.", ct);
        using var binding = JsonDocument.Parse(output);
        var ports = binding.RootElement.GetProperty("8080/tcp");
        if (ports.GetArrayLength() == 1 && ports[0].GetProperty("HostIp").GetString() == "127.0.0.1"
            && int.TryParse(ports[0].GetProperty("HostPort").GetString(), out var port) && port is >= 1024 and <= 65535)
            return profile with { Port = port };
        throw new PreviewFailure("The starter preview must use a dedicated loopback port.");
    }

    private static Status StarterUnavailable() => new("Unavailable",
        "The workstation needs a rootless Podman profile and the offline .NET and Node images to run this starter.", Source: StarterSource);
}
