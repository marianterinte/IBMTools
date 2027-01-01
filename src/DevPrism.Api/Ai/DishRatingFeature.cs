// Spec: 09_CHAT_AND_ACTIONS and 10_AGENT_ORCHESTRATION. Orchestrates the local run for an approved managed or DishRating feature.
namespace DevPrism.Api.Ai;

using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using static RatingCodingPilot;

internal sealed partial class DotNetReactBootstrap
{
    internal static string FeatureBranch(Guid version, string title) => "prism/" +
        (title.StartsWith("New Dish", StringComparison.OrdinalIgnoreCase) ? "new-dish-" : "feature-") + version.ToString("N")[..12];

    /// <summary>Derives a bounded Git ref from the displayed title; the suffix keeps same-title plans separate.</summary>
    internal static string WizardFeatureBranch(Guid version, string title)
    {
        var ascii = Regex.Replace(title.Normalize(NormalizationForm.FormD), @"\p{Mn}+", "", RegexOptions.NonBacktracking);
        var slug = Regex.Replace(ascii.ToLowerInvariant(), "[^a-z0-9]+", "-", RegexOptions.NonBacktracking).Trim('-');
        slug = slug[..Math.Min(slug.Length, 58)].TrimEnd('-');
        var suffix = version.ToString("N")[..12];
        return $"feature/{(slug.Length == 0 ? "work-item" : slug)}-{suffix}";
    }
    internal readonly record struct FeatureRun(Result Result, string? Diff = null);
    private static readonly string[] FeaturePaths = ["api/Program.cs", "web/src/main.jsx", "web/src/dishes.js"];
    private static bool IsEditableFeaturePath(string path, bool managed, bool reactModules, bool backendModules) => managed
        ? ManagedFeaturePaths.Contains(path) || reactModules && ManagedFeatureSources.IsModule(path, backendModules)
        : FeaturePaths.Contains(path);
    // The same bounds apply before editing, before testing, and when rereading the candidate.
    internal const int FeatureFileLimit = 24_000;

    internal static bool FitsFeatureFile(string text) => text.Length <= FeatureFileLimit
        && Encoding.UTF8.GetByteCount(text) <= GitHubRepoReader.MaxFileBytes;
    internal const string StandardChecks = "Standard";
    internal const string CreateDishChecks = "CreateDish";
    internal const string DeleteDishChecks = "DeleteDish";

    /// <summary>Only the preconfigured offline verification profiles may be selected in the wizard.</summary>
    internal static bool ValidCheckProfile(string? profile) => profile is StandardChecks or CreateDishChecks or DeleteDishChecks;

    /// <summary>Recovers the result of this exact approved plan without contacting GitHub or running code.</summary>
    internal async Task<ProjectChatEndpoints.FeatureExecution?> ReadFeatureResult(Guid projectId, Guid version, string repository, CancellationToken ct)
    {
        if (Target(projectId, repository, feature: true) is not { } target) return null;
        try
        {
            var record = new FileInfo(FeatureResultPath(target.Directory, version));
            return record.Exists && record.Length <= 65_536
                ? JsonSerializer.Deserialize<ProjectChatEndpoints.FeatureExecution>(await File.ReadAllTextAsync(record.FullName, ct)) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Stores only non-secret outcomes atomically, for display after a refresh.</summary>
    internal async Task SaveFeatureResult(Guid projectId, Guid version, string repository, ProjectChatEndpoints.FeatureExecution result, CancellationToken ct)
    {
        if (Target(projectId, repository, feature: true) is not { } target) return;
        var path = FeatureResultPath(target.Directory, version);
        var temporary = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(result), ct);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static string FeatureResultPath(string directory, Guid version) => Path.Combine(directory, ".git", "prism-new-dish-" + version.ToString("N") + ".json");

    /// <summary>Identifies the repository authorized to use the main-based feature workflow.</summary>
    internal bool IsFeatureConfigured(Guid projectId, string repository) => Target(projectId, repository, feature: true) is not null;

    internal const string StartRunner = "Check that rootless Podman can start both pinned delivery images with the required isolation and process limits.";

    /// <summary>Checks the local runner before a job spends model tokens or creates a tracking task.</summary>
    internal async Task<bool> IsFeatureRunnerReady(CancellationToken ct, bool managed = false) =>
        await ProbeFeatureRunner(ct, managed) == RunnerCheck.Ready;

    internal enum RunnerCheck { Ready, ToolsUnavailable, ConnectionUnavailable, DotNetUnavailable, ReactUnavailable }

    internal async Task<RunnerCheck> ProbeFeatureRunner(CancellationToken ct, bool managed, bool quickConnectionCheck = false)
    {
        if (RunnerTools(managed) is not { } tools) return RunnerCheck.ToolsUnavailable;
        var (podman, nodeImage) = tools;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(24));
        var failure = RunnerCheck.ConnectionUnavailable;
        try
        {
            using (var connection = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token))
            {
                if (quickConnectionCheck) connection.CancelAfter(TimeSpan.FromSeconds(6));
                if (await Invoke(podman, ["info", "--format", "{{.Host.Security.Rootless}}"], null, connection.Token)
                    is not { Exit: 0, Output: "true" }) return failure;
            }
            foreach (var (image, imageFailure) in new[] { (DotNetImage, RunnerCheck.DotNetUnavailable), (nodeImage, RunnerCheck.ReactUnavailable) })
            {
                failure = imageFailure;
                // Debian's dash does not implement ulimit -u. Verify the inherited soft and hard Linux limits directly.
                const string probe = """
                    test -w /work && test -w /tmp &&
                    awk '$1 == "Max" && $2 == "processes" && $3 == 256 && $4 == 256 { ok = 1 } END { exit !ok }' /proc/self/limits &&
                    printf 'Prism runner ready'
                    """;
                var ping = await Invoke(podman, ["run", "--rm", "--pull=never", .. RunnerIsolation, "--timeout=8", "--entrypoint=sh", image,
                    "-c", probe], null, deadline.Token);
                if (ping is not { Exit: 0, Output: "Prism runner ready" }) return failure;
            }
            return RunnerCheck.Ready;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (OperationCanceledException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)) { return failure; }
    }

