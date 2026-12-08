// Spec: 10_AGENT_ORCHESTRATION and 12_SECURITY_AND_OPERATIONS. Commit-bound demo repository snapshots and offline checks.
namespace DevPrism.Api.Ai;

using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using static RatingCodingPilot;

/// <summary>Supports a dedicated local repository with a declarative numeric module test profile.</summary>
internal sealed partial class LocalRepoCoding(IConfiguration config)
{
    private const string Image = "docker.io/library/node@sha256:799beaca4211c16c8f7f2694f74cb730473e3eb1828521ffbd3cc618d3db7b22";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Only the test harness is executable. The candidate files are written to a disposable tmpfs, then read back for testing.
    private const string Harness = """
        const fs = require('node:fs');
        const vm = require('node:vm');
        const data = INPUT_JSON;
        let passed = 0;
        let total = 0;
        for (const file of data) {
          const path = '/work/' + file.path;
          fs.mkdirSync(require('node:path').dirname(path), {recursive:true});
          fs.writeFileSync(path, file.original);
          if (file.replacement !== null) fs.writeFileSync(path, file.replacement);
          const fn = file.export;
          const source = fs.readFileSync(path, 'utf8').replace(/^export\s+function\s+/, 'function ');
          const context = vm.createContext(Object.create(null), {codeGeneration:{strings:false,wasm:false}});
          let compiled = true;
          try { new vm.Script(source).runInContext(context, {timeout:200}); } catch { compiled = false; }
          for (const check of file.cases) {
            total++;
            try {
              if (compiled && new vm.Script(`${fn}(${check.input})`).runInContext(context, {timeout:100}) === check.expected) passed++;
            } catch {}
          }
        }
        process.stdout.write(`${passed}/${total} repo checks passed\n`);
        if (passed !== total) process.exitCode = 1;
        """;

    /// <summary>Matches a saved alias to an administrator-configured project and absolute fixture directory.</summary>
    internal bool IsConfigured(Guid projectId, string? alias) => alias is not null && alias.StartsWith("local:", StringComparison.Ordinal)
        && alias == config["RepositoryRun:Alias"] && Guid.TryParse(config["RepositoryRun:ProjectId"], out var target) && target == projectId
        && config["RepositoryRun:Path"] is { } dir && Path.IsPathFullyQualified(dir);

