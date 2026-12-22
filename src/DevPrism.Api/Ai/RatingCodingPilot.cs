// Spec: 10_AGENT_ORCHESTRATION and 12_SECURITY_AND_OPERATIONS. Rootless, offline one-file coding pilot.
namespace DevPrism.Api.Ai;

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;

/// <summary>Runs one server-owned rating check against the proposed replacement in a disposable container.</summary>
internal sealed partial class RatingCodingPilot(IConfiguration config)
{
    internal const string Baseline = "export function normalizeRating(value) {\n  return Math.round(value);\n}\n";
    private const string Image = "docker.io/library/node@sha256:799beaca4211c16c8f7f2694f74cb730473e3eb1828521ffbd3cc618d3db7b22";
    private const string PodmanConnection = "podman-machine-default";
    private const string CheckScript = """
        const vm = require('node:vm');
        const assert = require('node:assert/strict');
        const source = SOURCE_LITERAL;
        const context = vm.createContext(Object.create(null), { codeGeneration: { strings: false, wasm: false } });
        try {
          if (!/^export function normalizeRating\s*\(/m.test(source)) throw new Error('Missing export');
          const program = source.replace(/^export function normalizeRating\s*\(/m, 'function normalizeRating(');
          new vm.Script(program).runInContext(context, { timeout: 500 });
          for (const [input, expected] of [[2.5, 2.5], [3.24, 3], [3.26, 3.5], [0, 1], [6, 5]]) {
            const result = new vm.Script(`normalizeRating(${input})`).runInContext(context, { timeout: 100 });
            assert.strictEqual(result, expected);
          }
          process.stdout.write('5/5 rating checks passed\n');
        } catch { process.exitCode = 1; }
        """;

    internal string? Commit => GitHubRepoReader.ValidCommit(config["CodingPilot:BaseCommit"]) ? config["CodingPilot:BaseCommit"] : null;
    internal SemaphoreSlim Slot { get; } = new(1, 1);
    // Only the most recent successful artifact can be published to a local branch; restart requires rerunning the pilot.
    internal PassedEdit? Latest { get; set; }

    /// <summary>Commits the exact tested file to a new local ref without checking it out or touching main.</summary>
    internal async Task<BranchResult?> CreateBranch(Guid version, string source, CancellationToken ct)
    {
        if (Commit is not { } basis || !await BaselineMatches(ct)) return null;
        var dir = config["CodingPilot:FixturePath"]!;
        var executable = config["CodingPilot:GitPath"]!;
        var prefix = new[] { "--git-dir", Path.Combine(dir, ".git"), "-c", "user.name=Prism Demo", "-c", "user.email=prism-demo@example.test", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null" };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        Task<CommandResult> Git(string[] args, string? input = null) => Run(executable, [.. prefix, .. args], input, deadline.Token);
        var path = "refs/heads/prism/rating-" + version.ToString("N")[..12];
        try
        {
            var blob = await Git(["hash-object", "-w", "--stdin"], source);
            if (blob.Exit != 0 || !GitHubRepoReader.ValidCommit(blob.Output)) return null;
            // Require the dedicated one-file fixture before constructing its replacement tree.
            var files = await Git(["ls-tree", "--name-only", basis]);
            if (files is not { Exit: 0, Output: "rating.mjs" }) return null;
            var tree = await Git(["mktree"], $"100644 blob {blob.Output}\trating.mjs\n");
            if (tree.Exit != 0 || !GitHubRepoReader.ValidCommit(tree.Output)) return null;
            var existing = await Git(["rev-parse", "--verify", path]);
            if (existing.Exit == 0 && GitHubRepoReader.ValidCommit(existing.Output))
            {
                var revision = await Git(["show", "-s", "--format=%P %T", existing.Output]);
                return revision.Exit == 0 && revision.Output == $"{basis} {tree.Output}" ? new(path["refs/heads/".Length..], existing.Output) : null;
            }
            var commit = await Git(["commit-tree", tree.Output, "-p", basis, "-m", "Apply tested Prism rating pilot"]);
            if (commit.Exit != 0 || !GitHubRepoReader.ValidCommit(commit.Output)) return null;
            var update = await Git(["update-ref", path, commit.Output, new string('0', 40)]);
            return update.Exit == 0 ? new(path["refs/heads/".Length..], commit.Output) : null;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (IOException or Win32Exception or InvalidOperationException or OperationCanceledException))
        { return null; }
    }

    /// <summary>Reads the exact file from a trusted local fixture Git object, not a working tree or remote repo.</summary>
    internal async Task<bool> BaselineMatches(CancellationToken ct)
    {
        var dir = config["CodingPilot:FixturePath"];
        var git = config["CodingPilot:GitPath"];
        if (Commit is not { } commit || string.IsNullOrEmpty(dir) || !Path.IsPathFullyQualified(dir)
            || string.IsNullOrEmpty(git) || !Path.IsPathFullyQualified(git) || !File.Exists(git)) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var result = await Run(git, ["--git-dir", Path.Combine(dir, ".git"), "cat-file", "blob", $"{commit}:rating.mjs"], null, deadline.Token);
            return result.Exit == 0 && result.Output.ReplaceLineEndings("\n") == Baseline.TrimEnd('\n');
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (IOException or Win32Exception or InvalidOperationException or OperationCanceledException))
        { return false; }
    }

