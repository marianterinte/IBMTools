// Spec: Documentation V2.0/05-pornire-si-operare.md. Restore the pinned demo starter with a minimal homepage.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using static RatingCodingPilot;

internal sealed partial class DotNetReactBootstrap
{
    private const string MainRef = "refs/heads/main";
    private const string EmptyHomepage = """
        import React from 'react'
        import { createRoot } from 'react-dom/client'

        function App() {
          return <main><h1>DishRating</h1></main>
        }

        createRoot(document.getElementById('root')).render(<App />)
        """;

    /// <summary>Prepares an exact starter tree and binds it to the current remote main without changing a ref.</summary>
    internal async Task<DemoBaselineReview> ReadDemoBaseline(Guid projectId, string repository, string starter, CancellationToken ct)
    {
        var target = await ResetTarget(projectId, repository, ct);
        var main = await ReadResetMain(target, ct);
        var objects = await ResetGit(target, ["fetch", "--no-tags", "--no-recurse-submodules", "--no-auto-maintenance",
            "--no-write-fetch-head", "--refmap=", ResetRemote(target), main], null, ct);
        if (objects.Exit != 0 || await ReadResetMain(target, ct) != main)
            throw new DemoGitHubReset.Blocked("GitHub main changed or could not be fetched. Open a new review.");
        if ((await ResetGit(target, ["merge-base", "--is-ancestor", starter, main], null, ct)).Exit != 0)
            throw new DemoGitHubReset.Blocked("The pinned starter is not an ancestor of the demo's main branch.");

        // The reset must remain buildable with the existing offline preview and runner images.
        var template = ReadTemplate();
        foreach (var path in new[] { "api/DishRating.Api.csproj", "web/package.json", "web/package-lock.json", "web/vite.config.js", "web/src/dishes.test.js" })
        {
            var blob = await ResetGit(target, ["show", $"{starter}:{path}"], null, ct, template[path].Length + 16);
            if (blob.Exit != 0 || blob.Output.ReplaceLineEndings("\n") != template[path].Trim())
                throw new DemoGitHubReset.Blocked("The pinned starter does not match the supported DishRating build profile.");
        }

        var tree = await BuildGitTree(starter, new() { ["web/src/main.jsx"] = EmptyHomepage + "\n" },
            (args, input, limit) => ResetGit(target, args, input, ct, limit));
        var currentTree = await ResetGit(target, ["rev-parse", $"{main}^{{tree}}"], null, ct);
        if (tree is null || currentTree.Exit != 0 || !GitHubRepoReader.ValidCommit(currentTree.Output))
            throw new DemoGitHubReset.Blocked("Prism could not verify the exact reset tree.");
        return new(main, starter, tree, tree != currentTree.Output);
    }

    /// <summary>Appends a normal commit whose only parent is the reviewed main SHA, then verifies the published ref.</summary>
    internal async Task<string> RestoreDemoBaseline(Guid projectId, string repository, DemoBaselineReview review, CancellationToken ct)
    {
        var target = await ResetTarget(projectId, repository, ct);
        if (await ReadResetMain(target, ct) != review.Main)
            throw new DemoGitHubReset.Blocked("GitHub main advanced after review. Open a new review before restoring it.");
        if (!review.ChangesMain) return review.Main;

        var commit = await ResetGit(target, ["commit-tree", review.Tree, "-p", review.Main, "-m", "Restore DishRating demo starter and empty homepage"], null, ct);
        if (commit.Exit != 0 || !GitHubRepoReader.ValidCommit(commit.Output))
            throw new DemoGitHubReset.Blocked("Prism could not create the demo restore commit.");
        // No forced update: a concurrent advance will reject this non-fast-forward push.
        await ResetGit(target, ["push", "--porcelain", "--no-follow-tags", ResetRemote(target), $"{commit.Output}:{MainRef}"], null, ct);
        if (await ReadResetMain(target, ct) != commit.Output)
            throw new DemoGitHubReset.Blocked("GitHub did not confirm the restore commit on main. No local work was cleared. Open a new review.");
        return commit.Output;
    }

    /// <summary>Reads the single main ref, never accepting an unverified or missing revision.</summary>
    internal async Task<string> ReadDemoMain(Guid projectId, string repository, CancellationToken ct) =>
        await ReadResetMain(await ResetTarget(projectId, repository, ct), ct);

    private async Task<(string Git, string Directory, string Repository)> ResetTarget(Guid projectId, string repository, CancellationToken ct)
    {
        if (Target(projectId, repository, feature: true) is not { } target || !await CheckOrigin(target, ct))
            throw new DemoGitHubReset.Blocked("The dedicated demo checkout could not be verified.");
        return target;
    }

    private static async Task<string> ReadResetMain((string Git, string Directory, string Repository) target, CancellationToken ct)
    {
        var result = await ResetGit(target, ["ls-remote", "--exit-code", ResetRemote(target), MainRef], null, ct);
        if (result.Exit != 0 || result.Output.Split('\t') is not [var sha, MainRef] || !GitHubRepoReader.ValidCommit(sha))
            throw new DemoGitHubReset.Blocked("GitHub main could not be verified.");
        return sha;
    }

    private static string ResetRemote((string Git, string Directory, string Repository) target) => $"https://github.com/{target.Repository}.git";

    private static Task<CommandResult> ResetGit((string Git, string Directory, string Repository) target, string[] args, string? input,
        CancellationToken ct, int outputLimit = 512) => Run(target.Git,
        ["-C", target.Directory, "-c", "user.name=Prism", "-c", "user.email=prism@localhost", "-c", "commit.gpgsign=false",
            "-c", "core.hooksPath=/dev/null", "-c", "http.followRedirects=false", "-c", "protocol.allow=never", "-c", "protocol.https.allow=always", .. args],
        input, ct, outputLimit, utf8: true, nonInteractiveGit: true);

    internal sealed record DemoBaselineReview(string Main, string Starter, string Tree, bool ChangesMain);
}