    /// <summary>Reads the profile and exact source blobs from a pinned commit without checking out repository code.</summary>
    internal async Task<Snapshot?> Load(Guid projectId, string alias, CancellationToken ct)
    {
        if (!IsConfigured(projectId, alias) || config["RepositoryRun:GitPath"] is not { } executable
            || !Path.IsPathFullyQualified(executable) || !File.Exists(executable)) return null;
        var git = Path.Combine(config["RepositoryRun:Path"]!, ".git");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        Task<CommandResult> Read(params string[] args) => Run(executable, ["--git-dir", git, .. args], null, deadline.Token, 8001);
        try
        {
            var head = await Read("rev-parse", "--verify", "refs/heads/main^{commit}");
            if (head.Exit != 0 || !GitHubRepoReader.ValidCommit(head.Output)) return null;
            var manifest = await Read("cat-file", "blob", $"{head.Output}:prism-pilot.json");
            if (manifest.Exit != 0 || manifest.Output.Length > 8000) return null;
            var specs = JsonSerializer.Deserialize<ModuleSpec[]>(manifest.Output, Json);
            if (specs is not { Length: >= 1 and <= 4 } || specs.Any(spec => spec is null || !ValidSpec(spec))
                || specs.Select(spec => spec.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != specs.Length) return null;
            var modules = new List<Module>();
            foreach (var spec in specs)
            {
                var mode = await Read("ls-tree", head.Output, "--", spec.Path);
                if (mode.Exit != 0 || !mode.Output.StartsWith("100644 blob ", StringComparison.Ordinal)) return null;
                var source = await Read("cat-file", "blob", $"{head.Output}:{spec.Path}");
                if (source.Exit != 0 || !ValidSource(source.Output, spec.Export)) return null;
                modules.Add(new(spec, source.Output.ReplaceLineEndings("\n") + "\n"));
            }
            return new(alias, head.Output, modules.ToArray());
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (IOException or Win32Exception or InvalidOperationException or OperationCanceledException or JsonException)) { return null; }
    }

    /// <summary>Checks edits against the selected paths and executes independent baseline-commit test vectors.</summary>
    internal async Task<RepoResult> Verify(Snapshot snapshot, Edit[] edits, CancellationToken ct)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var edit in edits)
        {
            var target = snapshot.Modules.FirstOrDefault(module => module.Spec.Path == edit?.Path);
            if (target is null || edit?.Expression is not { Length: > 0 and <= 380 } expression)
                return new("UnsupportedEdit", snapshot.Commit, null, "The model proposed a path outside the profile or omitted its expression.", []);
            var source = $"export function {target.Spec.Export}(value) {{\n  return {expression.Trim()};\n}}\n";
            if (!ValidSource(source, target.Spec.Export) || !entries.TryAdd(target.Spec.Path, source))
                return new("UnsupportedEdit", snapshot.Commit, null, $"The model proposed an unsupported expression or repeated the path {target.Spec.Path}.", []);
        }
        var changed = snapshot.Modules.Where(file => entries.TryGetValue(file.Spec.Path, out var replacement) && replacement != file.Source).ToArray();
        if (changed.Length == 0) return new("NoChange", snapshot.Commit, null, "The model did not change a module.", []);
        var diff = string.Concat(changed.Select(file => Diff(file.Spec.Path, file.Source, entries[file.Spec.Path])));
        var paths = changed.Select(file => file.Spec.Path).ToArray();
        var container = "prism-repo-" + Guid.NewGuid().ToString("N");
        if (config["RepositoryRun:PodmanPath"] is not { } podman || !Path.IsPathFullyQualified(podman) || !File.Exists(podman))
            return new("RunnerUnavailable", snapshot.Commit, diff, "Configure the local Podman executable.", paths);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var rootless = await Invoke(podman, ["info", "--format", "{{.Host.Security.Rootless}}"], null, deadline.Token);
            if (rootless is not { Exit: 0, Output: "true" }) return new("RunnerUnavailable", snapshot.Commit, diff, "Rootless Podman is unavailable.", paths);
            var data = JsonSerializer.Serialize(snapshot.Modules.Select(file => new { file.Spec.Path, file.Spec.Export, file.Spec.Cases,
                Original = file.Source, Replacement = entries.GetValueOrDefault(file.Spec.Path) }), Json);
            var test = await Invoke(podman, ["run", "--name", container, "--rm", "--pull=never", "--network=none", "--read-only", "--http-proxy=false",
                "--image-volume=ignore", "--cap-drop=all", "--security-opt=no-new-privileges", "--user=1000:1000", "--ipc=private",
                "--pids-limit=32", "--memory=128m", "--cpus=0.5", "--timeout=10", "--tmpfs=/work:rw,noexec,nosuid,nodev,size=1m,mode=1777",
                "--entrypoint=node", "-i", Image, "--max-old-space-size=32", "-"], Harness.Replace("INPUT_JSON", data, StringComparison.Ordinal), deadline.Token);
            var total = snapshot.Modules.Sum(file => file.Spec.Cases.Length);
            if (test.Exit == 0 && test.Output == $"{total}/{total} repo checks passed") return new("Passed", snapshot.Commit, diff, test.Output, paths);
            if (test.Exit == 1 && TestOutput().IsMatch(test.Output)) return new("TestsFailed", snapshot.Commit, diff, test.Output, paths);
            return new("RunnerUnavailable", snapshot.Commit, diff, "Podman did not complete the independent checks.", paths);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("TimedOut", snapshot.Commit, diff, "The verification timed out.", paths); }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException) { return new("RunnerUnavailable", snapshot.Commit, diff, "Could not communicate with Podman.", paths); }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await Invoke(podman, ["rm", "--force", "--ignore", container], null, cleanup.Token); }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or OperationCanceledException) { }
        }
    }

    private static bool ValidSpec(ModuleSpec spec) => spec.Path is { Length: <= 96 } && ModulePath().IsMatch(spec.Path)
        && spec.Export is { Length: <= 40 } && ExportName().IsMatch(spec.Export) && spec.Cases is { Length: >= 1 and <= 12 }
        && spec.Cases.All(test => test is not null && double.IsFinite(test.Input) && double.IsFinite(test.Expected));

    private static bool ValidSource(string source, string export) => source.Length <= 500
        && source.TrimStart().StartsWith($"export function {export}(value)", StringComparison.Ordinal)
        && Expression().IsMatch(source.TrimStart());

    private static string Diff(string path, string original, string replacement)
    {
        var before = original.TrimEnd('\n').Split('\n');
        var after = replacement.TrimEnd('\n').Split('\n');
        return $"--- a/{path}\n+++ b/{path}\n@@ -1,{before.Length} +1,{after.Length} @@\n"
            + string.Join('\n', before.Select(line => "-" + line).Concat(after.Select(line => "+" + line))) + "\n";
    }

    [GeneratedRegex(@"\Asrc/(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.mjs\z", RegexOptions.NonBacktracking)]
    private static partial Regex ModulePath();
    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ExportName();
    [GeneratedRegex(@"\Aexport function [A-Za-z_][A-Za-z0-9_]*\(value\)\s*\{\s*return\s+(?:\s|[0-9]+(?:\.[0-9]+)?|\.[0-9]+|value|Math\.(?:min|max|round|ceil|floor)\(|[(),+*/-])+;\s*\}\s*\z", RegexOptions.NonBacktracking)]
    private static partial Regex Expression();
    [GeneratedRegex(@"\A[0-9]+/[0-9]+ repo checks passed\z", RegexOptions.NonBacktracking)]
    private static partial Regex TestOutput();

    internal sealed record Case(double Input, double Expected);
    internal sealed record ModuleSpec(string Path, string Export, Case[] Cases);
    internal sealed record Module(ModuleSpec Spec, string Source);
    internal sealed record Snapshot(string Repository, string Commit, Module[] Modules);
    internal sealed record Edit(string Path, string Expression);
    internal sealed record RepoResult(string Status, string BaseCommit, string? Diff, string Check, string[] ChangedFiles);
}
