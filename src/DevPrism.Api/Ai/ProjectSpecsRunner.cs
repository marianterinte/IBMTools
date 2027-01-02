namespace DevPrism.Api.Ai;

using System.Text;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;

internal sealed partial class DotNetReactBootstrap
{
    internal async Task<ProjectChatEndpoints.SpecsCheckResult[]> CheckSpecsCommit(Guid projectId, string repo, string head,
        ProjectRecord? managed, ProjectChatEndpoints.SpecsRevision specs, CancellationToken ct)
    {
        var rules = specs.Document.Rules.Where(rule => rule.Kind == "apiContains").ToArray();
        if (rules.Length == 0) return [];
        ProjectChatEndpoints.SpecsCheckResult[] Unavailable() => rules.Select(rule => new ProjectChatEndpoints.SpecsCheckResult(rule.Title, "Unavailable")).ToArray();
        if (!GitHubRepoReader.ValidCommit(head) || FeaturePodmanPath(managed is not null) is not { } podman) return Unavailable();

        // Re-read the exact saved Git objects, not a working tree or the already-running preview.
        GitHubRepoReader.Observation observed;
        if (managed is not null)
        {
            if (ManagedTarget(projectId, repo, managed) is not { } target) return Unavailable();
            observed = await ReadManagedCommit(managed, target, head, ct);
        }
        else
        {
            if (Target(projectId, repo, feature: true) is not { } target || !await CheckOrigin(target, ct)) return Unavailable();
            var template = ReadTemplate();
            var files = new List<GitHubRepoReader.Excerpt>();
            foreach (var path in template.Keys.Where(path => path.StartsWith("api/", StringComparison.Ordinal)))
            {
                var blob = await RatingCodingPilot.Run(target.Git, ["-C", target.Directory, "cat-file", "blob", head + ":" + path], null,
                    ct, GitHubRepoReader.MaxFileBytes + 1, utf8: true, preserveOutput: true, managedGit: true);
                if (blob.Exit != 0 || blob.Output.Length > GitHubRepoReader.MaxFileBytes) return Unavailable();
                files.Add(new(path, blob.Output));
            }
            observed = new("Ready", head, files.ToArray());
        }
        if (observed is not { Status: "Ready", Excerpts: { } excerpts }) return Unavailable();

        var app = managed is null ? "DishRating.Api" : "Starter.Api";
        var script = new StringBuilder($"""
            cd /work
            export HOME=/work DOTNET_CLI_HOME=/work DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_PROCESSOR_COUNT=2
            dotnet build api/{app}.csproj --nologo -c Release --disable-build-servers -p:NuGetAudit=false >/work/build.log 2>&1
            ASPNETCORE_URLS=http://127.0.0.1:5080 dotnet api/bin/Release/net10.0/{app}.dll >/work/api.log 2>&1 &
            pid=$!
            trap 'kill "$pid" 2>/dev/null || true' EXIT
            for i in 1 2 3 4 5 6 7 8 9 10; do
              if wget -qO /dev/null http://127.0.0.1:5080/api/health 2>/dev/null; then break; fi
              sleep 1
            done
            wget -qO /dev/null http://127.0.0.1:5080/api/health
            """);
        script.Append('\n');
        for (var i = 0; i < rules.Length; i++)
        {
            var rule = rules[i];
            var path = Convert.ToBase64String(Encoding.UTF8.GetBytes(rule.Path!));
            var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes(rule.Contains!));
            script.AppendLine($"path=$(printf '%s' '{path}' | base64 -d)");
            script.AppendLine($"expected=$(printf '%s' '{expected}' | base64 -d)");
            // The pinned SDK ships BusyBox wget. Reject any redirect in its observed HTTP status lines.
            script.AppendLine($"if (ulimit -f 256; timeout 4 wget -Y off -S -O /work/response \"http://127.0.0.1:5080$path\" 2>/work/headers) && " +
                $"grep -Eq 'HTTP/[0-9.]+ 2[0-9][0-9] ' /work/headers && ! grep -Eq 'HTTP/[0-9.]+ 3[0-9][0-9] ' /work/headers && " +
                $"test \"$(wc -c < /work/response)\" -le 131072 && grep -Fq -- \"$expected\" /work/response; then echo 'spec:{i}:Passed'; else echo 'spec:{i}:Failed'; fi");
        }
        var result = await Verify(podman, DotNetImage, excerpts.Where(file => file.Path.StartsWith("api/", StringComparison.Ordinal))
            .Select(file => KeyValuePair.Create(file.Path, file.Text)), script.ToString(), ct);
        if (result.Exit != 0) return Unavailable();
        var statuses = result.Output.Split('\n', StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        return rules.Select((rule, index) => new ProjectChatEndpoints.SpecsCheckResult(rule.Title,
            statuses.Contains($"spec:{index}:Passed") ? "Passed" : statuses.Contains($"spec:{index}:Failed") ? "Failed" : "Unavailable")).ToArray();
    }
}