    internal const string MainMoved = "GitHub's main branch has advanced. Draft the request again to review a plan based on the current main.";

    /// <summary>Checks the reviewed base before queueing execution, independently from model availability.</summary>
    internal async Task<Result?> CheckFeatureBase(string repo, string basis, CancellationToken ct)
    {
        var template = ReadTemplate();
        var snapshot = await reader.ReadPinnedMainFiles(repo, basis, StarterVerificationPaths(template), ct);
        return FeatureBaseProblem(snapshot, template);
    }

    private static string[] StarterVerificationPaths(Dictionary<string, string> template) => template.Keys
        .Where(path => path.StartsWith("api/", StringComparison.Ordinal) || path.StartsWith("web/", StringComparison.Ordinal)).ToArray();

    private static Result? FeatureBaseProblem(GitHubRepoReader.Observation baseline, Dictionary<string, string> template)
    {
        if (baseline is not { Status: "Ready", Excerpts: { } excerpts })
            return baseline.Status == "Changed" ? new("MainMoved", MainMoved)
                : new("BaseUnavailable", $"The approved main snapshot could not be read ({baseline.Status}).");
        var files = excerpts.ToDictionary(file => file.Path, file => file.Text.ReplaceLineEndings("\n"));
        foreach (var path in new[] { "api/DishRating.Api.csproj", "web/package.json", "web/package-lock.json", "web/vite.config.js", "web/src/dishes.test.js" })
            if (!files.TryGetValue(path, out var text) || text != template[path])
                return new("UnsupportedBase", $"The offline verification profile does not match {path}.");
        var oversized = FeaturePaths.FirstOrDefault(path => !FitsFeatureFile(files[path]));
        return oversized is null ? null : new("UnsupportedBase", $"{oversized} exceeds the runner's source size limit. Narrow the change before planning another edit.");
    }

    /// <summary>Returns the exact local change for review rather than the runner's diff summary.</summary>
    internal Task<string?> ReadFeatureDiff(Guid projectId, string repo, string basis, string head, CancellationToken ct, ProjectRecord? managed = null) =>
        ReviewDiff(projectId, repo, new(0, "", head, basis, false), ct, managed);