    /// <summary>Independently executes a fixed test, with no checkout, network, host mounts or provider secrets.</summary>
    internal async Task<Result> Verify(string source, CancellationToken ct)
    {
        var commit = Commit ?? throw new InvalidOperationException("Pilot not configured.");
        var diff = FullFileDiff(source);
        if (source == Baseline) return new("NoChange", commit, null, "The model returned the original module.");
        // The local WSL VM may ignore rootless cgroup limits. Accept only a finite arithmetic expression,
        // without imports, allocation, arbitrary property access, loops, or writable variables.
        if (source.Length > 500 || !RatingExpression().IsMatch(source)) return new("UnsupportedEdit", commit, null, "The proposed module is outside the pilot's arithmetic-only contract.");
        var container = "prism-rating-" + Guid.NewGuid().ToString("N");
        var executable = config["CodingPilot:PodmanPath"];
        if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            return new("RunnerUnavailable", commit, diff, "Configure the local Podman executable.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var rootless = await Invoke(executable, ["info", "--format", "{{.Host.Security.Rootless}}"], null, deadline.Token);
            if (rootless is not { Exit: 0, Output: "true" }) return new("RunnerUnavailable", commit, diff, "The rootless Podman connection is unavailable.");
            var test = await Invoke(executable, ["run", "--name", container, "--rm", "--pull=never", "--network=none", "--read-only",
                "--http-proxy=false", "--image-volume=ignore", "--cap-drop=all", "--security-opt=no-new-privileges",
                "--user=1000:1000", "--ipc=private", "--pids-limit=32", "--memory=128m", "--cpus=0.5", "--timeout=10",
                "--entrypoint=node", "-i", Image, "--max-old-space-size=32", "-"], CheckScript.Replace("SOURCE_LITERAL", JsonSerializer.Serialize(source), StringComparison.Ordinal), deadline.Token);
            return test switch
            {
                { Exit: 0, Output: "5/5 rating checks passed" } => new("Passed", commit, diff, test.Output),
                { Exit: 1 } => new("TestsFailed", commit, diff, "The replacement did not pass the five rating checks."),
                _ => new("RunnerUnavailable", commit, diff, "Podman did not complete the independent check."),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("TimedOut", commit, diff, "The verification timed out."); }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
        { return new("RunnerUnavailable", commit, diff, "Could not start or communicate with Podman."); }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await Invoke(executable, ["rm", "--force", "--ignore", container], null, cleanup.Token); }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or OperationCanceledException) { }
        }
    }

    /// <summary>Runs fixed Podman arguments and captures only bounded stdout; errors never expose container text.</summary>
    internal static async Task<CommandResult> Invoke(string executable, string[] args, string? input, CancellationToken ct)
        => await Run(executable, ["--connection", PodmanConnection, .. args], input, ct);

    internal static async Task<CommandResult> Run(string executable, string[] args, string? input, CancellationToken ct, int outputLimit = 512,
        bool utf8 = false, bool nonInteractiveGit = false, bool preserveOutput = false, bool managedGit = false,
        (string Remote, string Token)? gitAuthorization = null)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("Mcp__", StringComparison.OrdinalIgnoreCase) || key.Contains("API_KEY", StringComparison.OrdinalIgnoreCase)
            || key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
        if (utf8)
        {
            start.StandardInputEncoding = new System.Text.UTF8Encoding(false, true);
            start.StandardOutputEncoding = System.Text.Encoding.UTF8;
            start.StandardErrorEncoding = System.Text.Encoding.UTF8;
        }
        if (nonInteractiveGit)
        {
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["GCM_INTERACTIVE"] = "never";
        }
        if (managedGit)
        {
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
            start.Environment["GIT_NO_LAZY_FETCH"] = "1";
            foreach (var arg in (string[])["-c", "credential.helper=", "-c", "protocol.allow=never", "-c", "http.followRedirects=false",
                "-c", "core.hooksPath=/dev/null", "-c", gitAuthorization is null ? "protocol.https.allow=never" : "protocol.https.allow=always"])
                start.ArgumentList.Add(arg);
            if (gitAuthorization is { } auth)
            {
                start.Environment["GIT_CONFIG_COUNT"] = "2";
                start.Environment["GIT_CONFIG_KEY_0"] = "http.extraHeader";
                start.Environment["GIT_CONFIG_VALUE_0"] = "";
                start.Environment["GIT_CONFIG_KEY_1"] = $"http.{auth.Remote}.extraHeader";
                start.Environment["GIT_CONFIG_VALUE_1"] = "Authorization: Basic " + Convert.ToBase64String(
                    System.Text.Encoding.UTF8.GetBytes("x-access-token:" + auth.Token));
            }
        }
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Podman could not start.");
        var stdout = Drain(process.StandardOutput, outputLimit, ct);
        var stderr = Drain(process.StandardError, 512, ct);
        try
        {
            if (input is not null)
            {
                try { await process.StandardInput.WriteAsync(input.AsMemory(), ct); await process.StandardInput.DisposeAsync(); }
                catch (IOException) when (!ct.IsCancellationRequested)
                {
                    // A failed container launch can close stdin before consuming the workspace. Keep its exit/status.
                    await process.WaitForExitAsync(ct);
                    if (process.ExitCode == 0) throw;
                }
            }
            else process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
            await stderr;
            var output = await stdout;
            return new(process.ExitCode, preserveOutput ? output : output.Trim());
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    private static async Task<string> Drain(StreamReader reader, int limit, CancellationToken ct)
    {
        var buffer = new char[256];
        var text = new System.Text.StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
            text.Append(buffer, 0, Math.Min(count, limit - text.Length));
        return text.ToString();
    }

    private static string FullFileDiff(string source)
    {
        var before = Baseline.TrimEnd('\n').Split('\n');
        var after = source.TrimEnd('\n').Split('\n');
        return $"--- a/rating.mjs\n+++ b/rating.mjs\n@@ -1,{before.Length} +1,{after.Length} @@\n"
            + string.Join('\n', before.Select(line => "-" + line).Concat(after.Select(line => "+" + line))) + "\n";
    }

    [GeneratedRegex(@"\Aexport\s+function\s+normalizeRating\(value\)\s*\{\s*return\s+(?:\s|[0-9]+(?:\.[0-9]+)?|value|Math\.(?:min|max|round|ceil|floor)\(|[(),+*/-])+;\s*\}\s*\z", RegexOptions.NonBacktracking)]
    private static partial Regex RatingExpression();

    internal sealed record CommandResult(int Exit, string Output);
    internal sealed record Result(string Status, string BaseCommit, string? Diff, string Check, Guid? RunId = null);
    internal sealed record PassedEdit(Guid Id, Guid ProjectId, Guid SessionId, Guid Version, string Source);
    internal sealed record BranchResult(string Branch, string Commit);
}
