// ADR-41 and ADR-42. Builds the review snapshot from the exact tested managed commit.
namespace DevPrism.Api.Ai;

using System.ComponentModel;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using static RatingCodingPilot;

internal sealed partial class DotNetReactBootstrap
{
    /// <summary>Reads the tested starter files from this project's managed object store, without fetching or using a checkout.</summary>
    internal async Task<GitHubRepoReader.Observation> ReadManagedFeaturePreview(ProjectRecord project, string repository,
        string branch, string head, int? pullNumber, CancellationToken ct)
    {
        if (!ValidPublishBranch(branch) || !GitHubRepoReader.ValidCommit(head)
            || ManagedTarget(project.Id, repository, project) is not { } target) return new("TargetUnconfirmed");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        try
        {
            // Before publication, the saved local branch must still point to the tested commit.
            Task<CommandResult> ReadTip() => managedWorkspaces.Local(target,
                ["rev-parse", "--verify", $"refs/heads/{branch}^{{commit}}"], token);
            if (pullNumber is null && await ReadTip() != new CommandResult(0, head)) return new("BranchChanged");
            if (await managedWorkspaces.Local(target, ["cat-file", "-t", head], token) != new CommandResult(0, "commit"))
                return new("CommitUnavailable");
            var source = await ReadManagedCommit(project, target, head, token);
            if (source.Status != "Ready") return source;
            if (pullNumber is int number)
            {
                // The provider, not the local branch, is authoritative once a PR is linked.
                var remote = await ReadDeliveredPull(project.Id, repository, branch, number, token, managed: project);
                if (remote.Pull is not { State: "open" } live || live.Number != number || live.Head != head)
                    return new(remote.Status == "SignInRequired" ? "RepositoryAuthorization" : "PullChanged");
            }
            else if (await ReadTip() != new CommandResult(0, head)) return new("BranchChanged");
            return source;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception or OperationCanceledException)
        { return new("Unavailable"); }
    }
}
