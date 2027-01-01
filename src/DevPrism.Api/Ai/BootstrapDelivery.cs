// Spec: 09_CHAT_AND_ACTIONS and 12_SECURITY_AND_OPERATIONS. Publish only tested starter commits to a reviewed branch.
namespace DevPrism.Api.Ai;

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using static RatingCodingPilot;

internal sealed partial class DotNetReactBootstrap
{
    internal static string LocalBranch(Guid version) => "prism/bootstrap-dotnet-react-" + version.ToString("N")[..12];

    internal static bool ValidPublishBranch(string? branch) => branch is { Length: <= 80 } && PublishBranch().IsMatch(branch);

    [GeneratedRegex(@"\A(?:prism|feature)/[A-Za-z0-9][A-Za-z0-9_-]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex PublishBranch();

    private static string PublicationRecord(string directory) => Path.Combine(directory, ".git", "prism-dishrating-starter-delivery.json");

    /// <summary>Recovers the local commit and last confirmed delivery without calling GitHub.</summary>
    internal async Task<Artifact?> FindArtifact(Guid projectId, Guid version, string repo, CancellationToken ct)
    {
        if (Target(projectId, repo) is not { } target) return null;
        var branch = LocalBranch(version);
        var result = await Run(target.Git, ["-C", target.Directory, "rev-parse", "--verify", "refs/heads/" + branch + "^{commit}"], null, ct);
        if (result.Exit != 0 || !GitHubRepoReader.ValidCommit(result.Output)) return null;
        try
        {
            var file = new FileInfo(PublicationRecord(target.Directory));
            if (file.Exists && file.Length <= 8192
                && JsonSerializer.Deserialize<Publication>(await File.ReadAllTextAsync(file.FullName, ct)) is { } previous
                && previous.Commit == result.Output)
                return new(branch, result.Output, previous.Branch, previous.Result);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new(branch, result.Output);
    }

    internal async Task RecordDelivery(Guid projectId, string repo, string branch, string commit, DeliveryResult result, CancellationToken ct)
    {
        if (result.BranchUrl is null || Target(projectId, repo) is not { } target) return;
        var path = PublicationRecord(target.Directory);
        var temporary = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new Publication(branch, commit, result)), ct);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Returns a partial outcome when publication succeeds but GitHub has not added the issue to the board.</summary>
    internal async Task<DeliveryResult> Deliver(Guid projectId, Guid version, ProjectChatEndpoints.RepoCodeSelection approved,
        string branch, string reviewedCommit, GitHubProjectRef? board, McpSessionState.AccessToken? boardToken, CancellationToken ct,
        OpenCodeModelProbe.PlanningProposal? feature = null, Guid? featureId = null, string? approvedBranch = null, bool setFeatureTodo = true,
        Func<string, CancellationToken, Task>? progress = null, string? expectedIssue = null, bool publishCodeOnly = false,
        Func<DeliveryResult, CancellationToken, Task>? checkpoint = null, bool reconcileOnly = false,
        bool issueAttempted = false, Func<bool, CancellationToken, Task>? recordIssueAttempt = null, ProjectRecord? managed = null,
        ProjectChatEndpoints.WizardRevision? revision = null, bool reactModules = false, bool managedCodeStandard = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(55));
        var token = deadline.Token;
        var access = managed is null ? null : await OpenManaged(projectId, approved.Repository, managed, token);
        if (managed is not null && access is null) return new("RepositoryAuthorization", "Authorize the project's repository in Prism before publishing.");
        var target = access is null ? Target(projectId, approved.Repository, feature is not null)
            : (access.Target.Git, access.Target.Directory, access.Target.Repository);
        if (target is not { } destination) return new("Unavailable", "The configured delivery repository is unavailable.");
        var commit = "";
        string? branchUrl = null;
        string? issueUrl = null;
        PullRequest? pull = null;
        var remote = "https://github.com/" + destination.Repository + ".git";
        var reference = "refs/heads/" + branch;
        Task<CommandResult> Git(string[] args, string? input = null, int limit = 512) => access is not null
            ? managedWorkspaces.Local(access.Target, args, token, limit)
            : Run(destination.Git, ["-C", destination.Directory, "-c", "core.hooksPath=/dev/null", "-c", "http.followRedirects=false", "-c", "protocol.allow=never",
                "-c", "protocol.https.allow=always", .. args], input, token, limit, utf8: true, nonInteractiveGit: true);
        async Task<string?> ReadRef(string name)
        {
            if (access is not null) return await managedWorkspaces.Resolve(access, name, token);
            var result = await Git(["ls-remote", remote, name]);
            return result.Exit == 0 ? result.Output.Split('\t')[0] : null;
        }
        Task<bool> StillAuthorized() => access is null ? Task.FromResult(true) : managedWorkspaces.IsVerified(access, token);
        try
        {
            if (access is null && !await (feature is null ? CheckLocal(destination, approved.Commit, token) : CheckOrigin(destination, token)))
                return new("StaleBase", "The reviewed repository is unavailable.");
            var destinationBranch = approvedBranch ?? (feature is null ? LocalBranch(version) : FeatureBranch(version, feature.Title));
            var localBranch = revision?.LocalBranch ?? destinationBranch;
            if (!ValidPublishBranch(localBranch) || !ValidPublishBranch(branch) || feature is not null && branch != destinationBranch
                || revision is not null && (feature is null || !GitHubRepoReader.ValidCommit(revision.Head)))
                return new("StaleBuild", "The branch does not match the saved feature plan.");
            var built = await Git(["rev-parse", "--verify", "refs/heads/" + localBranch + "^{commit}"]);
            if (built.Exit != 0 || !GitHubRepoReader.ValidCommit(built.Output)) return new("BuildRequired", "Build and verify the starter before publishing it.");
            commit = built.Output;
            if (commit != reviewedCommit) return new("StaleBuild", "The local commit changed. Refresh the run before publishing.");
            var parent = await Git(["show", "-s", "--format=%P", commit]);
            if (parent.Exit != 0 || parent.Output != (revision?.Head ?? approved.Commit))
                return new("StaleBuild", "The local commit no longer matches the approved base and file list.");
            var template = feature is null ? ReadTemplate() : [];
            if (feature is null)
            {
                var changed = await Git(["diff-tree", "--no-commit-id", "--name-status", "-r", approved.Commit, commit], limit: 4096);
                var paths = changed.Output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
                if (changed.Exit != 0 || !paths.Order(StringComparer.Ordinal).SequenceEqual(template.Keys.Select(path => "A\t" + path).Order(StringComparer.Ordinal)))
                    return new("StaleBuild", "The local commit no longer matches the approved base and file list.");
            }
            else if (!await HasAllowedFeatureChanges(approved.Commit, commit, managed is not null, reactModules, managedCodeStandard, (args, limit) => Git(args, limit: limit))
                || revision is not null && ((await Git(["merge-base", "--is-ancestor", approved.Commit, revision.Head])).Exit != 0
                    || !await HasAllowedFeatureChanges(revision.Head, commit, managed is not null, reactModules, managedCodeStandard, (args, limit) => Git(args, limit: limit))))
                return new("StaleBuild", "The tested source changes no longer match the reviewed base and file list.");
            if (feature is not null && managed is not null && access is not null
                && (await ReadManagedCommit(managed, access.Target, commit, token)).Status != "Ready")
                return new("StaleBuild", "The tested commit no longer matches the managed starter profile.");
            foreach (var (path, content) in feature is null ? template : [])
            {
                var expected = await Git(["hash-object", "--stdin"], content);
                var actual = await Git(["rev-parse", commit + ":" + path]);
                if (expected.Exit != 0 || actual.Exit != 0 || expected.Output != actual.Output)
                    return new("StaleBuild", "The files on the local branch differ from the verified starter.");
            }

            if (!reconcileOnly)
            {
                var remoteBase = await ReadRef(feature is null ? "HEAD" : ManagedDeliveryWorkspace.Main);
                if (feature is not null && GitHubRepoReader.ValidCommit(remoteBase) && remoteBase != approved.Commit)
                    return new("MainMoved", MainMoved);
                if (remoteBase != approved.Commit)
                    return new("StaleBase", "The default GitHub branch changed or could not be checked.");
            }
            if (progress is not null) await progress("PushingBranch", token);
            var existing = await ReadRef(reference);
            if (existing is null) return new("Unavailable", "Could not check the destination branch.");
            if (revision?.Pull is { } priorPull)
            {
                branchUrl = $"https://github.com/{destination.Repository}/tree/{branch}";
                return await DeliverPullRevision(projectId, destination.Repository, branch, approved.Commit, commit, priorPull, existing,
                    ReadRef, async () =>
                    {
                        if (access is not null)
                            return await managedWorkspaces.Publish(access, reference, commit, priorPull.Head, token, advanceFeature: true);
                        // Exact lease plus the checked direct parent make this a compare-and-swap fast-forward.
                        await Git(["push", "--porcelain", "--force-with-lease=" + reference + ":" + priorPull.Head, remote, commit + ":" + reference]);
                        return await ReadRef(reference) == commit;
                    }, branchUrl, expectedIssue, reconcileOnly, token, managed);
            }
            if (existing.Length != 0 && existing != commit)
                return new("BranchExists", "That GitHub branch already exists with a different commit. Choose a new branch name.");
            if (existing.Length == 0)
            {
                if (reconcileOnly) return new("BranchNotObserved", "The tested branch was not observed. No GitHub writes were attempted.");
                // An empty lease means create only; even a concurrent branch creation must not be overwritten.
                if (access is null) await Git(["push", "--porcelain", "--force-with-lease=" + reference + ":", remote, commit + ":" + reference]);
                else if (!await managedWorkspaces.Publish(access, reference, commit, "", token))
                    return new("PushUnconfirmed", "GitHub did not confirm the branch. Verify it in Prism before retrying.");
                if (await ReadRef(reference) != commit)
                    return new("PushUnconfirmed", "GitHub did not confirm the push. Check repository permissions and try the same branch again.");
            }
            branchUrl = $"https://github.com/{destination.Repository}/tree/{branch}";
            if (checkpoint is not null) await checkpoint(new("BranchConfirmed", "GitHub confirmed the tested branch.", branchUrl), token);

            var secret = access?.Grant.Value;
            if (access is null)
            {
                var credential = await Git(["credential", "fill"], $"protocol=https\nhost=github.com\npath={destination.Repository}.git\n\n", 8192);
                secret = credential.Exit == 0 ? credential.Output.Split('\n').Select(line => line.TrimEnd('\r'))
                    .FirstOrDefault(line => line.StartsWith("password=", StringComparison.Ordinal))?[9..] : null;
            }
            if (!await StillAuthorized()) return new("RepositoryAuthorization", "Repository access changed. Reauthorize in Prism and verify the publication.", branchUrl);
            if (string.IsNullOrWhiteSpace(secret)) return new("IssueAuthRequired", "The branch is online. Sign in through Git on this workstation to let Prism create the issue.", branchUrl);

            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DevPrism/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            if (progress is not null) await progress("ConfirmingIssue", token);
            var issue = await EnsureFeatureIssue(http, destination.Repository, access is null ? destination.Directory : null, secret, feature, featureId, branchUrl, commit, token, expectedIssue,
                reconcileOnly: reconcileOnly || issueAttempted, recordAttempt: recordIssueAttempt, stillAuthorized: StillAuthorized);
            issueUrl = issue.Url;
            if (issueUrl is null || issue.Node is null) return new(issue.Status, issue.Message, branchUrl, issueUrl);
            if (checkpoint is not null) await checkpoint(new("IssueConfirmed", "GitHub confirmed the linked issue.", branchUrl, issueUrl), token);
            if (progress is not null) await progress("OpeningPullRequest", token);
            pull = feature is null ? null : await EnsurePullRequest(http, destination.Repository, secret, branch, commit, approved.Commit, feature.Title, issue.Number, token,
                reportFailure: featureId is not null && !setFeatureTodo, reconcileOnly: reconcileOnly, stillAuthorized: StillAuthorized);
            if (publishCodeOnly)
            {
                if (pull is null) return new("PullUnconfirmed", "The branch and issue are confirmed. GitHub did not confirm a pull request.", branchUrl, issueUrl);
                var confirmed = new DeliveryResult("Delivered", "GitHub confirmed the branch, issue and pull request. The board is tracked separately.", branchUrl, issueUrl, PullRequest: pull);
                if (checkpoint is not null) await checkpoint(confirmed, token);
                return confirmed;
            }
            if (progress is not null) await progress("SyncingBoard", token);
            var boardResult = board is not null && boardToken?.CanWriteProjects == true ? await SetBoardStatus(http, board, issue.Node, boardToken.Value,
                feature is null ? null : setFeatureTodo ? "Todo" : pull is null ? null : "Done", token) : null;
            if (boardResult is { Confirmed: true })
                return new("Delivered", "Branch and issue published.", branchUrl, issueUrl, board!.Url, pull, boardResult.Column);
            if (board is null || boardToken?.CanWriteProjects != true)
                return new("BoardPermissionRequired", "The branch and issue are online. Authorize board writing in GitHub Connections, then retry board synchronization.", branchUrl, issueUrl, PullRequest: pull);
            return new("BoardUnconfirmed", "The branch and issue are online. " + boardResult?.Failure, branchUrl, issueUrl, PullRequest: pull);
        }
        catch (PullPublicationException error)
        { return new("PullUnconfirmed", error.Message, branchUrl, issueUrl); }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (IOException or HttpRequestException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException))
        {
            return new("DeliveryUnconfirmed", "Prism could not confirm every GitHub step. Retry with the same branch to resume.", branchUrl, issueUrl, PullRequest: pull);
        }
    }

