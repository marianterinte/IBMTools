// Spec: 09_CHAT_AND_ACTIONS, 12_SECURITY_AND_OPERATIONS and SP-01 in 16_TECH_VALIDATION_AND_REFERENCES.
// IBM Coding Agents OpenCode transport for synthetic tests and opt-in software planning.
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
    private static readonly Uri ChatEndpoint = new("https://api.servicesessentials.ibm.com/v1/chat/completions");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private readonly HttpClient http;
    private readonly DevelopmentUsage? usageLedger;
    private int running;

    public OpenCodeModelProbe(DevelopmentUsage usageLedger) : this(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
    }) { this.usageLedger = usageLedger; }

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

    /// <summary>Uses one shared slot, timeout and response limit; never exposes an upstream error body.</summary>
    private async Task<Exchange<T>> Send<T>(HttpRequestMessage request, string key, Func<JsonElement, T> parse, CancellationToken ct,
        TimeSpan? requestDeadline = null, DevelopmentUsage.Attribution? attribution = null, string? model = null) where T : class
    {
        if (Interlocked.Exchange(ref running, 1) != 0) return new(null, TestState.Busy, null);
        var started = Stopwatch.GetTimestamp();
        Guid? usageId = null;
        int? input = null, output = null;
        var outcome = "Unconfirmed";
        Exchange<T> Outcome(TestState failure, T? value = null)
        {
            outcome = failure == TestState.Succeeded ? "ResponseReceived" : failure.ToString();
            return new(value, failure, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        try
        {
            if (usageLedger is not null && attribution is not null && model is not null)
            {
                usageId = await usageLedger.Begin(attribution, model, ct);
                if (usageId is null) return Outcome(TestState.UsageUnavailable);
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(requestDeadline ?? Deadline);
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
            Property(document.RootElement, "usage", out var usage);
            input = Tokens(usage, "prompt_tokens");
            output = Tokens(usage, "completion_tokens");
            return Outcome(TestState.Succeeded, parse(document.RootElement));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Outcome(TestState.TimedOut); }
        catch (JsonException) { return Outcome(TestState.InvalidResponse); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        { return Outcome(TestState.TransportFailed); }
        finally
        {
            try { if (usageId is Guid id) await usageLedger!.Complete(id, outcome, input, output); }
            finally { Volatile.Write(ref running, 0); }
        }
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
        ContractUnverified, StorageUnreadable, KeyRequired, ModelRequired, Ready, Busy,
        Succeeded, MarkerMismatch, AuthenticationRejected, AccessDenied, RateLimited, RequestRejected,
        ProviderUnavailable, InvalidResponse, NoAssistantText, TransportFailed, TimedOut,
        SensitiveInput, NoFeatureDraft, InvalidDraft, ModelChanged, UsageUnavailable,
    }

    internal sealed record Observation(TestState State, long? ElapsedMs = null, int? InputTokens = null, int? OutputTokens = null);
    private sealed record Exchange<T>(T? Value, TestState Failure, long? ElapsedMs) where T : class;
}
