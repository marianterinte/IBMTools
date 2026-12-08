namespace DevPrism.Api.Mcp;

using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevPrism.Api.Local;
using Microsoft.AspNetCore.WebUtilities;

/// <summary>Single-workstation OAuth session. The pending PKCE verifier remains in memory.</summary>
internal sealed class GitHubAuthorization(GitHubCredentials credentials, TimeProvider clock, GitHubSessionStore store)
{
    internal const string Callback = "/oauth/mcp/github";
    internal const string Redirect = LocalWorkspace.Origin + Callback;
    internal const string Cookie = "devprism-github-oauth";
    private const string AuthorizeUrl = "https://github.com/login/oauth/authorize";
    private const string TokenUrl = "https://github.com/login/oauth/access_token";
    private const string Scope = "read:project";

    private Attempt? pending;
    private McpSessionState.AccessToken? signedIn = store.Load(credentials.Current, clock.GetUtcNow());
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal McpSessionState.AccessToken? Token => Volatile.Read(ref signedIn) is { } token && token.ExpiresAt > clock.GetUtcNow() ? token : null;

    internal void Clear()
    {
        pending = null;
        ForgetToken();
    }

    internal void ForgetToken()
    {
        Volatile.Write(ref signedIn, null);
        store.Clear();
    }

    internal (string Url, string State) Start(Guid? projectId, bool writeProjects)
    {
        var credential = credentials.Current ?? throw new InvalidOperationException();
        var state = RandomValue();
        var verifier = RandomValue();
        pending = new(state, verifier, projectId, clock.GetUtcNow().AddMinutes(10), writeProjects);
        return (QueryHelpers.AddQueryString(AuthorizeUrl, new Dictionary<string, string?>
        {
            ["client_id"] = credential.ClientId, ["redirect_uri"] = Redirect, ["scope"] = writeProjects ? "project" : Scope,
            ["state"] = state, ["response_type"] = "code",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
        }), state);
    }

    internal Attempt? Take(string? state, string? browserState)
    {
        if (pending is not { } attempt || attempt.ExpiresAt <= clock.GetUtcNow()
            || !Matches(state, attempt.State) || !Matches(browserState, attempt.State)) return null;
        pending = null;
        return attempt;
    }

    internal async Task<McpSessionState.AccessToken?> Exchange(string code, Attempt attempt, CancellationToken ct)
    {
        if (credentials.Current is not { } credential || code is not { Length: > 0 and <= 4096 }
            || code.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))) return null;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(15) };
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = credential.ClientId, ["client_secret"] = credential.Secret, ["code"] = code,
                ["redirect_uri"] = Redirect, ["code_verifier"] = attempt.Verifier, ["grant_type"] = "authorization_code",
            }),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > 32_768) return null;
        await using var body = new McpBoundedStream(await response.Content.ReadAsStreamAsync(ct), 32_768);
        using var document = await JsonDocument.ParseAsync(body, cancellationToken: ct);
        var root = document.RootElement;
        if (!string.Equals(McpJson.Text(root, "token_type"), "bearer", StringComparison.OrdinalIgnoreCase)
            || McpJson.Text(root, "access_token") is not { Length: > 0 and <= 4096 } token
            || token.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))) return null;
        var scopes = McpJson.Text(root, "scope")?.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (attempt.WriteProjects ? scopes is not ["project"] : scopes is not [Scope]) return null;
        // GitHub OAuth apps can issue non-expiring tokens. Use a local lease without extending a provider expiry.
        var lifetime = 30 * 24 * 60 * 60;
        if (McpJson.Property(root, "expires_in", out var duration))
        {
            if (duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out var seconds) || seconds <= 0) return null;
            lifetime = Math.Min(lifetime, seconds);
        }
        return new(token, clock.GetUtcNow().AddSeconds(lifetime), attempt.WriteProjects);
    }

    internal void Accept(McpSessionState.AccessToken token)
    {
        if (credentials.Current is { } app) store.Save(app, token);
        Volatile.Write(ref signedIn, token);
    }

    private static bool Matches(string? value, string expected) => value?.Length == expected.Length
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.ASCII.GetBytes(expected));
    private static string RandomValue() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    internal sealed record Attempt(string State, string Verifier, Guid? ProjectId, DateTimeOffset ExpiresAt, bool WriteProjects);
}