    /// <summary>Reads exact files from the reviewed main commit, checks the supported dependency set, and tests the model's bounded edit.</summary>
    internal async Task<FeatureRun> ImplementFeature(Guid projectId, Guid version, ProjectChatEndpoints.RepoCodeSelection approved,
        OpenCodeModelProbe.PlanningProposal proposal, IbmProfiles.Profile profile, string model, OpenCodeModelProbe probe, CancellationToken ct,
        string? approvedBranch = null, Func<string, CancellationToken, Task>? progress = null, Result? failedCheck = null, string? checkProfile = null,
        ProjectChatEndpoints.ReviewedPenpotContext? designContext = null, string[]? codeRules = null, string[]? decisions = null,
        CandidateEdit? candidate = null, Func<CandidateEdit, CancellationToken, Task>? saveCandidate = null, Guid? usageFeatureId = null,
        ProjectRecord? managedProject = null, ProjectChatEndpoints.WizardRevision? revision = null, bool reactModules = false,
        bool managedCodeStandard = false)
    {
        var managed = managedProject is not null;
        reactModules &= managed;
        managedCodeStandard &= reactModules;
        bool Editable(string path) => IsEditableFeaturePath(path, managed, reactModules, managedCodeStandard);
        string git, directory;
        ManagedDeliveryWorkspace.Target? managedTarget = null;
        GitHubRepoReader.Observation baseline;
        if (managedProject is not null)
        {
            if (managedProject.Id != projectId || !string.Equals(managedProject.GitHubRepository, approved.Repository, StringComparison.Ordinal)
                || await managedWorkspaces.Open(managedProject, ct) is not { } access)
                return new(new("Unavailable", "Authorize this project's repository in Prism and retry implementation on its runner workstation."));
            git = access.Target.Git;
            directory = access.Target.Directory;
            managedTarget = access.Target;
            var main = await managedWorkspaces.FetchMain(access, null, ct);
            if (main is null) return new(new("BaseUnavailable", "The reviewed main branch could not be fetched."));
            if (main != approved.Commit) return new(new("MainMoved", MainMoved));
            baseline = await ReadManagedCommit(managedProject, access.Target, revision?.Head ?? main, ct);
            if (baseline.Status != "Ready") return new(new("UnsupportedBase", "Main no longer matches the supported starter build profile."));
        }
        else
        {
            if (Target(projectId, approved.Repository, feature: true) is not { } target || !await CheckOrigin(target, ct))
                return new(new("Unavailable", "The configured DishRating clone is unavailable."));
            git = target.Git;
            directory = target.Directory;
            var template = ReadTemplate();
            baseline = await reader.ReadPinnedMainFiles(approved.Repository, approved.Commit, StarterVerificationPaths(template), ct);
            if (FeatureBaseProblem(baseline, template) is { } problem) return new(problem);
            var local = await Run(git, ["-C", directory, "cat-file", "-e", approved.Commit + "^{commit}"], null, ct);
            if (local.Exit != 0)
            {
                var fetch = await Run(git, ["-C", directory, "-c", "core.hooksPath=/dev/null", "-c", "http.followRedirects=false",
                    "-c", "protocol.allow=never", "-c", "protocol.https.allow=always", "fetch", "--no-tags", "--no-recurse-submodules",
                    "--no-auto-maintenance", "--no-write-fetch-head", "https://github.com/" + target.Repository + ".git", approved.Commit], null, ct, nonInteractiveGit: true);
                if (fetch.Exit != 0) return new(new("StaleBase", "Prism could not fetch the reviewed main commit into the local clone."));
            }
        }
        var files = baseline.Excerpts!.ToDictionary(file => file.Path, file => file.Text);
        if (!await IsFeatureRunnerReady(ct, managed) || RunnerTools(managed) is not { } tools) return new(new("RunnerUnavailable", StartRunner));
        var podman = tools.Podman;
        Task<CommandResult> Git(string[] args, int limit = 512, bool preserve = false) => Run(git, ["-C", directory, .. args], null, ct,
            limit, utf8: true, preserveOutput: preserve, managedGit: managed);
        var editParent = revision?.Head ?? approved.Commit;
        if (revision is not null)
        {
            if (!GitHubRepoReader.ValidCommit(editParent) || (await Git(["merge-base", "--is-ancestor", approved.Commit, editParent])).Exit != 0
                || !await HasAllowedFeatureChanges(approved.Commit, editParent, managed, reactModules, managedCodeStandard, (args, limit) => Git(args, limit)))
                return new(new("StaleBuild", "The previous tested commit is not available on the reviewed base."));
            // Managed commits already contain a verified snapshot of the prior tested implementation.
            foreach (var path in managed ? [] : FeaturePaths)
            {
                var blob = await Git(["cat-file", "blob", editParent + ":" + path], GitHubRepoReader.MaxFileBytes + 1, preserve: true);
                if (blob.Exit != 0 || !FitsFeatureFile(blob.Output))
                    return new(new("StaleBuild", "The previous tested files could not be verified within the runner's file limit."));
                files[path] = blob.Output;
            }
        }
        if (candidate?.Matches(editParent, managed, reactModules, managedCodeStandard) != true) candidate = null;
        Dictionary<string, string>? edit = null;
        var branchName = approvedBranch ?? FeatureBranch(version, proposal.Title);
        if (!ValidPublishBranch(branchName)) return new(new("BranchFailed", "The saved feature branch name is invalid."));
        var existing = await Git(["rev-parse", "--verify", "refs/heads/" + branchName]);
        if (existing.Exit == 0 && GitHubRepoReader.ValidCommit(existing.Output))
        {
            // A partial delivery resumes the existing code instead of asking the model for a different commit.
            var parent = await Git(["show", "-s", "--format=%P", existing.Output]);
            if (parent.Exit != 0 || parent.Output != editParent
                || !await HasAllowedFeatureChanges(editParent, existing.Output, managed, reactModules, managedCodeStandard, (args, limit) => Git(args, limit)))
                return new(new("StaleBuild", "The saved feature branch no longer matches the approved base."));
            edit = new(StringComparer.Ordinal);
            if (managedProject is not null)
            {
                var saved = await ReadManagedCommit(managedProject, managedTarget!, existing.Output, ct);
                if (saved is not { Status: "Ready", Excerpts: { } excerpts })
                    return new(new("StaleBuild", "The saved feature files could not be verified within the runner's file limit."));
                foreach (var file in excerpts.Where(file => Editable(file.Path)))
                    if (files.GetValueOrDefault(file.Path) != file.Text) edit[file.Path] = file.Text;
            }
            foreach (var path in managed ? [] : FeaturePaths)
            {
                var blob = await Git(["cat-file", "blob", existing.Output + ":" + path], GitHubRepoReader.MaxFileBytes + 1, preserve: true);
                var content = blob.Output;
                if (blob.Exit != 0 || !FitsFeatureFile(content))
                    return new(new("StaleBuild", "The saved feature files could not be verified within the runner's file limit."));
                if (content != files[path]) edit[path] = content;
            }
        }
        else if (candidate is not null && failedCheck is null)
        {
            edit = candidate.Files;
        }
        else
        {
            if (progress is not null) await progress(failedCheck is null ? "WritingCode" : "FixingChecks", ct);
            var failure = failedCheck is null ? null : new OpenCodeModelProbe.FeatureCheckFailure(failedCheck.FailedStage,
                failedCheck.Diagnostic is { Code: "CodeStructure" } structure ? structure.Detail : failedCheck.Message,
                failedCheck.Output, files.GetValueOrDefault("web/src/dishes.test.js") ?? "");
            var editBase = files.Where(file => Editable(file.Key)).ToDictionary(StringComparer.Ordinal);
            if (candidate is not null)
                foreach (var (path, content) in candidate.Files) editBase[path] = content;
            var response = await probe.RequestFeatureEdits(profile, model, proposal,
                editBase.Select(file => new GitHubRepoReader.Excerpt(file.Key, file.Value.ReplaceLineEndings("\n"))).ToArray(),
                ct, failure, designContext, codeRules, decisions,
                onRecovery: progress is null ? null : token => progress("RecoveringEdit", token),
                attribution: new(projectId, failedCheck is not null ? "Fix checks" : revision is not null ? "Adjust implementation" : "Implementation",
                      usageFeatureId, revision?.Id ?? version), managed: managed, revisionFeedback: revision?.Feedback, reactModules: reactModules,
                 managedCodeStandard: managedCodeStandard);
            if (response.Files is null)
                return failedCheck is null
                    ? new(new("NoImplementation", "Prism could not apply a code edit from the model. No files were published.",
                        Diagnostic: response.Diagnostic))
                    : new(failedCheck with { Message = "Prism could not apply the model's fix. The failing check shown is from the previous attempt.",
                        Diagnostic = response.Diagnostic });
            if (failedCheck is not null && response.Files.All(file => editBase.GetValueOrDefault(file.Key) == file.Value))
                return new(failedCheck with { Message = "IBM did not change the saved candidate. The previous check still needs attention." });
            foreach (var (path, text) in response.Files) editBase[path] = text;
            edit = editBase.Where(file => files.GetValueOrDefault(file.Key) != file.Value).ToDictionary(StringComparer.Ordinal);
            if (edit.Count > 0 && saveCandidate is not null) await saveCandidate(new(editParent, edit), ct);
        }
        if (edit.Count == 0 || edit.All(file => files.GetValueOrDefault(file.Key) == file.Value))
            return failedCheck is null ? new(new("NoImplementation", "The model did not change any source files."))
                : new(failedCheck with { Message = "IBM did not make a change. The failing check below is from the previous attempt." });
        if (managedCodeStandard)
        {
            if (progress is not null) await progress("CheckingStructure", ct);
            if (ManagedCodeStandard.Check(files, edit) is { } structureProblem)
                return new(new("ChecksFailed", "The implementation does not meet Prism's managed code standard.", FailedStage: "CheckingStructure",
                    Diagnostic: new("CodeStructure", structureProblem, "Use Fix and rerun checks to reorganize the same change, then review the tested diff.")));
        }
        foreach (var (path, text) in edit) files[path] = text;
        if (managed)
        {
            if (!ManagedFeatureSources.Fits(files.Where(file => IsManagedFeaturePath(file.Key))))
                return new(new("UnsupportedBase", "The edited source exceeds the managed runner's file or source size limit."));
            var check = await VerifyManagedSource(files, ct, progress);
            if (check.Status != "Passed") return new(check);
            if (managedCodeStandard)
                check = check with { Message = "Source structure, both builds and starter smoke checks passed." };
            if (progress is not null) await progress("SavingCommit", ct);
            var tested = await CreateBranch(git, directory, editParent, version, edit, ct, proposal.Title, branchName, managed: true);
            return tested is null ? new(new("BranchFailed", "Tests passed, but the verified commit could not be saved."))
                : new(check with { Branch = tested.Branch, Commit = tested.Commit });
        }
        // Older receipts predate the explicit selector. Preserve their approved behavior when no profile was recorded.
        var delete = checkProfile is null ? proposal.Title.Contains("Delete Dish", StringComparison.OrdinalIgnoreCase)
            || proposal.AcceptanceCriteria.Any(criterion => criterion.Contains("DELETE /api/dishes", StringComparison.OrdinalIgnoreCase))
            : checkProfile == DeleteDishChecks;
        var creates = checkProfile is null ? proposal.Title.StartsWith("New Dish", StringComparison.OrdinalIgnoreCase) : checkProfile == CreateDishChecks;
        if (progress is not null) await progress("TestingApi", ct);
        var api = await Verify(podman, DotNetImage, files.Where(file => file.Key.StartsWith("api/")),
            delete ? DeleteDishApiChecks : creates ? NewDishApiChecks : ApiChecks, ct);
        if (api.Exit is 125 or 126 or 127) return new(new("RunnerUnavailable", "Podman could not execute the isolated API checks.", FailedStage: "TestingApi"));
        if (api.Exit != 0) return new(new("ChecksFailed", "The .NET build or API tests failed.", Output: api.Output, FailedStage: "TestingApi"));
        if (progress is not null) await progress("TestingWeb", ct);
        var web = await Verify(podman, tools.NodeImage, files.Where(file => file.Key.StartsWith("web/")),
            creates ? NewDishWebChecks : WebChecks, ct);
        if (web.Exit is 125 or 126 or 127) return new(new("RunnerUnavailable", "Podman could not execute the isolated React checks.", FailedStage: "TestingWeb"));
        if (web.Exit != 0) return new(new("ChecksFailed", "The React build or frontend tests failed.", Output: web.Output, FailedStage: "TestingWeb"));
        if (progress is not null) await progress("SavingCommit", ct);
        var branch = await CreateBranch(git, directory, editParent, version, edit, ct, featureTitle: proposal.Title, approvedBranch: branchName);
        if (branch is null) return new(new("BranchFailed", "Tests passed, but Prism could not save the verified commit."));
        var diff = await Git(["diff", "--stat", approved.Commit, branch.Commit], 4096);
        return new(new("Passed", "Both builds and the offline API and frontend checks passed.", branch.Branch, branch.Commit,
            $"{api.Output}\n{web.Output}"), diff.Output);
    }

    internal sealed record CandidateEdit(string Base, Dictionary<string, string> Files)
    {
        internal bool Matches(string basis, bool managed = false, bool reactModules = false, bool backendModules = false) => Base == basis && Files is { Count: > 0 }
            && Files.All(file => IsEditableFeaturePath(file.Key, managed, reactModules, backendModules) && file.Value is { Length: > 0 }
                && !file.Value.Any(ch => char.IsControl(ch) && ch is not ('\t' or '\r' or '\n')))
            && ManagedFeatureSources.Fits(Files);
    }
}
