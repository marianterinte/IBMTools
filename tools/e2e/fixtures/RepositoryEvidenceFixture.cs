// Registered only in the disposable E2E build. No outbound HTTP.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

internal sealed class RepositoryEvidenceFixture : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        var prefix = "/repos/fixture/catalog";
        if (request.Method != HttpMethod.Get || request.RequestUri.Host != "api.github.com" || !path.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected repository fixture request.");
        var evidencePath = Path.Combine(Environment.GetEnvironmentVariable("PRISM_CHAIN_STORAGE")!, "repository-evidence.json");
        if (!File.Exists(evidencePath)) return new(HttpStatusCode.NotFound);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(evidencePath, ct));
        var head = json.RootElement.GetProperty("head").GetString()!;
        var basis = json.RootElement.GetProperty("base").GetString()!;
        object? result = path[prefix.Length..] switch
        {
            "" => new { full_name = "fixture/catalog", default_branch = "trunk" },
            "/branches/trunk" => new { name = "trunk", commit = new { sha = basis } },
            "/pulls/7" => new { number = 7, title = "Search products", node_id = "P_7", state = "open", created_at = DateTimeOffset.UtcNow,
                head = new { sha = head }, @base = new { @ref = "trunk", sha = basis, repo = new { node_id = "R_1", full_name = "fixture/catalog" } } },
            var checks when checks == $"/commits/{head}/check-runs" => new { total_count = 1, check_runs = new[] {
                new { id = 11, name = "catalog-search", head_sha = head, app = new { id = 12 }, status = "completed", conclusion = "success" } } },
            _ => null,
        };
        return result is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
    }
}
