// Spec: 10_AGENT_ORCHESTRATION and 12_SECURITY_AND_OPERATIONS. Offline Node test runs on an approved GitHub snapshot.
namespace DevPrism.Api.Ai;

using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using static RatingCodingPilot;

/// <summary>Stages only operator-approved files and runs the committed Node test entry point without installing dependencies.</summary>
internal sealed partial class GitHubRepositoryRun(IConfiguration config, GitHubRepoReader reader)
{
    private const string Image = "docker.io/library/node@sha256:799beaca4211c16c8f7f2694f74cb730473e3eb1828521ffbd3cc618d3db7b22";
    private const string Stage = """
        const fs = require('node:fs');
        const path = require('node:path');
        const files = JSON.parse(fs.readFileSync(0, 'utf8'));
        for (const file of files) {
          const dest = '/work/' + file.path;
          fs.mkdirSync(path.dirname(dest), {recursive:true});
          fs.writeFileSync(dest, file.text, {flag:'wx'});
        }
        """;
    // WSL cgroup v1 may ignore rootless resource flags, so use kernel rlimits and a sized tmpfs instead.
    private const string TestCommand = "ulimit -v 4194304 && ulimit -t 8 && node -e \"$1\" && cd /work && exec node --permission --allow-fs-read=/work --max-old-space-size=64 --test-isolation=none --test-reporter=tap --test \"./$2\"";

    /// <summary>Matches only the configured project, public remote and reviewed commit.</summary>
    internal bool IsConfigured(Guid projectId, string repo, string? commit = null) =>
        Guid.TryParse(config["GitHubRun:ProjectId"], out var allowedProject) && projectId == allowedProject
        && string.Equals(repo, GitHubRepoRef.Parse(config["GitHubRun:Repository"]), StringComparison.OrdinalIgnoreCase)
        && GitHubRepoReader.ValidCommit(config["GitHubRun:Commit"])
        && (commit is null || string.Equals(commit, config["GitHubRun:Commit"], StringComparison.OrdinalIgnoreCase));

    /// <summary>Loads the editable module, test, and module metadata from the same Git tree.</summary>
    internal async Task<Snapshot?> Load(Guid projectId, string repo, string commit, CancellationToken ct)
    {
        if (!IsConfigured(projectId, repo, commit) || config["GitHubRun:Source"] is not { } source
            || config["GitHubRun:Test"] is not { } test || !ValidPath(source) || !ValidPath(test)
            || source.Equals(test, StringComparison.OrdinalIgnoreCase)) return null;
        var result = await reader.ReadPinnedFiles(repo, commit, [source, test, "package.json"], ct);
        if (result is not { Status: "Ready", Excerpts: { Length: 3 } files }) return null;
        return new(source, test, files);
    }

    /// <summary>Runs the committed suite with only the approved source replaced, and returns counts and a reviewable diff.</summary>
    internal async Task<LocalRepoCoding.RepoResult> Verify(string commit, Snapshot snapshot, string candidate, CancellationToken ct)
    {
        var original = snapshot.Files[0].Text;
        string path = snapshot.SourcePath;
        if (original == candidate) return new("NoChange", commit, null, "The model returned the original source.", []);
        var diff = Diff(path, original, candidate);
        LocalRepoCoding.RepoResult Result(string status, string check) => new(status, commit, diff, check, [path]);
        if (config["GitHubRun:PodmanPath"] is not { } podman || !Path.IsPathFullyQualified(podman) || !File.Exists(podman))
            return Result("RunnerUnavailable", "The rootless Podman executable is not configured.");
        var name = "prism-github-" + Guid.NewGuid().ToString("N");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            if (await Invoke(podman, ["info", "--format", "{{.Host.Security.Rootless}}"], null, deadline.Token) is not { Exit: 0, Output: "true" })
                return Result("RunnerUnavailable", "Rootless Podman is unavailable.");
            var files = snapshot.Files.Select(file => file.Path == path ? file with { Text = candidate } : file);
            var run = await Run(podman, ["--connection", "podman-machine-default", "run", "--name", name, "--rm", "--pull=never", "--network=none",
                "--read-only", "--http-proxy=false", "--image-volume=ignore", "--cap-drop=all", "--security-opt=no-new-privileges",
                "--user=1000:1000", "--ipc=private", "--ulimit=nproc=64:64", "--ulimit=nofile=128:128", "--ulimit=fsize=1048576:1048576",
                "--timeout=15", "--tmpfs=/work:rw,noexec,nosuid,nodev,size=1m,mode=1777", "--entrypoint=sh", "-i", Image,
                "-c", TestCommand, "prism", Stage, snapshot.TestPath], JsonSerializer.Serialize(files, new JsonSerializerOptions(JsonSerializerDefaults.Web)), deadline.Token, 24000);
            var counts = TestCounts().Match(run.Output);
            if (counts.Success && int.TryParse(counts.Groups[1].Value, out var total) && total > 0
                && int.TryParse(counts.Groups[2].Value, out var passed) && int.TryParse(counts.Groups[3].Value, out var failed))
                return Result(run.Exit == 0 && passed == total && failed == 0 ? "Passed" : "TestsFailed",
                    $"{passed}/{total} project tests passed · node --test {snapshot.TestPath}");
            return Result("RunnerUnavailable", "The sandbox did not return a complete Node test summary.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Result("TimedOut", "The offline tests timed out."); }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
        { return Result("RunnerUnavailable", "Could not execute the offline tests."); }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await Invoke(podman, ["rm", "--force", "--ignore", name], null, cleanup.Token); }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or OperationCanceledException) { }
        }
    }

    private static bool ValidPath(string value) => value.Length <= 100 && ModulePath().IsMatch(value);

    /// <summary>Produces a small, exact single-hunk diff around the changed lines.</summary>
    private static string Diff(string path, string original, string candidate)
    {
        var before = original.TrimEnd('\n').Split('\n');
        var after = candidate.TrimEnd('\n').Split('\n');
        var start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        var end = 0;
        while (end < before.Length - start && end < after.Length - start && before[^(end + 1)] == after[^(end + 1)]) end++;
        var contextBefore = Math.Min(start, 3);
        var contextAfter = Math.Min(end, 3);
        var contextStart = start - contextBefore;
        return $"--- a/{path}\n+++ b/{path}\n@@ -{contextStart + 1},{before.Length - start - end + contextBefore + contextAfter} +{contextStart + 1},{after.Length - start - end + contextBefore + contextAfter} @@\n"
            + string.Join('\n', before.Skip(contextStart).Take(contextBefore).Select(line => " " + line)
                .Concat(before.Skip(start).Take(before.Length - start - end).Select(line => "-" + line))
                .Concat(after.Skip(start).Take(after.Length - start - end).Select(line => "+" + line))
                .Concat(before.Skip(before.Length - end).Take(contextAfter).Select(line => " " + line))) + "\n";
    }

    [GeneratedRegex(@"\A(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*\.(?:js|mjs|cjs)\z")]
    private static partial Regex ModulePath();
    [GeneratedRegex(@"(?m)^# tests (\d+)\r?\n# suites \d+\r?\n# pass (\d+)\r?\n# fail (\d+)\r?$")]
    private static partial Regex TestCounts();

    internal sealed record Snapshot(string SourcePath, string TestPath, GitHubRepoReader.Excerpt[] Files);
}