    /// <summary>Verifies changes to approved source paths, including additions under the reviewed module scope.</summary>
    private static async Task<bool> HasAllowedFeatureChanges(string basis, string head, bool managed, bool reactModules, bool backendModules,
        Func<string[], int, Task<CommandResult>> git)
    {
        var changed = await git(["diff-tree", "--no-commit-id", "--no-renames", "--name-status", "-r", basis, head], 4096);
        if (changed.Exit != 0 || changed.Output.Length >= 4096) return false;
        var files = changed.Output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var fixedPaths = managed ? ManagedFeaturePaths : FeaturePaths;
        var allowModules = managed && reactModules;
        var moduleLimit = ManagedFeatureSources.MaxModules * (backendModules ? 2 : 1);
        return files.Length <= fixedPaths.Length + (allowModules ? moduleLimit : 0)
            && files.All(file => file.Split('\t') switch
            {
                ["M", var path] => IsEditableFeaturePath(path, managed, reactModules, backendModules),
                ["A", var path] => allowModules && ManagedFeatureSources.IsModule(path, backendModules),
                _ => false,
            });
    }

    /// <summary>Updates an already linked PR by advancing its exact branch; a retry verifies the same PR without creating another.</summary>
    private async Task<DeliveryResult> DeliverPullRevision(Guid projectId, string repo, string branch, string basis, string head, PullRequest previous,
        string remoteHead, Func<string, Task<string?>> readRef, Func<Task<bool>> advance, string branchUrl, string? issueUrl,
        bool reconcileOnly, CancellationToken ct, ProjectRecord? managed)
    {
        DeliveryResult Unconfirmed(string message) => new("PullUnconfirmed", message, branchUrl, issueUrl);
        if (issueUrl is null || previous is { Merged: true } || previous.Base != basis
            || previous.Url != $"https://github.com/{repo}/pull/{previous.Number}")
            return Unconfirmed("The recorded pull request or issue identity could not be verified.");
        if (remoteHead != previous.Head && remoteHead != head)
            return Unconfirmed("GitHub's branch head changed. Prism did not replace it.");
        var observation = await ReadDeliveredPull(projectId, repo, branch, previous.Number, ct, managed: managed);
        var pull = observation.Pull;
        if (remoteHead == previous.Head)
        {
            if (pull is not { State: "open" } || pull.Head != previous.Head || pull.Base != basis)
                return Unconfirmed("The original pull request head or reviewed main changed. Nothing was pushed.");
            if (reconcileOnly) return new("BranchNotObserved", "GitHub still shows the earlier tested head. No GitHub writes were attempted.", branchUrl, issueUrl);
            if (await readRef(ManagedDeliveryWorkspace.Main) != basis)
                return Unconfirmed("The reviewed main changed. Nothing was pushed.");
            if (!await advance()) return new("PushUnconfirmed", "GitHub did not confirm the revision push. Verify the existing pull request before retrying.", branchUrl, issueUrl);
            observation = await ReadDeliveredPull(projectId, repo, branch, previous.Number, ct, managed: managed);
            pull = observation.Pull;
        }
        if (pull is not { State: "open" or "merged" } || pull.Head != head || await readRef("refs/heads/" + branch) != head)
            return Unconfirmed("GitHub has not yet confirmed the revised head on the original pull request. Verify it before retrying.");
        // A later change to main does not erase a confirmed publication; the merge endpoint rechecks the reviewed base independently.
        return new("Delivered", pull.State == "merged" ? "GitHub confirmed the revised commit on the same pull request, which was already merged."
            : "GitHub confirmed the revised commit on the same pull request. Merge requires separate approval.", branchUrl, issueUrl,
            PullRequest: previous with { Head = head, Merged = pull.State == "merged" });
    }

