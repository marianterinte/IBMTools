// ADR-42. Creates and verifies a private repository in the approved personal GitHub account.
namespace DevPrism.Api.Mcp;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DevPrism.Api.Projects;

internal static partial class GitHubRepositoryProvisioning
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 128 * 1024 };

    internal static async Task<string?> Owner(McpSessionState.AccessToken grant, CancellationToken ct)
        => (await Account(grant, ct))?.Login;

    internal sealed record GitHubAccount(string Login, string NodeId);

    internal static async Task<GitHubAccount?> Account(McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var (_, user) = await Send(HttpMethod.Get, "/user", grant, null, ct);
        var login = McpJson.Text(user, "login");
        return login is not null && GitHubRepoRef.Parse(login + "/prism") == login + "/prism"
            && McpJson.Text(user, "node_id") is { Length: > 0 and <= 256 } id ? new(login, id) : null;
    }

    /// <summary>Uses a durable marker to distinguish this request from any pre-existing repo with the same name.</summary>
    internal static async Task<string?> Verify(string repository, Guid operation, McpSessionState.AccessToken grant, CancellationToken ct)
        => await VerifiedNode(repository, operation, grant, ct) is not null ? repository : null;

    internal static async Task<string?> VerifiedNode(string repository, Guid operation, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var (status, data) = await Send(HttpMethod.Get, "/repos/" + repository, grant, null, ct);
        return status == HttpStatusCode.OK && Matches(data, repository, operation)
            && McpJson.Text(data, "node_id") is { Length: > 0 and <= 256 } id ? id : null;
    }

    internal static async Task<bool> Create(string repository, Guid operation, McpSessionState.AccessToken grant, CancellationToken ct)
    {
        var (status, _) = await Send(HttpMethod.Post, "/user/repos", grant,
            new { name = repository.Split('/')[1], description = Marker(operation), @private = true, auto_init = true }, ct);
        return status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity or HttpStatusCode.TooManyRequests;
    }

    private static string Marker(Guid operation) => $"Created by Prism ({operation:D})";

    internal static bool Matches(JsonElement value, string repository, Guid operation) =>
        string.Equals(McpJson.Text(value, "full_name"), repository, StringComparison.OrdinalIgnoreCase)
        && McpJson.Text(value, "description") == Marker(operation)
        && McpJson.Property(value, "private", out var visibility) && visibility.ValueKind == JsonValueKind.True;

    private static async Task<(HttpStatusCode Status, JsonElement Data)> Send(HttpMethod method, string route,
        McpSessionState.AccessToken grant, object? body, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(method, "https://api.github.com" + route);
            request.Headers.UserAgent.ParseAdd("DevPrism/1.0");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant.Value);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode || method != HttpMethod.Get) return (response.StatusCode, default);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return (response.StatusCode, json.RootElement.Clone());
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (OperationCanceledException or HttpRequestException or JsonException))
        { return (0, default); }
    }
}
