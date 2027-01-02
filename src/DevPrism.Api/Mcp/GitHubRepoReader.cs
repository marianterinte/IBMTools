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
    internal const int MaxFileBytes = 48_000;
    private const int MaxExcerpt = 1600;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly SemaphoreSlim slot = new(1, 1);

    internal Task<Observation> Check(string repository, CancellationToken ct) => Observe(repository, null, null, null, ct);

    internal Task<Observation> Read(string repository, string commit, string topic, CancellationToken ct) =>
        Observe(repository, commit, topic, null, ct);

    internal Task<Observation> ReadPinnedFiles(string repository, string expectedCommit, string[] paths, CancellationToken ct) =>
        Observe(repository, expectedCommit, null, paths, ct);

    /// <summary>Lists paths or reads one file from the verified head of the selected branch.</summary>
    internal Task<Observation> Browse(string repository, string? branch, string? commit, string? path, CancellationToken ct, string? token = null) =>
        Observe(repository, commit, null, path is null ? null : [path], ct, branch is null ? "HEAD" : $"refs/heads/{branch}", browse: true, token: token);

    private const string MainRef = "refs/heads/main";

    /// <summary>Verifies the current main snapshot for a feature approval, independently of the remote default branch.</summary>
    internal Task<Observation> CheckMain(string repository, CancellationToken ct) => Observe(repository, null, null, null, ct, MainRef);

    /// <summary>Reads context from the latest main without using a cached browser commit.</summary>
    internal Task<Observation> ReadMain(string repository, string topic, CancellationToken ct) => Observe(repository, null, topic, null, ct, MainRef);

    /// <summary>Reads a small, balanced feature-design sample from the configured branch, including schema as code.</summary>
    internal Task<Observation> ReadDesignContext(string repository, string? branch, string topic, string? token, CancellationToken ct) =>
        Observe(repository, null, topic, null, ct, branch is not null && ValidBranch(branch) ? $"refs/heads/{branch}" : "HEAD",
            token: token, designContext: true);

    internal Task<Observation> ReadSuggestionContext(string repository, string? branch, string? focus, string? token, CancellationToken ct) =>
        Observe(repository, null, focus ?? "", null, ct, branch is null ? "HEAD" : $"refs/heads/{branch}", token: token, suggestions: true);

    internal Task<Observation> CheckSuggestionHead(string repository, string? branch, string commit, string? token, CancellationToken ct) =>
        Observe(repository, commit, null, null, ct, branch is null ? "HEAD" : $"refs/heads/{branch}", token: token, headOnly: true);

    /// <summary>Reads the exact main snapshot approved for implementation, and refuses a moved base.</summary>
    internal Task<Observation> ReadPinnedMainFiles(string repository, string expectedCommit, string[] paths, CancellationToken ct) =>
        Observe(repository, expectedCommit, null, paths, ct, MainRef);

    /// <summary>Reads a fixed set of preview inputs from one verified snapshot of the current main ref.</summary>
    internal Task<Observation> ReadMainFiles(string repository, string[] paths, CancellationToken ct) =>
        Observe(repository, null, null, paths, ct, MainRef);

    /// <summary>Reads only the already tested head of a Prism delivery branch; never falls back to main.</summary>
    internal Task<Observation> ReadTestedBranchFiles(string repository, string branch, string head, string[] paths, CancellationToken ct) =>
        Ai.DotNetReactBootstrap.ValidPublishBranch(branch) && ValidCommit(head)
            ? Observe(repository, head, null, paths, ct, $"refs/heads/{branch}") : Task.FromResult(new Observation("TargetUnconfirmed"));

    /// <summary>Reads the fixed preview inputs from the approved local commit, without a checkout, fetch, or credential helper.</summary>
    internal async Task<Observation> ReadLocalBranchFiles(string git, string directory, string repository, string branch, string head, string[] paths, CancellationToken ct)
    {
        if (!Ai.DotNetReactBootstrap.ValidPublishBranch(branch) || !ValidCommit(head)) return new("TargetUnconfirmed");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        try
        {
            Task<Command> Read(string[] arguments, int limit) => Run(git, directory, arguments, limit, token, localOnly: true);
            var origin = await Read(["config", "--local", "--get", "remote.origin.url"], 512);
            var expectedOrigin = $"https://github.com/{repository}";
            if (origin.Exit != 0 || origin.Limited || (!origin.Output.Trim().Equals(expectedOrigin, StringComparison.OrdinalIgnoreCase)
                && !origin.Output.Trim().Equals(expectedOrigin + ".git", StringComparison.OrdinalIgnoreCase))) return new("TargetUnconfirmed");

            var reference = $"refs/heads/{branch}^{{commit}}";
            var tip = await Read(["rev-parse", "--verify", reference], 128);
            if (tip.Exit != 0 || tip.Limited) return new("BranchMissing");
            if (tip.Output.Trim() != head) return new("Changed");

            var tree = await Read(["ls-tree", "-rlz", head, "--", .. paths], 8192);
            if (tree.Exit != 0 || tree.Limited) return new("IncompleteTree");
            var files = tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(row => ParseEntry(row)).OfType<Entry>().ToArray();
            var excerpts = new List<Excerpt>(paths.Length);
            foreach (var path in paths)
            {
                if (files.FirstOrDefault(file => file.Path == path && file.Mode == "100644") is not { } file)
                    return new("FileUnavailable");
                var blob = await Read(["cat-file", "blob", file.Sha], MaxFileBytes);
                if (blob.Exit != 0 || blob.Limited || blob.Output.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')))
                    return new("FileUnavailable");
                excerpts.Add(new(path, blob.Output));
            }
            var current = await Read(["rev-parse", "--verify", reference], 128);
            if (current.Exit != 0 || current.Limited || current.Output.Trim() != head) return new("Changed");
            return new("Ready", head, [.. excerpts]);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("TimedOut"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or DecoderFallbackException)
        { return new("Unavailable"); }
    }

    /// <summary>Samples committed code and first-parent history from one verified GitHub snapshot.</summary>
    internal Task<Observation> Investigate(string repository, string topic, bool useMain, CancellationToken ct) =>
        Observe(repository, null, topic, null, ct, useMain ? MainRef : "HEAD", investigate: true);

    /// <summary>Checks for collisions with the new folder or any of its parent paths against the complete reviewed tree.</summary>
    internal Task<Observation> CheckNewFolder(string repository, string branch, string commit, string path, CancellationToken ct) =>
        Observe(repository, commit, null, null, ct, $"refs/heads/{branch}", newFolder: path);

    /// <summary>Reads named heads and the symbolic default branch from the fixed GitHub repository.</summary>
    internal async Task<BranchList> ListBranches(string repository, CancellationToken ct, string? token = null)
    {
        if (GitHubRepoRef.Parse(repository) is not { } target) return new("RepositoryRequired", null, []);
        if (GitPath() is not { } git) return new("GitRequired", null, []);
        if (!slot.Wait(0, ct)) return new("Busy", null, []);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var directory = Path.Combine(Path.GetTempPath(), "devprism-refs-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var remote = $"https://github.com/{target}.git";
            var result = await Run(git, directory, ["ls-remote", "--symref", remote, "HEAD", "refs/heads/*"], 128_000, deadline.Token,
                authorization: token is null ? null : (remote, token));
            if (result.Exit != 0) return new(Failure(result), null, []);
            var lines = result.Output.Split('\n');
            const string heads = "refs/heads/";
            var symbolic = lines.Select(line => line.TrimEnd('\r').Split('\t')).FirstOrDefault(parts =>
                parts is [var reference, "HEAD"] && reference.StartsWith("ref: " + heads, StringComparison.Ordinal));
            var defaultBranch = symbolic?[0][("ref: " + heads).Length..];
            if (!ValidBranch(defaultBranch)) defaultBranch = null;
            var branches = lines.Select(line => line.TrimEnd('\r').Split('\t')).Where(parts =>
                    parts is [var hash, var reference] && ValidCommit(hash) && reference.StartsWith(heads, StringComparison.Ordinal))
                .Select(parts => parts[1][heads.Length..]).Where(ValidBranch).Distinct(StringComparer.Ordinal)
                .OrderBy(name => name == defaultBranch ? 0 : 1).ThenBy(name => name, StringComparer.Ordinal).ToArray();
            return new(branches.Length == 0 ? "EmptyRepository" : "Ready", defaultBranch, branches.Take(200).ToArray(), result.Limited || branches.Length > 200);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("TimedOut", null, []); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or DecoderFallbackException)
        { return new("Unavailable", null, []); }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            slot.Release();
        }
    }

    /// <summary>Verifies the advertised ref, fetches bounded blobs, and rejects a branch change during the read.</summary>
    private async Task<Observation> Observe(string repository, string? expected, string? topic, string[]? paths, CancellationToken ct,
        string reference = "HEAD", bool investigate = false, bool browse = false, string? newFolder = null, string? token = null,
        bool designContext = false, bool suggestions = false, bool headOnly = false)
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
        (string Remote, string Token)? authorization = token is null ? null : (remote, token);
        try
        {
            Directory.CreateDirectory(directory);
            var advertised = await Run(git, directory, ["ls-remote", remote, reference], 4096, cancel, authorization: authorization);
            if (advertised.Exit != 0) return new(Failure(advertised));
            if (advertised.Limited) return new("UnverifiedResponse");
            // ls-remote patterns can also match a ref's suffix. Use only the exact reviewed ref.
            var exact = advertised.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\t'))
                .Where(fields => fields.Length == 2 && fields[1] == reference).ToArray();
            if (exact.Length == 0) return new(reference == MainRef ? "MainMissing" : reference == "HEAD" ? "EmptyRepository" : "BranchMissing");
            if (exact.Length != 1 || !ValidCommit(exact[0][0])) return new("UnverifiedResponse");
            var commit = exact[0][0];
            if (expected is not null && !expected.Equals(commit, StringComparison.OrdinalIgnoreCase)) return new("Changed");
            if (headOnly) return new("Ready", commit);

            var init = await Run(git, directory, ["init", "--bare", "--quiet", "--template="], 4096, cancel);
            if (init.Exit != 0) return new("Unavailable");
            var fetch = await Run(git, directory, ["fetch", "--quiet", "--no-auto-maintenance", investigate ? "--depth=16" : "--depth=1", "--no-tags",
                "--no-recurse-submodules", $"--filter=blob:limit={MaxFileBytes + 1}", remote, reference], 4096, cancel, authorization: authorization);
            if (fetch.Exit != 0) return new(Failure(fetch));
            // Do not accept an unfiltered fetch when a server declines partial clone filtering.
            if (fetch.Error.Contains("filtering not recognized", StringComparison.OrdinalIgnoreCase)) return new("FilterUnavailable");
            var actual = await Run(git, directory, ["rev-parse", "--verify", "FETCH_HEAD^{commit}"], 128, cancel);
            if (actual.Exit != 0 || actual.Output.Trim() != commit) return new("Changed");

            var tree = await Run(git, directory, ["ls-tree", "-rlz", commit], 1_000_000, cancel);
            if (tree.Limited) return new("IncompleteTree", commit);
            if (tree.Exit != 0) return new("UnverifiedResponse");
            var rows = tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (newFolder is not null)
            {
                var segments = newFolder.Split('/');
                var parents = Enumerable.Range(1, segments.Length - 1).Select(length => string.Join('/', segments.Take(length)) + "/").ToArray();
                foreach (var row in rows)
                {
                    var separator = row.IndexOf('\t');
                    if (separator < 0) return new("IncompleteTree", commit);
                    var existing = row[(separator + 1)..];
                    if (existing.Equals(newFolder, StringComparison.OrdinalIgnoreCase) || existing.StartsWith(newFolder + "/", StringComparison.OrdinalIgnoreCase)
                        || newFolder.StartsWith(existing + "/", StringComparison.OrdinalIgnoreCase)
                        || parents.Any(parent => existing.StartsWith(parent, StringComparison.OrdinalIgnoreCase)
                            && !existing.StartsWith(parent, StringComparison.Ordinal))) return new("FolderExists", commit);
                }
                return new("Ready", commit);
            }
            var files = rows.Select(row => ParseEntry(row, browse)).OfType<Entry>().ToArray();
            if (browse)
            {
                const int maxBrowseFiles = 1500;
                if (paths is null) return new("Ready", commit, Files: files.Take(maxBrowseFiles).Select(file => new RepositoryFile(file.Path, file.Size, CanPreview(file))).ToArray(),
                    Truncated: files.Length > maxBrowseFiles);
                files = files.Take(maxBrowseFiles).Where(CanPreview).ToArray();
            }
            if (investigate) return await InspectSnapshot(git, directory, commit, topic!, files, cancel);
            if (designContext) return await InspectDesignSnapshot(git, directory, commit, topic!, files, cancel);
            if (suggestions) return await InspectSuggestionSnapshot(git, directory, commit, topic!, files, cancel);
            Entry[] selected;
            if (paths is not null)
            {
                selected = paths.Select(path => files.FirstOrDefault(file => file.Path == path && (browse || file.Mode == "100644"))).OfType<Entry>().ToArray();
                if (selected.Length != paths.Length) return new("FileUnavailable", commit);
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
                if (browse && Ai.OpenCodeModelProbe.Sensitive(blob.Output, null)) return new("ContentHidden", commit);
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

    private static bool IsDocumentation(string path) => Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(path).Equals("README", StringComparison.OrdinalIgnoreCase);

    /// <summary>Prefers relevant paths, entry points and recently changed source over a generic README sample.</summary>
    private async Task<Observation> InspectSnapshot(string git, string directory, string commit, string topic, Entry[] files, CancellationToken ct)
    {
        var history = await Run(git, directory, ["log", "--first-parent", "--no-notes", "--no-show-signature", "-n", "12",
            "--format=%H%x09%s", commit], 12_000, ct);
        var commits = history is { Exit: 0, Limited: false } ? history.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(row => row.TrimEnd('\r').Split('\t', 2)).Where(row => row.Length == 2 && ValidCommit(row[0]))
            .Select(row => new RecentCommit(row[0], row[1][..Math.Min(240, row[1].Length)])).ToArray() : null;
        var touched = await Run(git, directory, ["log", "--first-parent", "--diff-merges=first-parent", "--no-notes", "--no-show-signature",
            "--no-renames", "-n", "6", "--format=", "--name-only", "-z", commit, "--"], 96_000, ct);
        var recentPaths = touched.Exit == 0 ? touched.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(path => path.TrimStart('\r', '\n')).ToHashSet(StringComparer.Ordinal) : [];
        var terms = Words().Matches(topic).Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
        var candidates = files.Where(file => IsSource(file.Path) && !IsDocumentation(file.Path)).ToArray();
        var selected = candidates.OrderByDescending(file => Score(file.Path, terms) + (recentPaths.Contains(file.Path) ? 4 : 0)
            + (Path.GetFileNameWithoutExtension(file.Path).ToLowerInvariant() is "program" or "app" or "main" or "index" ? 3 : 0))
            .ThenBy(file => file.Path, StringComparer.Ordinal).Take(10);
        var excerpts = new List<Excerpt>();
        foreach (var file in selected)
        {
            var blob = await Run(git, directory, ["cat-file", "blob", file.Sha], MaxFileBytes, ct);
            if (blob.Exit != 0 || blob.Limited || blob.Output.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t'))) continue;
            excerpts.Add(new(file.Path, SampleCode(blob.Output, terms)));
            if (excerpts.Count == 6) break;
        }
        // A README alone is not implementation evidence.
        return new("Ready", commit, excerpts.ToArray(), commits, candidates.Length);
    }

    /// <summary>Keeps source line numbers and samples relevant code even when it is below the file header.</summary>
    internal static string SampleCode(string source, string[] terms)
    {
        const int limit = 3000;
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        var chosen = new SortedSet<int>(Enumerable.Range(0, Math.Min(8, lines.Length)));
        var anchors = lines.Select((line, number) => (number, score:
            10 * terms.Count(term => line.Contains(term, StringComparison.OrdinalIgnoreCase)) + (EvidenceAnchor().IsMatch(line) ? 1 : 0)))
            .Where(entry => entry.score > 0).OrderByDescending(entry => entry.score).ThenBy(entry => entry.number);
        foreach (var (number, _) in anchors)
        {
            if (chosen.Contains(number)) continue;
            for (var index = Math.Max(0, number - 1); index < Math.Min(lines.Length, number + 5); index++) chosen.Add(index);
            if (chosen.Count >= 36) break;
        }
        if (chosen.Count <= 8)
            for (var index = 8; index < Math.Min(32, lines.Length); index++) chosen.Add(index);
        var excerpt = new StringBuilder();
        foreach (var number in chosen)
        {
            var line = lines[number];
            excerpt.Append(number + 1).Append(": ").AppendLine(line[..Math.Min(180, line.Length)]);
            if (excerpt.Length >= limit) break;
        }
        return excerpt.ToString(0, Math.Min(limit, excerpt.Length));
    }

    [GeneratedRegex(@"\b(?:MapGet|MapPost|MapPut|MapPatch|MapDelete|fetch|onClick|onSubmit|describe|test)\s*[(=]|\bexport\s+(?:default|function|class|const)\b", RegexOptions.NonBacktracking)]
    private static partial Regex EvidenceAnchor();

    private string? GitPath()
    {
        var configured = config["GitHubRead:GitPath"];
        if (!string.IsNullOrWhiteSpace(configured)) return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured : null;
        var file = OperatingSystem.IsWindows() ? "git.exe" : "git";
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(path => Path.Combine(path, file)).FirstOrDefault(File.Exists);
    }

    /// <summary>Runs only fixed Git operations. Credentials, when enabled, are supplied by the local Git helper.</summary>
    private async Task<Command> Run(string git, string directory, string[] args, int limit, CancellationToken ct, bool localOnly = false,
        (string Remote, string Token)? authorization = null)
    {
        var helper = localOnly || authorization is not null ? "" : config["GitHubRead:CredentialHelper"] switch { "manager" => "manager", "store" => "store", _ => "" };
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
        if (authorization is { } access)
        {
            start.Environment["GIT_CONFIG_COUNT"] = "1";
            start.Environment["GIT_CONFIG_KEY_0"] = $"http.{access.Remote}.extraHeader";
            start.Environment["GIT_CONFIG_VALUE_0"] = "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + access.Token));
        }
        foreach (var arg in (string[])["-c", "protocol.allow=never", "-c", localOnly ? "protocol.https.allow=never" : "protocol.https.allow=always", "-c", "http.followRedirects=false",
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

    private static Entry? ParseEntry(string line, bool browse = false)
    {
        var tab = line.IndexOf('\t');
        if (tab < 0) return null;
        var path = line[(tab + 1)..];
        var parts = line[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length > 240 || !SafePath().IsMatch(path) || path.Split('/').Any(part => part.Length == 0
                || part.StartsWith('.') && (!browse || part is not (".gitkeep" or ".gitignore" or ".gitattributes")))
            || parts is not ["100644" or "100755", "blob", var sha, var size] || !ValidCommit(sha)
            || !long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || (!browse && count is <= 0 or > MaxFileBytes)
            || (browse && ExcludedDirectory(path))) return null;
        return new(path, sha, count, parts[0]);
    }

    private static bool ExcludedDirectory(string path) => path.Split('/').Any(part => part.Equals("vendor", StringComparison.OrdinalIgnoreCase)
        || part.Equals("node_modules", StringComparison.OrdinalIgnoreCase) || part.Equals("secrets", StringComparison.OrdinalIgnoreCase));

    private static bool IsSource(string path) => !ExcludedDirectory(path)
        && (Path.GetFileName(path).Equals("README", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).Equals("README.md", StringComparison.OrdinalIgnoreCase)
             || Path.GetExtension(path).ToLowerInvariant() is ".cs" or ".ts" or ".tsx" or ".js" or ".jsx" or ".mjs" or ".cjs" or ".py" or ".java" or ".go");

    private static bool CanPreview(Entry file) => file.Size <= MaxFileBytes && (IsSource(file.Path) || IsDocumentation(file.Path)
        || Path.GetFileName(file.Path) is ".gitkeep" or ".gitignore" or ".gitattributes" or "Dockerfile"
        || Path.GetExtension(file.Path).ToLowerInvariant() is ".css" or ".html" or ".csproj" or ".json" or ".xml" or ".txt" or ".yaml" or ".yml" or ".sql");

    internal static bool ValidBranch(string? name) => name is { Length: > 0 and <= 150 } && BranchName().IsMatch(name)
        && !name.StartsWith("refs/", StringComparison.Ordinal) && !name.Contains("..", StringComparison.Ordinal) && name.Split('/').All(part => part.Length > 0
            && !part.StartsWith('.') && !part.EndsWith('.') && !part.EndsWith(".lock", StringComparison.Ordinal));

    private static int Score(string path, string[] terms) => terms.Count(term => path.Contains(term, StringComparison.OrdinalIgnoreCase)) * 10
        + (path.StartsWith("README", StringComparison.OrdinalIgnoreCase) ? 2 : 0);

    internal static bool ValidCommit(string? value) => value is not null && Sha().IsMatch(value);

    [GeneratedRegex(@"\A[0-9a-f]{40}\z", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Sha();
    [GeneratedRegex(@"\A[A-Za-z0-9_./ -]+\z", RegexOptions.NonBacktracking)]
    private static partial Regex SafePath();
    [GeneratedRegex(@"\A[A-Za-z0-9_-][A-Za-z0-9_./-]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex BranchName();
    [GeneratedRegex(@"[\p{L}\p{Nd}]{4,32}", RegexOptions.NonBacktracking)]
    private static partial Regex Words();

    private sealed record Command(int Exit, string Output, string Error, bool Limited);
    private sealed record Entry(string Path, string Sha, long Size, string Mode);
    internal sealed record Excerpt(string Path, string Text);
    internal sealed record RecentCommit(string Sha, string Subject);
    internal sealed record RepositoryFile(string Path, long Size, bool Previewable);
    internal sealed record BranchList(string Status, string? DefaultBranch, string[] Items, bool Truncated = false);
    internal sealed record Observation(string Status, string? Commit = null, Excerpt[]? Excerpts = null,
        RecentCommit[]? RecentCommits = null, int CandidateFiles = 0, RepositoryFile[]? Files = null, bool Truncated = false);
}
