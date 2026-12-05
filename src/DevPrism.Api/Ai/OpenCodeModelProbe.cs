// Spec: 09_CHAT_AND_ACTIONS, 12_SECURITY_AND_OPERATIONS and SP-01 in 16_TECH_VALIDATION_AND_REFERENCES.
// IBM Coding Agents OpenCode transport for catalog, synthetic tests and opt-in feature drafting.
namespace DevPrism.Api.Ai;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

/// <summary>Runs explicit, bounded requests against the fixed IBM OpenCode gateway.</summary>
internal sealed partial class OpenCodeModelProbe : IDisposable
{
    internal const string Marker = "PRISM_IBM_TEST_OK";
    private const int MaxResponseBytes = 128 * 1024;
    private const int MaxModelIds = 256;
    private static readonly Uri ChatEndpoint = new("https://api.servicesessentials.ibm.com/v1/chat/completions");
    private static readonly Uri CatalogEndpoint = new("https://api.servicesessentials.ibm.com/v1/models");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private readonly HttpClient http;
    private int running;

    public OpenCodeModelProbe() : this(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
    }) { }

    internal OpenCodeModelProbe(HttpMessageHandler handler) => http = new HttpClient(handler)
    {
        MaxResponseContentBufferSize = MaxResponseBytes,
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <summary>Sends only the saved model ID and a fixed prompt. Never returns or logs provider text or reasoning.</summary>
    internal async Task<Observation> Run(IbmProfiles.Profile profile, CancellationToken ct)
    {
        var state = profile.PrepareTest(out var credential);
        if (credential is null) return new(state);
        using var request = new HttpRequestMessage(HttpMethod.Post, ChatEndpoint)
        {
            Content = JsonContent.Create(new
            {
                model = credential.ModelId,
                messages = new[] { new { role = "user", content = "Reply with only this exact text: " + Marker } },
                stream = false,
                max_tokens = 32,
            }),
        };
        var result = await Send(request, credential.ApiKey, static root =>
        {
            if (!Property(root, "choices", out var choices) || choices.ValueKind != JsonValueKind.Array)
                return new Observation(TestState.InvalidResponse);
            if (choices.GetArrayLength() == 0 || !Property(choices[0], "message", out var message)
                || !Property(message, "content", out var content) || content.ValueKind != JsonValueKind.String
                || content.GetString() is not { } text || string.IsNullOrWhiteSpace(text))
                return new Observation(TestState.NoAssistantText);
            Property(root, "usage", out var usage);
            return new Observation(text.Trim() == Marker ? TestState.Succeeded : TestState.MarkerMismatch,
                InputTokens: Tokens(usage, "prompt_tokens"), OutputTokens: Tokens(usage, "completion_tokens"));
        }, ct);
        return (result.Value ?? new Observation(result.Failure)) with { ElapsedMs = result.ElapsedMs };
    }

    /// <summary>Checks catalog access without sending a model, prompt, or project data. Does not modify local settings.</summary>
    internal async Task<CatalogObservation> Discover(IbmProfiles.Profile profile, string? client, string? draftKey, CancellationToken ct)
    {
        var state = profile.PrepareCatalog(client, draftKey, out var key);
        if (key is null) return new(state, [], false);
        using var request = new HttpRequestMessage(HttpMethod.Get, CatalogEndpoint);
        var result = await Send(request, key, root => ParseCatalog(root, key), ct);
        return result.Value ?? new(result.Failure, [], false);
    }

    /// <summary>Only emits usable, unique IDs; ignores metadata and rejects IDs containing the submitted key.</summary>
    private static CatalogObservation ParseCatalog(JsonElement root, string key)
    {
        if (!Property(root, "data", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return new(TestState.InvalidResponse, [], false);
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
            if (Property(row, "id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { } value
                && IbmProfiles.ValidModel(value) && !value.Contains(key, StringComparison.Ordinal)) ids.Add(value);
        return new(ids.Count == 0 ? TestState.NoModels : TestState.Succeeded, ids.Take(MaxModelIds).ToArray(), ids.Count > MaxModelIds);
    }

    /// <summary>Uses one shared slot, timeout and response limit; never exposes an upstream error body.</summary>
    private async Task<Exchange<T>> Send<T>(HttpRequestMessage request, string key, Func<JsonElement, T> parse, CancellationToken ct) where T : class
    {
        if (Interlocked.Exchange(ref running, 1) != 0) return new(null, TestState.Busy, null);
        var started = Stopwatch.GetTimestamp();
        Exchange<T> Outcome(TestState failure, T? value = null) => new(value, failure, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Deadline);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return Outcome(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => TestState.AuthenticationRejected,
                    HttpStatusCode.Forbidden => TestState.AccessDenied,
                    HttpStatusCode.TooManyRequests => TestState.RateLimited,
                    HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity => TestState.RequestRejected,
                    _ => TestState.ProviderUnavailable,
                });
            }
            if (response.Content.Headers.ContentType?.MediaType is not { } mediaType
                || !string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                return Outcome(TestState.InvalidResponse);
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(body, new JsonDocumentOptions { MaxDepth = 24 }, timeout.Token);
            return Outcome(TestState.Succeeded, parse(document.RootElement));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Outcome(TestState.TimedOut); }
        catch (JsonException) { return Outcome(TestState.InvalidResponse); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        { return Outcome(TestState.TransportFailed); }
        finally { Volatile.Write(ref running, 0); }
    }

    /// <summary>Reads a property without assuming a provider-controlled JSON value is an object.</summary>
    private static bool Property(JsonElement source, string name, out JsonElement result)
    {
        result = default;
        return source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out result);
    }

    /// <summary>Reports usage only when the provider supplies a nonnegative integer.</summary>
    private static int? Tokens(JsonElement source, string name) => Property(source, name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0 ? count : null;

    public void Dispose() => http.Dispose();

    internal enum TestState
    {
        ContractUnverified, StorageUnreadable, KeyRequired, ModelRequired, Ready, Busy, InvalidKey, ReplacementRequired, NoModels,
        Succeeded, MarkerMismatch, AuthenticationRejected, AccessDenied, RateLimited, RequestRejected,
        ProviderUnavailable, InvalidResponse, NoAssistantText, TransportFailed, TimedOut,
        SensitiveInput, NoFeatureDraft, InvalidDraft,
    }

    internal sealed record Observation(TestState State, long? ElapsedMs = null, int? InputTokens = null, int? OutputTokens = null);
    internal sealed record CatalogObservation(TestState State, string[] ModelIds, bool Truncated);
    private sealed record Exchange<T>(T? Value, TestState Failure, long? ElapsedMs) where T : class;
}
