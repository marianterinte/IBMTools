// ADR-43. Deletes exactly one reviewed remote ref without changing a local branch.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;

internal sealed partial class DotNetReactBootstrap
{
    /// <summary>Uses an explicit SHA lease so the receiving server refuses deletion if the branch moved.</summary>
    internal async Task<bool> DeleteReviewedBranch(Guid projectId, string repository, string branch, string head, CancellationToken ct)
    {
        if (!GitHubRepoReader.ValidBranch(branch) || !GitHubRepoReader.ValidCommit(head)
            || Target(projectId, repository, feature: true) is not { } target || !await CheckOrigin(target, ct)) return false;

        var reference = "refs/heads/" + branch;
        var result = await ResetGit(target, ["-c", "push.pushOption=", "push", "--porcelain", "--no-follow-tags", "--no-signed", "--recurse-submodules=no",
            $"--force-with-lease={reference}:{head}", ResetRemote(target), ":" + reference], null, ct, 2048);
        return result.Exit == 0 && result.Output.Split('\n').Any(line => line.TrimEnd('\r').StartsWith($"-\t:{reference}\t", StringComparison.Ordinal));
    }

    /// <summary>Distinguishes a missing remote head from a failed repository read after a deletion request.</summary>
    internal async Task<(bool Verified, string? Head)> ReadReviewedBranch(Guid projectId, string repository, string branch, CancellationToken ct)
    {
        if (!GitHubRepoReader.ValidBranch(branch) || Target(projectId, repository, feature: true) is not { } target || !await CheckOrigin(target, ct))
            return (false, null);
        var reference = "refs/heads/" + branch;
        var result = await ResetGit(target, ["ls-remote", "--exit-code", "--heads", ResetRemote(target), reference], null, ct);
        if (result.Exit == 2 && result.Output.Length == 0) return (true, null);
        return result.Exit == 0 && result.Output.Split('\t') is [var sha, var matched] && matched == reference && GitHubRepoReader.ValidCommit(sha)
            ? (true, sha) : (false, null);
    }
}
