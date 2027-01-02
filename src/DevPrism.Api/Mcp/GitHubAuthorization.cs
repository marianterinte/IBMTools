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
    private ConnectionObservation? observation;
    private SetupGrant? repositoryGrant;
    private DeleteGrant? deletionGrant;
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal SemaphoreSlim VerificationGate { get; } = new(1, 1);
    internal McpSessionState.AccessToken? Token => Volatile.Read(ref signedIn) is { } token && token.ExpiresAt > clock.GetUtcNow() ? token : null;
    internal McpSessionState.AccessToken? RepositoryGrant => CurrentSetupGrant?.Token;

    private SetupGrant? CurrentSetupGrant => Volatile.Read(ref repositoryGrant) is { } grant && grant.Token.ExpiresAt > clock.GetUtcNow() ? grant : null;

    internal McpSessionState.AccessToken? SetupGrantFor(string owner) => CurrentSetupGrant is { } grant
        && string.Equals(grant.Owner, owner, StringComparison.OrdinalIgnoreCase) ? grant.Token : null;

    internal void Clear()
    {
        pending = null;
        Volatile.Write(ref repositoryGrant, null);
        Volatile.Write(ref deletionGrant, null);
        ForgetToken();
    }

    internal void ForgetToken()
    {
        Volatile.Write(ref signedIn, null);
        Volatile.Write(ref observation, null);
        store.Clear();
    }

    internal ConnectionObservation? Observation(McpSessionState.AccessToken token) =>
        Volatile.Read(ref observation) is { } value && ReferenceEquals(value.Token, token) ? value : null;

    /// <summary>Discards results for replaced grants and keeps a newer provider observation.</summary>
    internal void Observe(McpSessionState.AccessToken token, string state, DateTimeOffset startedAt)
    {
        while (ReferenceEquals(Token, token))
        {
            var current = Volatile.Read(ref observation);
            if (current is not null && ReferenceEquals(current.Token, token) && current.StartedAt > startedAt) return;
            var next = new ConnectionObservation(token, state, startedAt, clock.GetUtcNow());
            if (ReferenceEquals(Interlocked.CompareExchange(ref observation, next, current), current)) return;
        }
    }

    internal (string Url, string State) Start(Guid? projectId, bool writeProjects, bool createRepository = false, Guid? cleanupActor = null,
        Guid? publicationFeature = null, bool returnToTeamReview = false, bool returnToWizard = false, bool returnToSetup = false, bool returnToCode = false,
        string? previewAction = null, bool returnToConnections = false, bool returnToSuggestions = false)
    {
        var credential = credentials.Current ?? throw new InvalidOperationException();
        var state = RandomValue();
        var verifier = RandomValue();
        pending = new(state, verifier, projectId, clock.GetUtcNow().AddMinutes(10), writeProjects, createRepository, cleanupActor, publicationFeature,
            returnToTeamReview, returnToWizard, returnToSetup, returnToCode, previewAction, returnToConnections, returnToSuggestions);
        return (QueryHelpers.AddQueryString(AuthorizeUrl, new Dictionary<string, string?>
        {
            ["client_id"] = credential.ClientId, ["redirect_uri"] = Redirect,
            ["scope"] = cleanupActor is not null ? "repo project delete_repo" : createRepository ? "repo project" : writeProjects ? "project" : Scope,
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
        // GitHub may include the existing Projects scope when the user adds repository access.
        if (attempt.CleanupActor is not null)
        {
            if (scopes is null || !scopes.Contains("repo") || !scopes.Contains("project") || !scopes.Contains("delete_repo")) return null;
        }
        else if (attempt.CreateRepository)
        {
            if (scopes is null || !scopes.Contains("repo") || !scopes.Contains("project")
                || scopes.Any(scope => scope is not ("repo" or "project" or Scope))) return null;
        }
        else if (attempt.WriteProjects ? scopes is not ["project"] : scopes is not [Scope]) return null;
        // GitHub OAuth apps can issue non-expiring tokens. Use a local lease without extending a provider expiry.
        var lifetime = attempt.CleanupActor is not null ? 10 * 60 : attempt.CreateRepository ? 30 * 60 : 30 * 24 * 60 * 60;
        if (McpJson.Property(root, "expires_in", out var duration))
        {
            if (duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out var seconds) || seconds <= 0) return null;
            lifetime = Math.Min(lifetime, seconds);
        }
        return new(token, clock.GetUtcNow().AddSeconds(lifetime), attempt.WriteProjects || attempt.CreateRepository || attempt.CleanupActor is not null);
    }

    internal void Accept(McpSessionState.AccessToken token)
    {
        if (credentials.Current is { } app) store.Save(app, token);
        Volatile.Write(ref signedIn, token);
        Observe(token, "Connected", clock.GetUtcNow());
    }

    private static bool Matches(string? value, string expected) => value?.Length == expected.Length
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.ASCII.GetBytes(expected));
    private static string RandomValue() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    /// <summary>Keeps broader repository authorization in memory, separately from board access.</summary>
    internal void AcceptRepository(McpSessionState.AccessToken token, string owner) => Volatile.Write(ref repositoryGrant, new SetupGrant(token, owner));

    internal void ForgetRepository(McpSessionState.AccessToken rejected)
    {
        if (Volatile.Read(ref repositoryGrant) is { } saved && saved.Token == rejected)
            Interlocked.CompareExchange(ref repositoryGrant, null, saved);
    }

    private sealed record SetupGrant(McpSessionState.AccessToken Token, string Owner);
    internal sealed record ConnectionObservation(McpSessionState.AccessToken Token, string State, DateTimeOffset StartedAt, DateTimeOffset CheckedAt);
    internal void AcceptDeletion(Guid project, Guid actor, string owner, McpSessionState.AccessToken token) =>
        Volatile.Write(ref deletionGrant, new(project, actor, owner, token));

    internal McpSessionState.AccessToken? DeletionGrant(Guid project, Guid actor, string owner) =>
        Volatile.Read(ref deletionGrant) is { } grant && grant.Project == project && grant.Actor == actor
        && string.Equals(grant.Owner, owner, StringComparison.OrdinalIgnoreCase) && grant.Token.ExpiresAt > clock.GetUtcNow() ? grant.Token : null;

    private sealed record DeleteGrant(Guid Project, Guid Actor, string Owner, McpSessionState.AccessToken Token);
    internal sealed record Attempt(string State, string Verifier, Guid? ProjectId, DateTimeOffset ExpiresAt, bool WriteProjects, bool CreateRepository,
        Guid? CleanupActor, Guid? PublicationFeature = null, bool ReturnToTeamReview = false, bool ReturnToWizard = false, bool ReturnToSetup = false,
        bool ReturnToCode = false, string? PreviewAction = null, bool ReturnToConnections = false, bool ReturnToSuggestions = false);
}
