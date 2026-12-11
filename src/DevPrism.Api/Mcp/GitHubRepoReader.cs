// Spec: 06_CONNECTORS_AND_SYNC and 12_SECURITY_AND_OPERATIONS. Read-only Git transport for GitHub snapshots.
namespace DevPrism.Api.Mcp;

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DevPrism.Api.Projects;

/// <summary>Reads bounded text from a disposable bare snapshot, without checking out or running repository files.</summary>
internal sealed partial class GitHubRepoReader(IConfiguration config)
{
    private const int MaxFileBytes = 48_000;
    private const int MaxExcerpt = 1600;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly SemaphoreSlim slot = new(1, 1);

    internal Task<Observation> Check(string repository, CancellationToken ct) => Observe(repository, null, null, null, ct);

    internal Task<Observation> Read(string repository, string commit, string topic, CancellationToken ct) =>
        Observe(repository, commit, topic, null, ct);

    internal Task<Observation> ReadPinnedFiles(string repository, string expectedCommit, string[] paths, CancellationToken ct) =>
        Observe(repository, expectedCommit, null, paths, ct);

    private const string MainRef = "refs/heads/main";

    /// <summary>Verifies the current main snapshot for a feature approval, independently of the remote default branch.</summary>
    internal Task<Observation> CheckMain(string repository, CancellationToken ct) => Observe(repository, null, null, null, ct, MainRef);

    /// <summary>Reads context from the latest main without using a cached browser commit.</summary>
    internal Task<Observation> ReadMain(string repository, string topic, CancellationToken ct) => Observe(repository, null, topic, null, ct, MainRef);

    /// <summary>Reads the exact main snapshot approved for implementation, and refuses a moved base.</summary>
    internal Task<Observation> ReadPinnedMainFiles(string repository, string expectedCommit, string[] paths, CancellationToken ct) =>
        Observe(repository, expectedCommit, null, paths, ct, MainRef);

    /// <summary>Reads a fixed set of preview inputs from one verified snapshot of the current main ref.</summary>
    internal Task<Observation> ReadMainFiles(string repository, string[] paths, CancellationToken ct) =>
        Observe(repository, null, null, paths, ct, MainRef);

