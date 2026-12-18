// ADR-41. Resolve a local preview through the configured delivery clone, never through the working tree.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;

internal sealed partial class DotNetReactBootstrap
{
    /// <summary>Reads the approved local branch tip only from the project's configured delivery clone.</summary>
    internal Task<GitHubRepoReader.Observation> ReadLocalFeaturePreview(Guid projectId, string repository, string branch,
        string head, string[] paths, CancellationToken ct)
    {
        if (Target(projectId, repository, feature: true) is not { } target)
            return Task.FromResult(new GitHubRepoReader.Observation("TargetUnconfirmed"));

        return reader.ReadLocalBranchFiles(target.Git, target.Directory, target.Repository, branch, head, paths, ct);
    }
}
