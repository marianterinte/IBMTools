// ADR-42. Synthetic provider transport, copied only into a disposable E2E build.
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

internal sealed class ManagedDeliveryProvider : HttpMessageHandler
{
    private const string Owner = "prism-fixture";
    private const string Lease = "managed-delivery-fixture-only";
    private const string BoardLease = "board-read-fixture-only";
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
        internal string? IssueTitle { get; set; }
        internal string? IssueBody { get; set; }
        internal string? BoardStatus { get; set; }
        internal string ExternalStatus { get; set; } = "In Review";
        internal bool LostAddResponse { get; set; }
        internal bool IssueOnBoard { get; set; }
        internal string? PullTitle { get; set; }
        internal string? PullBranch { get; set; }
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
            if (!form.Contains("client_id=managed-fixture-client", StringComparison.Ordinal)) return Response(HttpStatusCode.Forbidden);
            if (form.Contains("code=fixture-board-consent&", StringComparison.Ordinal))
                return Response(HttpStatusCode.OK, new { access_token = BoardLease, token_type = "bearer", scope = "read:project" });
            if (!form.Contains("code=fixture-consent&", StringComparison.Ordinal)) return Response(HttpStatusCode.Forbidden);
            return Response(HttpStatusCode.OK, new { access_token = Lease, token_type = "bearer", scope = "repo,project" });
        }
        if (url.Host == "api.githubcopilot.com" && url.AbsolutePath == "/mcp/x/projects" && request.Headers.Authorization?.Parameter == Lease)
        {
            if (request.Content is null) return Response(HttpStatusCode.MethodNotAllowed);
            using var message = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            lock (Gate) return Mcp(message.RootElement);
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
            if (url.AbsolutePath.Split('/') is ["", "repos", Owner, var repositorySlug, .. var path]
                && Repositories.TryGetValue(repositorySlug, out var found)) return Repository(found, path, request.Method, input?.RootElement);
            if (url.AbsolutePath == "/graphql" && input is not null) return Graph(input.RootElement);
            return Response(HttpStatusCode.NotFound);
        }
    }

    internal static GitHubProjectsRemote.Observation ReadBoard(McpSessionState.AccessToken token, GitHubProjectRef? project)
    {
        if (token.Value is not (Lease or BoardLease)) return new("AccessDenied");
        if (project is null) return new("Connected");
        if (project is not { Owner: Owner, OwnerType: "user" }) return new("AccessDenied");
        lock (Gate)
        {
            var repo = Repositories.Values.SingleOrDefault(item => item.Number == project.Number && item.Board is not null);
            if (repo is null) return new("BoardNotAccessible");
            var cards = new List<GitHubProjectsRemote.Card>();
            if (repo.IssueOnBoard && repo.IssueTitle is { } title)
                cards.Add(new("1001", title, repo.BoardStatus, "Issue", $"https://github.com/{repo.FullName}/issues/1", false));
            if (repo.Slug is "managed-resume" or "managed-adjustment")
                cards.Add(new("1002", "Created in GitHub", repo.ExternalStatus, "Issue", $"https://github.com/{repo.FullName}/issues/3", false));
            if (repo.Slug == "managed-resume")
            {
                cards.Add(new("1003", "Pull request only", "In Review", "PullRequest", $"https://github.com/{repo.FullName}/pull/2", false));
                cards.Add(new("1004", "Draft card only", "Todo", "DraftIssue", null, false));
            }
            return new("Connected", new(repo.Board!, project.Url, ["Todo", "In Review", "Done"], cards, false));
        }
    }

    private static HttpResponseMessage Mcp(JsonElement input)
    {
        if (!input.TryGetProperty("id", out var id)) return new(HttpStatusCode.Accepted);
        HttpResponseMessage Reply(object result) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }), System.Text.Encoding.UTF8, "application/json"),
        };
        object Tool(string name, string parameters) => new
        {
            name, inputSchema = new { type = "object", properties = parameters.Split(' ').ToDictionary(key => key, _ => new { }) },
        };
        const string common = "method owner owner_type project_number ";
        object Content(object data) => new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(data) } } };
        switch (input.GetProperty("method").GetString())
        {
            case "initialize":
                return Reply(new { protocolVersion = "2025-11-25", capabilities = new { tools = new { } }, serverInfo = new { name = "fixture", version = "1" } });
            case "tools/list":
                return Reply(new { tools = new[] { Tool("projects_get", common + "item_id fields"), Tool("projects_list", common + "perPage after"),
                    Tool("projects_write", common + "item_id item_type item_owner item_repo issue_number updated_field") } });
            case "tools/call": break;
            default: return Response(HttpStatusCode.BadRequest);
        }
        var call = input.GetProperty("params");
        var args = call.GetProperty("arguments");
        var number = args.GetProperty("project_number").GetInt32();
        if (args.GetProperty("owner").GetString() != Owner || args.GetProperty("owner_type").GetString() != "user"
            || Repositories.Values.SingleOrDefault(repo => repo.Number == number && repo.Board is not null) is not { } repo)
            return Response(HttpStatusCode.NotFound);
        object Item(long itemId) => new
        {
            id = itemId, content_type = "Issue", content = new { title = itemId == 1001 ? repo.IssueTitle : "Created in GitHub",
                html_url = $"https://github.com/{repo.FullName}/issues/{(itemId == 1001 ? 1 : 3)}" },
            fields = new[] { new { id = 101, value = itemId == 1001 ? repo.BoardStatus : repo.ExternalStatus } },
        };
        bool Known(long itemId) => itemId == 1001 && repo.IssueOnBoard || itemId == 1002 && repo.Slug is "managed-resume" or "managed-adjustment";
        switch ((call.GetProperty("name").GetString(), args.GetProperty("method").GetString()))
        {
            case ("projects_get", "get_project"):
                return Reply(Content(new { number, owner = new { login = Owner }, title = repo.Board }));
            case ("projects_list", "list_project_fields"):
                return Reply(Content(new { fields = new[] { new { id = 101, name = "Status", data_type = "single_select",
                    options = new[] { new { id = "todo", name = "Todo" }, new { id = "done", name = "Done" } } } }, pageInfo = new { hasNextPage = false } }));
            case ("projects_write", "add_project_item") when args.GetProperty("item_type").GetString() == "issue"
                && args.GetProperty("item_owner").GetString() == Owner && args.GetProperty("item_repo").GetString() == repo.Slug
                && args.GetProperty("issue_number").GetInt32() == 1 && repo.IssueTitle is not null:
                repo.IssueOnBoard = true;
                if (repo.Slug == "managed-resume" && !repo.LostAddResponse)
                {
                    repo.LostAddResponse = true;
                    return Response(HttpStatusCode.BadGateway);
                }
                return Reply(Content(new { item_id = 1001 }));
            case ("projects_get", "get_project_item") when args.GetProperty("item_id").GetInt64() is var itemId && Known(itemId):
                return Reply(Content(Item(itemId)));
            case ("projects_write", "update_project_item") when args.GetProperty("item_id").GetInt64() is var idToUpdate && Known(idToUpdate):
                var field = args.GetProperty("updated_field");
                var value = field.GetProperty("value").GetString();
                if (field.GetProperty("name").GetString() != "Status" || value is not ("Todo" or "Done")) return Response(HttpStatusCode.BadRequest);
                if (idToUpdate == 1001) repo.BoardStatus = value; else repo.ExternalStatus = value;
                return Reply(Content(new { method = "update_project_item", item = Item(idToUpdate) }));
            default:
                return Response(HttpStatusCode.BadRequest);
        }
    }

    private static HttpResponseMessage Repository(Repo repo, string[] path, HttpMethod method, JsonElement? input)
    {
        const int issue = 1;
        const int pull = 2;
        if (method == HttpMethod.Get && path.Length == 0)
            return Response(HttpStatusCode.OK, new { full_name = repo.FullName, node_id = repo.Node, description = repo.Marker, @private = true });

        object Issue() => new { number = issue, node_id = $"fixture-issue-{repo.Number}", title = repo.IssueTitle,
            body = repo.IssueBody, state = "open", html_url = $"https://github.com/{repo.FullName}/issues/{issue}" };
        if (path is ["issues"])
        {
            if (method == HttpMethod.Get) return Response(HttpStatusCode.OK, repo.IssueTitle is null ? [] : new[] { Issue() });
            if (method == HttpMethod.Post && repo.IssueTitle is null && input is { } value)
            {
                repo.IssueTitle = value.GetProperty("title").GetString();
                repo.IssueBody = value.GetProperty("body").GetString();
                return Response(HttpStatusCode.Created, Issue());
            }
        }

        if (path is ["issues", "1"] && method == HttpMethod.Get && repo.IssueTitle is not null)
            return Response(HttpStatusCode.OK, Issue());
        if (path is ["issues", "3"] && method == HttpMethod.Get && repo.Slug == "managed-adjustment")
            return Response(HttpStatusCode.OK, new { number = 3, node_id = $"fixture-existing-issue-{repo.Number}",
                title = "Created in GitHub", state = "open", html_url = $"https://github.com/{repo.FullName}/issues/3" });

        object Pull()
        {
            var bare = new Uri(Remote(repo.FullName)).LocalPath;
            var repository = new { full_name = repo.FullName };
            return new { number = pull, title = repo.PullTitle, state = "open", draft = false, merged = false, mergeable = true,
                head = new { repo = repository, @ref = repo.PullBranch, sha = Git(bare, "rev-parse", "refs/heads/" + repo.PullBranch) },
                @base = new { repo = repository, @ref = "main", sha = Git(bare, "rev-parse", "refs/heads/main") } };
        }
        if (path is ["pulls"])
        {
            if (method == HttpMethod.Get) return Response(HttpStatusCode.OK, repo.PullBranch is null ? [] : new[] { Pull() });
            if (method == HttpMethod.Post && repo.PullBranch is null && input is { } value)
            {
                repo.PullBranch = value.GetProperty("head").GetString();
                repo.PullTitle = value.GetProperty("title").GetString();
                return Response(HttpStatusCode.Created, Pull());
            }
        }
        if (path is ["pulls", "2"] && method == HttpMethod.Get && repo.PullBranch is not null) return Response(HttpStatusCode.OK, Pull());
        return Response(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Graph(JsonElement input)
    {
        var query = input.GetProperty("query").GetString()!;
        var variables = input.GetProperty("variables");
        if (query.Contains("viewerCanUpdate", StringComparison.Ordinal) && variables.TryGetProperty("number", out var boardNumber)
            && Repositories.Values.SingleOrDefault(item => item.Number == boardNumber.GetInt32()) is { Board: not null } boardRepo)
            return Response(HttpStatusCode.OK, new { data = new { user = new { projectV2 = new {
                id = $"fixture-board-{boardRepo.Number}", viewerCanUpdate = true, field = new { id = "status",
                    options = new[] { new { id = "todo", name = "Todo" }, new { id = "done", name = "Done" } } }
            } } } });
        if (query.Contains("addProjectV2ItemById", StringComparison.Ordinal)
            && Repositories.Values.SingleOrDefault(item => $"fixture-board-{item.Number}" == variables.GetProperty("project").GetString()) is { IssueTitle: not null } withIssue
            && variables.GetProperty("issue").GetString() == $"fixture-issue-{withIssue.Number}")
        {
            withIssue.IssueOnBoard = true;
            return Response(HttpStatusCode.OK, new { data = new { addProjectV2ItemById = new { item = new { id = $"fixture-card-{withIssue.Number}" } } } });
        }
        if (variables.TryGetProperty("item", out var itemId) && Repositories.Values.SingleOrDefault(item => item.IssueOnBoard
            && $"fixture-card-{item.Number}" == itemId.GetString()) is { } card)
        {
            if (!query.Contains("updateProjectV2ItemFieldValue", StringComparison.Ordinal))
                return Response(HttpStatusCode.OK, new { data = new { node = new { fieldValueByName = new { name = card.BoardStatus } } } });
            card.BoardStatus = variables.GetProperty("option").GetString() == "done" ? "Done" : "Todo";
            return Response(HttpStatusCode.OK, new { data = new { updateProjectV2ItemFieldValue = new {
                projectV2Item = new { id = itemId.GetString(), fieldValueByName = new { name = card.BoardStatus } }
            } } });
        }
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

    private static string Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("PRISM_MANAGED_GIT")!)
        { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "NUL";
        foreach (var arg in new[] { "-c", "user.name=Prism fixture", "-c", "user.email=fixture@localhost", "-c", "core.autocrlf=false", "-c", "commit.gpgsign=false" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(10000) || process.ExitCode != 0) throw new InvalidOperationException("Could not prepare fixture Git: " + error);
        return output.GetAwaiter().GetResult().Trim();
    }

    private static HttpResponseMessage Response(HttpStatusCode status, object? body = null) => new(status)
        { Content = JsonContent.Create(body ?? new { }) };
}