    /// <summary>Verifies the advertised ref, fetches bounded blobs, and rejects a branch change during the read.</summary>
    private async Task<Observation> Observe(string repository, string? expected, string? topic, string[]? paths, CancellationToken ct, string reference = "HEAD")
    {
        if (GitHubRepoRef.Parse(repository) is not { } target) return new("RepositoryRequired");
        var git = GitPath();
        if (git is null) return new("GitRequired");
        if (!slot.Wait(0, ct)) return new("Busy");
        var directory = Path.Combine(Path.GetTempPath(), "devprism-git-" + Guid.NewGuid().ToString("N"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var cancel = deadline.Token;
        var remote = $"https://github.com/{target}.git";
        try
        {
            Directory.CreateDirectory(directory);
            var advertised = await Run(git, directory, ["ls-remote", remote, reference], 4096, cancel);
            if (advertised.Exit != 0) return new(Failure(advertised));
            if (advertised.Output.Length == 0) return new(reference == MainRef ? "MainMissing" : "EmptyRepository");
            var commit = advertised.Output.Split('\t')[0];
            if (!ValidCommit(commit)) return new("UnverifiedResponse");
            if (expected is not null && !expected.Equals(commit, StringComparison.OrdinalIgnoreCase)) return new("Changed");

            var init = await Run(git, directory, ["init", "--bare", "--quiet", "--template="], 4096, cancel);
            if (init.Exit != 0) return new("Unavailable");
            var fetch = await Run(git, directory, ["fetch", "--quiet", "--no-auto-maintenance", "--depth=1", "--no-tags",
                "--no-recurse-submodules", $"--filter=blob:limit={MaxFileBytes + 1}", remote, reference], 4096, cancel);
            if (fetch.Exit != 0) return new(Failure(fetch));
            // Do not accept an unfiltered fetch when a server declines partial clone filtering.
            if (fetch.Error.Contains("filtering not recognized", StringComparison.OrdinalIgnoreCase)) return new("FilterUnavailable");
            var actual = await Run(git, directory, ["rev-parse", "--verify", "FETCH_HEAD^{commit}"], 128, cancel);
            if (actual.Exit != 0 || actual.Output.Trim() != commit) return new("Changed");

            var tree = await Run(git, directory, ["ls-tree", "-rlz", commit], 1_000_000, cancel);
            if (tree.Limited) return new("IncompleteTree", commit);
            if (tree.Exit != 0) return new("UnverifiedResponse");
            var files = tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(ParseEntry).OfType<Entry>().ToArray();
            Entry[] selected;
            if (paths is not null)
            {
                selected = paths.Select(path => files.FirstOrDefault(file => file.Path == path && file.Mode == "100644")).OfType<Entry>().ToArray();
                if (selected.Length != paths.Length) return new("FileUnavailable");
            }
            else
            {
                var candidates = files.Where(file => file.Size <= 24_000 && IsSource(file.Path)).ToArray();
                if (candidates.Length == 0) return new("NoReadableFiles", commit);
                if (topic is null) return new("Ready", commit);
                var terms = Words().Matches(topic).Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
                selected = candidates.OrderByDescending(file => Score(file.Path, terms)).ThenBy(file => file.Path, StringComparer.Ordinal).Take(3).ToArray();
            }

            var excerpts = new List<Excerpt>();
            foreach (var file in selected)
            {
                var blob = await Run(git, directory, ["cat-file", "blob", file.Sha], MaxFileBytes, cancel);
                if (blob.Exit != 0 || blob.Limited || blob.Output.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')))
                {
                    if (paths is not null) return new("FileUnavailable");
                    continue;
                }
                excerpts.Add(new(file.Path, paths is not null ? blob.Output : blob.Output[..Math.Min(MaxExcerpt, blob.Output.Length)]));
            }
            return excerpts.Count > 0 ? new("Ready", commit, excerpts.ToArray()) : new("NoReadableFiles", commit);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("TimedOut"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or DecoderFallbackException)
        { return new("Unavailable"); }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            slot.Release();
        }
    }

    private string? GitPath()
    {
        var configured = config["GitHubRead:GitPath"];
        if (!string.IsNullOrWhiteSpace(configured)) return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured : null;
        var file = OperatingSystem.IsWindows() ? "git.exe" : "git";
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(path => Path.Combine(path, file)).FirstOrDefault(File.Exists);
    }

    /// <summary>Runs only fixed Git operations. Credentials, when enabled, are supplied by the local Git helper.</summary>
    private async Task<Command> Run(string git, string directory, string[] args, int limit, CancellationToken ct)
    {
        var helper = config["GitHubRead:CredentialHelper"] switch { "manager" => "manager", "store" => "store", _ => "" };
        var start = new ProcessStartInfo(git)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Utf8, StandardErrorEncoding = Encoding.UTF8,
        };
        var inherited = new[] { "PATH", "SystemRoot", "WINDIR", "HOME", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP", "XDG_CONFIG_HOME", "XDG_RUNTIME_DIR", "DBUS_SESSION_BUS_ADDRESS" };
        start.Environment.Clear();
        foreach (var key in inherited)
            if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "never";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.Environment["LC_ALL"] = "C";
        foreach (var arg in (string[])["-c", "protocol.allow=never", "-c", "protocol.https.allow=always", "-c", "http.followRedirects=false",
            "-c", "credential.interactive=never", "-c", "credential.helper=" + helper, .. args]) start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Git could not start.");
        process.StandardInput.Close();
        var output = Drain(process.StandardOutput, limit, ct);
        var errors = Drain(process.StandardError, 4096, ct);
        try
        {
            await process.WaitForExitAsync(ct);
            var stdout = await output;
            return new(process.ExitCode, stdout.Text, (await errors).Text, stdout.Limited);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }
        }
    }

    private static async Task<(string Text, bool Limited)> Drain(StreamReader reader, int limit, CancellationToken ct)
    {
        var buffer = new char[4096];
        var text = new StringBuilder();
        var limited = false;
        int length;
        while ((length = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            var append = Math.Min(length, limit - text.Length);
            text.Append(buffer, 0, append);
            limited |= append < length;
        }
        return (text.ToString(), limited);
    }

    private static string Failure(Command command) => command.Error.Contains("429", StringComparison.Ordinal) ? "RateLimited"
        : command.Error.Contains("could not read Username", StringComparison.OrdinalIgnoreCase)
          || command.Error.Contains("repository not found", StringComparison.OrdinalIgnoreCase)
          || command.Error.Contains("authentication failed", StringComparison.OrdinalIgnoreCase)
          || command.Error.Contains("403", StringComparison.Ordinal) ? "AccessRequired" : "Unavailable";

    private static Entry? ParseEntry(string line)
    {
        var tab = line.IndexOf('\t');
        if (tab < 0) return null;
        var path = line[(tab + 1)..];
        var parts = line[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length > 240 || !SafePath().IsMatch(path) || path.Split('/').Any(part => part.Length == 0 || part.StartsWith('.'))
            || parts is not ["100644" or "100755", "blob", var sha, var size] || !ValidCommit(sha)
            || !int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is <= 0 or > MaxFileBytes) return null;
        return new(path, sha, count, parts[0]);
    }

    private static bool IsSource(string path) => !path.Split('/').Any(part => part.Equals("vendor", StringComparison.OrdinalIgnoreCase)
        || part.Equals("node_modules", StringComparison.OrdinalIgnoreCase) || part.Equals("secrets", StringComparison.OrdinalIgnoreCase))
        && (Path.GetFileName(path).Equals("README", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).Equals("README.md", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(path).ToLowerInvariant() is ".cs" or ".ts" or ".tsx" or ".js" or ".jsx" or ".mjs" or ".cjs" or ".py" or ".java" or ".go");

    private static int Score(string path, string[] terms) => terms.Count(term => path.Contains(term, StringComparison.OrdinalIgnoreCase)) * 10
        + (path.StartsWith("README", StringComparison.OrdinalIgnoreCase) ? 2 : 0);

    internal static bool ValidCommit(string? value) => value is not null && Sha().IsMatch(value);

    [GeneratedRegex(@"\A[0-9a-f]{40}\z", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Sha();
    [GeneratedRegex(@"\A[A-Za-z0-9_./ -]+\z", RegexOptions.NonBacktracking)]
    private static partial Regex SafePath();
    [GeneratedRegex(@"[\p{L}\p{Nd}]{4,32}", RegexOptions.NonBacktracking)]
    private static partial Regex Words();

    private sealed record Command(int Exit, string Output, string Error, bool Limited);
    private sealed record Entry(string Path, string Sha, int Size, string Mode);
    internal sealed record Excerpt(string Path, string Text);
    internal sealed record Observation(string Status, string? Commit = null, Excerpt[]? Excerpts = null);
}