    /// <summary>Creates or verifies the approved task without pushing a branch or publishing any code.</summary>
    internal async Task<DeliveryResult> PrepareFeatureTask(Guid projectId, string repo, Guid featureId, OpenCodeModelProbe.PlanningProposal proposal,
        GitHubProjectRef board, McpSessionState.AccessToken? boardToken, string column, CancellationToken ct, string? expectedIssue = null,
        bool includeAssumptions = false, bool reconcileOnly = false, bool reviewedBrief = false, string? provisionedCredential = null,
        Func<bool, CancellationToken, Task>? recordAttempt = null, bool preserveBoardStatus = false, Func<CancellationToken, Task<bool>>? stillAuthorized = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(32));
        var token = deadline.Token;
        string? issueUrl = null;
        try
        {
            if (reviewedBrief && boardToken?.CanWriteProjects != true)
                return new("BoardPermissionRequired", "GitHub Projects write access is no longer available.");
            string? directory = null;
            var secret = provisionedCredential;
            if (secret is null)
            {
                if (Target(projectId, repo, feature: true) is not { } target)
                    return new("IssueUnavailable", "The configured repository could not be verified.");
                directory = target.Directory;
                secret = await ReadDemoRepositoryCredential(projectId, repo, token);
            }
            if (string.IsNullOrWhiteSpace(secret)) return new("IssueAuthRequired", "Sign in through Git to let Prism create the GitHub issue.");
            if (reviewedBrief && new[] { proposal.Title, FeatureIssueBody(proposal, featureId, null, null, includeAssumptions) }
                .Any(text => OpenCodeModelProbe.Sensitive(text, secret) || OpenCodeModelProbe.Sensitive(text, boardToken?.Value)))
                return new("SensitiveInput", "The reviewed issue appears to contain credentials. Nothing was sent to GitHub.");
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DevPrism/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var issue = await EnsureFeatureIssue(http, repo, directory, secret, proposal, featureId, null, null, token, expectedIssue,
                includeAssumptions, reconcileOnly, recordAttempt, stillAuthorized is null ? null : () => stillAuthorized(token));
            issueUrl = issue.Url;
            if (issue.Node is null) return new(issue.Status, issue.Message, IssueUrl: issueUrl);
            if (boardToken?.CanWriteProjects != true)
                return new("BoardPermissionRequired", "The GitHub task exists. Board status needs GitHub Projects write access.", IssueUrl: issueUrl);
            var updated = await SetBoardStatus(http, board, issue.Node, boardToken.Value, column, token, preserveBoardStatus, stillAuthorized);
            return updated.Confirmed ? new("IssueConfirmed", updated.Column is { } status ? $"Issue added to the GitHub board · {status}."
                : "Issue added to the GitHub board.", IssueUrl: issueUrl, BoardUrl: board.Url, BoardColumn: updated.Column)
                : new("BoardUnconfirmed", "The GitHub task exists. " + updated.Failure, IssueUrl: issueUrl);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (IOException or HttpRequestException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException))
        { return new("IssueUnconfirmed", "Prism could not confirm the task or board update. A retry checks for the existing task first.", IssueUrl: issueUrl); }
    }

    /// <summary>Builds the same issue body for review and dispatch, with a stable marker for reconciliation.</summary>
    internal static string FeatureIssueBody(OpenCodeModelProbe.PlanningProposal? feature, Guid? featureId, string? branchUrl, string? commit,
        bool includeAssumptions)
    {
        var content = feature is null ? "Initial ASP.NET Core and React project. Both builds, two API smoke tests and two frontend tests passed."
            : feature.Description + (feature.AcceptanceCriteria.Length > 0 ? "\n\nAcceptance criteria:\n- " + string.Join("\n- ", feature.AcceptanceCriteria) : "")
                + (includeAssumptions && feature.Assumptions.Length > 0 ? "\n\nAssumptions:\n- " + string.Join("\n- ", feature.Assumptions) : "")
                + (commit is null ? "" : "\n\nVerified: .NET and React builds, API and frontend checks passed.");
        return $"<!-- devprism:{FeatureIssueKey(featureId)} -->\n{content}" + (commit is null ? "" : $"\n\nBranch: {branchUrl}\nCommit: `{commit}`");
    }

    /// <summary>Provides stable issue identity across independently approved publication and delivery.</summary>
    private static string FeatureIssueKey(Guid? id) => id is { } featureId ? "dishrating-feature-" + featureId.ToString("N") : "dishrating-starter-v1";

    /// <summary>Resolves one issue by its stable marker or recorded identity before attempting creation.</summary>
    private static async Task<IssueResult> EnsureFeatureIssue(HttpClient http, string repo, string? directory, string secret,
        OpenCodeModelProbe.PlanningProposal? feature, Guid? featureId, string? branchUrl, string? commit, CancellationToken token, string? expectedIssue = null,
        bool includeAssumptions = false, bool reconcileOnly = false, Func<bool, CancellationToken, Task>? recordAttempt = null, Func<Task<bool>>? stillAuthorized = null)
    {
            var endpoint = "https://api.github.com/repos/" + repo + "/issues";
            var key = FeatureIssueKey(featureId);
            var marker = $"<!-- devprism:{key} -->";
            if (expectedIssue is not null)
            {
                var prefix = $"https://github.com/{repo}/issues/";
                if (!expectedIssue.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || !int.TryParse(expectedIssue.AsSpan(prefix.Length), out var expectedNumber) || expectedNumber <= 0)
                    return new("IssueUnconfirmed", "The recorded issue does not belong to this repository.");
                using var found = await Send(http, HttpMethod.Get, endpoint + "/" + expectedNumber, secret, null, token);
                if (!found.IsSuccessStatusCode) return new(found.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? "IssueAuthRequired" : "IssueUnconfirmed", "GitHub could not read the recorded issue.", expectedIssue);
                using var issue = await ReadJson(found, token);
                var value = issue.RootElement;
                if (!string.Equals(McpJson.Text(value, "html_url"), expectedIssue, StringComparison.OrdinalIgnoreCase)
                    || McpJson.Property(value, "pull_request", out _) || McpJson.Text(value, "node_id") is not { } node)
                    return new("IssueUnconfirmed", "GitHub could not verify the recorded issue identity.", expectedIssue);
                return new("IssueConfirmed", "GitHub issue confirmed.", expectedIssue, expectedNumber, node);
            }
             var ledger = directory is null ? null : Path.Combine(directory, ".git", featureId is null ? "prism-dishrating-starter-issue" : "prism-" + key + "-issue");
            int issueNumber;
            string? nodeId = null;
             var known = ledger is not null && File.Exists(ledger) ? (await File.ReadAllTextAsync(ledger, token)).Trim() : "";
            if (!int.TryParse(known, out issueNumber) || issueNumber <= 0)
            {
                var more = false;
                // A lost response may leave a real issue outside page one. Only follow bounded, local page numbers.
                for (var page = 1; page <= 4; page++)
                {
                    using var list = await Send(http, HttpMethod.Get, $"{endpoint}?state=all&per_page=100&page={page}", secret, null, token);
                     if (!list.IsSuccessStatusCode) return new(list.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                         ? "IssueAuthRequired" : "IssueUnavailable", $"GitHub rejected the issue lookup (HTTP {(int)list.StatusCode}).");
                    using var issues = await ReadJson(list, token);
                    foreach (var issue in issues.RootElement.EnumerateArray())
                    {
                        if (issue.TryGetProperty("pull_request", out _)) continue;
                        var marked = McpJson.Text(issue, "body")?.Contains(marker, StringComparison.Ordinal) == true;
                        var manualMatch = !reconcileOnly && known != "attempted" && !includeAssumptions && feature is not null
                            && McpJson.Text(issue, "title") == feature.Title && MatchesManualIssue(issue, feature);
                        if (!marked && !manualMatch) continue;
                        if (issueNumber > 0) return new("IssueUnconfirmed", "More than one GitHub issue matches this work item. Prism did not create another issue.");
                        issueNumber = issue.GetProperty("number").GetInt32();
                        nodeId = McpJson.Text(issue, "node_id");
                    }
                    more = list.Headers.TryGetValues("Link", out var links)
                        && links.Any(link => link.Contains("rel=\"next\"", StringComparison.OrdinalIgnoreCase));
                    if (!more) break;
                }
                if (more) return new("IssueUnconfirmed", "The bounded GitHub issue lookup was incomplete. Prism did not create another issue.");
                if (issueNumber <= 0)
                {
                    if (reconcileOnly || known == "attempted") return new("IssueUnconfirmed", "An earlier issue request was not confirmed; Prism did not create another issue.");
                    if (stillAuthorized is not null && !await stillAuthorized())
                        return new("RepositoryAuthorization", "Repository authorization changed before issue creation.");
                    if (recordAttempt is not null) await recordAttempt(true, token);
                     if (ledger is not null) await File.WriteAllTextAsync(ledger, "attempted", token);
                    using var created = await Send(http, HttpMethod.Post, endpoint, secret, new
                    {
                        title = feature?.Title ?? "Initialize DishRating (.NET + React)",
                        body = FeatureIssueBody(feature, featureId, branchUrl, commit, includeAssumptions),
                    }, token);
                    if (!created.IsSuccessStatusCode)
                    {
                        var rejected = (int)created.StatusCode is 400 or 401 or 403 or 404 or 410 or 422 or 429;
                        if (rejected)
                        {
                             if (ledger is not null) File.Delete(ledger);
                            if (recordAttempt is not null) await recordAttempt(false, token);
                        }
                         var status = created.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                             ? "IssueAuthRequired" : rejected ? "IssueUnavailable" : "IssueUnconfirmed";
                         return new(status, $"GitHub issue creation was not confirmed (HTTP {(int)created.StatusCode}).");
                    }
                    using var issue = await ReadJson(created, token);
                    issueNumber = issue.RootElement.GetProperty("number").GetInt32();
                    nodeId = McpJson.Text(issue.RootElement, "node_id");
                }
                 if (ledger is not null) await File.WriteAllTextAsync(ledger, issueNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
            }
            var issueUrl = $"https://github.com/{repo}/issues/{issueNumber}";
            if (nodeId is null)
            {
                using var found = await Send(http, HttpMethod.Get, endpoint + "/" + issueNumber, secret, null, token);
                if (found.IsSuccessStatusCode)
                {
                    using var issue = await ReadJson(found, token);
                    if (McpJson.Text(issue.RootElement, "body")?.Contains(marker, StringComparison.Ordinal) == true
                        || !includeAssumptions && feature is not null && McpJson.Text(issue.RootElement, "title") == feature.Title && MatchesManualIssue(issue.RootElement, feature))
                        nodeId = McpJson.Text(issue.RootElement, "node_id");
                }
            }
            return nodeId is null ? new("IssueUnconfirmed", "GitHub could not verify the recorded issue identity.")
                : new("IssueConfirmed", "GitHub issue confirmed.", issueUrl, issueNumber, nodeId);
    }

    /// <summary>Recognizes an issue created with the older prefilled GitHub link without matching on title alone.</summary>
    private static bool MatchesManualIssue(JsonElement issue, OpenCodeModelProbe.PlanningProposal feature)
    {
        var expected = (feature.Kind == "user-story" ? "User Story" : "Feature") + "\n\n" + feature.Description
            + "\n\nAcceptance criteria:\n- " + string.Join("\n- ", feature.AcceptanceCriteria);
        var body = McpJson.Text(issue, "body")?.ReplaceLineEndings("\n").Trim();
        return body == expected || body?.StartsWith(expected + "\n\nDesign reference: ", StringComparison.Ordinal) == true;
    }

    private static async Task<BoardWrite> SetBoardStatus(HttpClient http, GitHubProjectRef board, string issue, string secret, string? column, CancellationToken ct,
        bool preserveExisting = false, Func<CancellationToken, Task<bool>>? stillAuthorized = null)
    {
        const string endpoint = "https://api.github.com/graphql";
        var ownerType = board.OwnerType == "org" ? "organization" : "user";
        using var lookup = await Send(http, HttpMethod.Post, endpoint, secret, new
        {
            query = $$"""
                query($owner:String!, $number:Int!) {
                  {{ownerType}}(login:$owner) {
                    projectV2(number:$number) {
                      id viewerCanUpdate
                      field(name:"Status") { ... on ProjectV2SingleSelectField { id options { id name } } }
                    }
                  }
                }
                """,
            variables = new { owner = board.Owner, number = board.Number },
        }, ct);
        if (!lookup.IsSuccessStatusCode) return new(false, Failure: $"GitHub rejected the project lookup (HTTP {(int)lookup.StatusCode}).");
        using var data = await ReadJson(lookup, ct);
        if (!McpJson.Property(data.RootElement, "data", out var root) || !McpJson.Property(root, ownerType, out var owner)
            || !McpJson.Property(owner, "projectV2", out var project) || McpJson.Text(project, "id") is not { } projectId)
            return BoardFailure(data.RootElement, "look up the project");
        if (!McpJson.Property(project, "viewerCanUpdate", out var write) || write.ValueKind != JsonValueKind.True)
            return new(false, Failure: "The signed-in GitHub account cannot edit this project. Check its project permissions.");
        string? fieldId = null, optionId = null;
        if (column is not null)
        {
            if (!McpJson.Property(project, "field", out var field) || (fieldId = McpJson.Text(field, "id")) is null
                || !McpJson.Property(field, "options", out var options) || options.ValueKind != JsonValueKind.Array)
            {
                if (!preserveExisting) return new(false, Failure: "The GitHub project has no single-select Status field.");
            }
            else
            {
                var option = options.EnumerateArray().FirstOrDefault(entry => string.Equals(McpJson.Text(entry, "name"), column, StringComparison.OrdinalIgnoreCase));
                if ((optionId = McpJson.Text(option, "id")) is null && !preserveExisting)
                    return new(false, Failure: $"The GitHub project’s Status field has no {column} option. Add or restore that option in GitHub Projects, then retry.");
            }
        }
        if (stillAuthorized is not null && !await stillAuthorized(ct)) return new(false, Failure: "The approved board or authorization changed. Review it again.");
        using var result = await Send(http, HttpMethod.Post, endpoint, secret, new
        {
            query = "mutation($project:ID!, $issue:ID!) { addProjectV2ItemById(input:{projectId:$project,contentId:$issue}) { item { id } } }",
            variables = new { project = projectId, issue },
        }, ct);
        if (!result.IsSuccessStatusCode) return new(false, Failure: $"GitHub rejected the board item request (HTTP {(int)result.StatusCode}).");
        using var json = await ReadJson(result, ct);
        if (!McpJson.Property(json.RootElement, "data", out var resultData) || !McpJson.Property(resultData, "addProjectV2ItemById", out var added)
            || !McpJson.Property(added, "item", out var item) || McpJson.Text(item, "id") is not { } itemId)
            return BoardFailure(json.RootElement, "link the issue to the project");
        if (column is null || fieldId is null || optionId is null) return new(true);
        string? ReadColumn(JsonElement entry) => McpJson.Property(entry, "fieldValueByName", out var status) ? McpJson.Text(status, "name") : null;
        using var current = await Send(http, HttpMethod.Post, endpoint, secret, new
        {
            query = "query($item:ID!) { node(id:$item) { ... on ProjectV2Item { fieldValueByName(name:\"Status\") { ... on ProjectV2ItemFieldSingleSelectValue { name } } } } }",
            variables = new { item = itemId },
        }, ct);
        if (!current.IsSuccessStatusCode) return new(false, Failure: $"GitHub rejected the board item lookup (HTTP {(int)current.StatusCode}).");
        using var currentJson = await ReadJson(current, ct);
        if (!McpJson.Property(currentJson.RootElement, "data", out var currentData) || !McpJson.Property(currentData, "node", out var currentItem)
            || currentItem.ValueKind != JsonValueKind.Object) return BoardFailure(currentJson.RootElement, "read the board item");
        var currentColumn = ReadColumn(currentItem);
        if (string.Equals(currentColumn, column, StringComparison.OrdinalIgnoreCase) || currentColumn == "Done"
            || ((preserveExisting || column == "Todo") && currentColumn is not null))
            return new(true, currentColumn);
        if (stillAuthorized is not null && !await stillAuthorized(ct)) return new(false, Failure: "The approved board or authorization changed before updating status.");
        using var updated = await Send(http, HttpMethod.Post, endpoint, secret, new
        {
            query = "mutation($project:ID!, $item:ID!, $field:ID!, $option:String!) { updateProjectV2ItemFieldValue(input:{projectId:$project,itemId:$item,fieldId:$field,value:{singleSelectOptionId:$option}}) { projectV2Item { id fieldValueByName(name:\"Status\") { ... on ProjectV2ItemFieldSingleSelectValue { name } } } } }",
            variables = new { project = projectId, item = itemId, field = fieldId, option = optionId },
        }, ct);
        if (!updated.IsSuccessStatusCode) return new(false, Failure: $"GitHub rejected the status update (HTTP {(int)updated.StatusCode}).");
        using var updatedJson = await ReadJson(updated, ct);
        return McpJson.Property(updatedJson.RootElement, "data", out var dataRoot) && McpJson.Property(dataRoot, "updateProjectV2ItemFieldValue", out var changed)
            && McpJson.Property(changed, "projectV2Item", out var updatedItem) && McpJson.Text(updatedItem, "id") == itemId
            && string.Equals(ReadColumn(updatedItem), column, StringComparison.OrdinalIgnoreCase)
            ? new(true, column) : BoardFailure(updatedJson.RootElement, $"set the issue to {column}");
    }

    /// <summary>Uses bounded provider error categories without surfacing raw provider text.</summary>
    private static BoardWrite BoardFailure(JsonElement response, string operation)
    {
        var category = McpJson.Property(response, "errors", out var errors) && errors.ValueKind == JsonValueKind.Array
            ? errors.EnumerateArray().Select(error => McpJson.Text(error, "type") ??
                (McpJson.Property(error, "extensions", out var extension) ? McpJson.Text(extension, "code") : null)).FirstOrDefault() : null;
        var detail = category switch
        {
            "FORBIDDEN" or "INSUFFICIENT_SCOPES" => " Check the GitHub project and repository permissions.",
            "NOT_FOUND" => " The project or issue is not accessible to the connected account.",
            "RATE_LIMITED" => " GitHub rate-limited the request. Try again later.",
            _ => "",
        };
        return new(false, Failure: $"GitHub did not confirm the request to {operation}.{detail}");
    }

    private static async Task<HttpResponseMessage> Send(HttpClient http, HttpMethod method, string url, string credential, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<JsonDocument> ReadJson(HttpResponseMessage response, CancellationToken ct)
    {
        await using var body = new McpBoundedStream(await response.Content.ReadAsStreamAsync(ct), 2_000_000);
        return await JsonDocument.ParseAsync(body, cancellationToken: ct);
    }

    private sealed record BoardWrite(bool Confirmed, string? Column = null, string? Failure = null);
    private sealed record IssueResult(string Status, string Message, string? Url = null, int Number = 0, string? Node = null);
    internal sealed record DeliveryResult(string Status, string Message, string? BranchUrl = null, string? IssueUrl = null, string? BoardUrl = null, PullRequest? PullRequest = null,
        string? BoardColumn = null);
    private sealed record Publication(string Branch, string Commit, DeliveryResult Result);
    internal sealed record Artifact(string Branch, string Commit, string? PublishedBranch = null, DeliveryResult? Delivery = null);
}
