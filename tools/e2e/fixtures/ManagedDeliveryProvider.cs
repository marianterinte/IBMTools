// ADR-42. Synthetic provider transport, copied only into a disposable E2E build.
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

internal sealed class ManagedDeliveryProvider : HttpMessageHandler
{
    private const string Owner = "prism-fixture";
    private const string Lease = "managed-delivery-fixture-only";
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Repo> Repositories = new(StringComparer.Ordinal);
    private static int nextBoard;
    private static string Scope => Environment.GetEnvironmentVariable("PRISM_MANAGED_DISPOSABLE") is "1"
        && Environment.GetEnvironmentVariable("PRISM_MANAGED_STORAGE") is { } root && Path.IsPathFullyQualified(root)
        ? root : throw new InvalidOperationException("A disposable fixture scope is required.");

    private sealed record Repo(string Slug, string Marker, int Number)
    {
        internal string FullName => $"{Owner}/{Slug}";
        internal string Node => $"fixture-repository-{Number}";
        internal string? Board { get; set; }
    }

    /// <summary>Maps only the synthetic owner and a canonical slug to a local bare repository.</summary>
    internal static string Remote(string repository)
    {
        var parts = repository.Split('/');
        if (parts is not [Owner, var slug] || slug.Length is < 1 or > 80 || slug.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new InvalidOperationException("Non-fixture repository rejected.");
        return new Uri(Path.Combine(Scope, "remotes", slug + ".git")).AbsoluteUri;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!;
        if (url.Host == "github.com" && url.AbsolutePath == "/login/oauth/access_token")
        {
            var form = await request.Content!.ReadAsStringAsync(ct);
            if (!form.Contains("client_id=managed-fixture-client", StringComparison.Ordinal)
                || !form.Contains("code=fixture-consent", StringComparison.Ordinal)) return Response(HttpStatusCode.Forbidden);
            return Response(HttpStatusCode.OK, new { access_token = Lease, token_type = "bearer", scope = "repo,project" });
        }
        if (url.Host != "api.github.com" || request.Headers.Authorization?.Parameter != Lease)
            return Response(HttpStatusCode.Forbidden);
        using var input = request.Content is null ? null : JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct));
        lock (Gate)
        {
            if (url.AbsolutePath == "/user" && request.Method == HttpMethod.Get)
                return Response(HttpStatusCode.OK, new { login = Owner, node_id = "fixture-account" });
            if (url.AbsolutePath == "/user/repos" && request.Method == HttpMethod.Post && input is not null)
            {
                var data = input.RootElement;
                var slug = data.GetProperty("name").GetString()!;
                var marker = data.GetProperty("description").GetString()!;
                if (Repositories.ContainsKey(slug) || !data.GetProperty("private").GetBoolean() || !data.GetProperty("auto_init").GetBoolean())
                    return Response(HttpStatusCode.UnprocessableEntity);
                var repo = new Repo(slug, marker, ++nextBoard);
                Seed(repo);
                Repositories.Add(slug, repo);
                return Response(HttpStatusCode.Created);
            }
            if (url.AbsolutePath.StartsWith($"/repos/{Owner}/", StringComparison.Ordinal) && request.Method == HttpMethod.Get
                && Repositories.TryGetValue(url.AbsolutePath.Split('/')[^1], out var found))
                return Response(HttpStatusCode.OK, new { full_name = found.FullName, node_id = found.Node, description = found.Marker, @private = true });
            if (url.AbsolutePath == "/graphql" && input is not null) return Graph(input.RootElement);
            return Response(HttpStatusCode.NotFound);
        }
    }

    private static HttpResponseMessage Graph(JsonElement input)
    {
        var query = input.GetProperty("query").GetString()!;
        var variables = input.GetProperty("variables");
        if (query.Contains("createProjectV2(input:", StringComparison.Ordinal))
        {
            var args = variables.GetProperty("input");
            var repo = Repositories.Values.Single(item => item.Node == args.GetProperty("repositoryId").GetString());
            repo.Board = args.GetProperty("title").GetString();
            return Response(HttpStatusCode.OK, new { data = new { createProjectV2 = new { projectV2 = Board(repo) } } });
        }
        if (query.Contains("repository(owner:", StringComparison.Ordinal)
            && Repositories.TryGetValue(variables.GetProperty("name").GetString()!, out var selected))
            return Response(HttpStatusCode.OK, new { data = new { viewer = new { login = Owner }, repository = new
            {
                nameWithOwner = selected.FullName, isPrivate = true,
                projectsV2 = new { pageInfo = new { hasNextPage = false }, nodes = selected.Board is null ? Array.Empty<object>() : new[] { Board(selected) } },
            } } });
        return Response(HttpStatusCode.NotFound);
    }

    private static object Board(Repo repo) => new
    {
        id = $"fixture-board-{repo.Number}", title = repo.Board, url = $"https://github.com/users/{Owner}/projects/{repo.Number}", @public = false, closed = false,
        repositories = new { nodes = new[] { new { nameWithOwner = repo.FullName } } },
        views = new { nodes = new[] { new { layout = "BOARD_LAYOUT", number = 1 } } },
        field = new { id = "status", options = new[] { new { id = "review", name = "In Review", color = "PURPLE", description = "Review" } } },
    };

    private static void Seed(Repo repo)
    {
        var bare = new Uri(Remote(repo.FullName)).LocalPath;
        var seed = Path.Combine(Scope, "seed-" + repo.Slug);
        Directory.CreateDirectory(Path.GetDirectoryName(bare)!);
        Directory.CreateDirectory(seed);
        Git(seed, "init", "--quiet", "--template=", "-b", "main");
        File.WriteAllText(Path.Combine(seed, "README.md"), "# Fixture README\n\nPreserve me.\n");
        if (repo.Slug.EndsWith("-changed", StringComparison.Ordinal)) File.WriteAllText(Path.Combine(seed, "operator.txt"), "Existing operator source\n");
        Git(seed, "add", "--all");
        Git(seed, "commit", "--quiet", "-m", "Initial fixture main");
        Git(seed, "clone", "--quiet", "--bare", "--no-local", "--template=", seed, bare);
        Git(bare, "config", "uploadpack.allowFilter", "true");
    }

    private static void Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("PRISM_MANAGED_GIT")!)
        { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardError = true };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "NUL";
        foreach (var arg in new[] { "-c", "user.name=Prism fixture", "-c", "user.email=fixture@localhost", "-c", "core.autocrlf=false", "-c", "commit.gpgsign=false" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(10000) || process.ExitCode != 0) throw new InvalidOperationException("Could not prepare fixture Git: " + error);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, object? body = null) => new(status)
        { Content = JsonContent.Create(body ?? new { }) };
}
