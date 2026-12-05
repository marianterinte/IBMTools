// Spec: 11_API_AND_EVENTS and 12_SECURITY_AND_OPERATIONS. Redacted IBM settings on the existing loopback boundary.
namespace DevPrism.Api.Ai;

using System.Security.Cryptography;
using System.Text.Json;
using TestState = OpenCodeModelProbe.TestState;

/// <summary>Manages write-only key settings and explicit OpenCode discovery and inference checks.</summary>
internal static class IbmProfileEndpoints
{
    /// <summary>Registers settings, read-only model discovery, and the synthetic text test.</summary>
    internal static void MapIbmProfiles(this RouteGroupBuilder api)
    {
        var routes = api.MapGroup("/ai/profiles");
        routes.MapGet("", (IbmProfiles profiles) => Results.Ok(profiles.Describe())).Produces<IbmProfiles.Status[]>();
        routes.MapPut("/{id}", Save).Accepts<IbmProfiles.Edit>("application/json").Produces<IbmProfiles.Status>()
            .Produces(404).ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        routes.MapDelete("/{id}/key", Remove).Produces<IbmProfiles.Status>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        routes.MapPost("/{id}/models", Models).Accepts<CatalogInput>("application/json").Produces<CatalogResult>()
            .Produces(404).ProducesValidationProblem().ProducesProblem(409).Produces<CatalogResult>(401)
            .Produces<CatalogResult>(403).Produces<CatalogResult>(422).Produces<CatalogResult>(429)
            .Produces<CatalogResult>(502).Produces<CatalogResult>(504);
        routes.MapPost("/{id}/test", Test).Produces<TestResult>().Produces(404)
            .Produces<TestResult>(401).Produces<TestResult>(403).ProducesProblem(409)
            .Produces<TestResult>(422).Produces<TestResult>(429).Produces<TestResult>(502).Produces<TestResult>(504);
    }

    /// <summary>Validates bounded input and applies metadata and key changes as one update.</summary>
    private static async Task<IResult> Save(string id, HttpRequest request, IbmProfiles profiles, CancellationToken ct)
    {
        if (profiles.Find(id) is not { } profile) return Results.NotFound();
        if (!profile.CanEdit) return NotEditable();
        IbmProfiles.Edit? edit;
        try { edit = request.HasJsonContentType() ? await request.ReadFromJsonAsync<IbmProfiles.Edit>(ct) : null; }
        catch (JsonException) { edit = null; }
        if (edit is null) return Invalid("profile", "Enter model settings as JSON.");
        try
        {
            return profile.Update(edit) switch
            {
                "ClientRequired" => Invalid("client", "Select the client that issued the Coding Agents key; ICA has no client setting."),
                "InvalidModel" => Invalid("modelId", "Enter only the model ID, not an endpoint URL or API key."),
                "InvalidKey" => Invalid("apiKey", "Enter a key with 16–512 printable characters and no spaces."),
                "ReplacementRequired" => Results.Problem(statusCode: 409, title: "Remove the key or enter a replacement for the new client"),
                "StorageUnreadable" => Results.Problem(statusCode: 409, title: "Remove the unreadable key or replace it"),
                _ => Results.Ok(profile.Describe()),
            };
        }
        catch (Exception error) when (StorageError(error)) { return StorageUnavailable(); }
    }

    /// <summary>Removes a local key without changing the other profile or contacting IBM.</summary>
    private static IResult Remove(string id, IbmProfiles profiles)
    {
        if (profiles.Find(id) is not { } profile) return Results.NotFound();
        if (!profile.CanEdit) return NotEditable();
        try
        {
            profile.RemoveKey();
            return Results.Ok(profile.Describe());
        }
        catch (Exception error) when (StorageError(error)) { return StorageUnavailable(); }
    }

    /// <summary>Checks the typed or saved key explicitly, without saving it or running a completion.</summary>
    private static async Task<IResult> Models(string id, HttpRequest request, IbmProfiles profiles, OpenCodeModelProbe probe, CancellationToken ct)
    {
        if (profiles.Find(id) is not { } profile) return Results.NotFound();
        CatalogInput? input;
        try { input = request.HasJsonContentType() ? await request.ReadFromJsonAsync<CatalogInput>(ct) : null; }
        catch (JsonException) { input = null; }
        if (input is null) return Invalid("profile", "Enter an OpenCode client selection and optional draft key as JSON.");
        var result = await probe.Discover(profile, input.Client, input.ApiKey, ct);
        if (result.State == TestState.InvalidKey)
            return Invalid("apiKey", "Enter a key with 16–512 printable characters and no spaces.");
        if (result.State is TestState.Busy or TestState.KeyRequired or TestState.StorageUnreadable or TestState.ReplacementRequired or TestState.ContractUnverified)
            return TestConflict(result.State);
        return Results.Json(new CatalogResult(result.State.ToString(), result.ModelIds, result.Truncated), statusCode: ProviderStatus(result.State));
    }

    /// <summary>Tests the saved profile only. Returns classified outcomes, never an upstream body or key.</summary>
    private static async Task<IResult> Test(string id, IbmProfiles profiles, OpenCodeModelProbe probe, CancellationToken ct)
    {
        if (profiles.Find(id) is not { } profile) return Results.NotFound();
        var observation = await probe.Run(profile, ct);
        if (observation.ElapsedMs is not long elapsed) return TestConflict(observation.State);
        return Results.Json(new TestResult(observation.State.ToString(), elapsed, observation.InputTokens, observation.OutputTokens),
            statusCode: ProviderStatus(observation.State));
    }

    /// <summary>Classifies local prerequisites separately from provider responses.</summary>
    private static IResult TestConflict(TestState state)
    {
        var title = state switch
        {
            TestState.Busy => "An IBM request is already running",
            TestState.KeyRequired => "An OpenCode API key is required",
            TestState.ModelRequired => "Save the approved OpenCode model ID first",
            TestState.StorageUnreadable => "The saved IBM profile could not be opened",
            TestState.ReplacementRequired => "Enter a key issued for OpenCode, not the saved key for another client",
            _ => "IBM OpenCode API contract is not verified for this client",
        };
        return Results.Problem(statusCode: 409, title: title, extensions: new Dictionary<string, object?> { ["code"] = state.ToString() });
    }

    /// <summary>Reports the classified outcome without passing through the provider's body.</summary>
    private static int ProviderStatus(TestState state) => state switch
    {
        TestState.Succeeded or TestState.MarkerMismatch or TestState.NoModels => 200,
        TestState.AuthenticationRejected => 401,
        TestState.AccessDenied => 403,
        TestState.RequestRejected => 422,
        TestState.RateLimited => 429,
        TestState.TimedOut => 504,
        _ => 502,
    };

    internal sealed class CatalogInput
    {
        public string? Client { get; init; }
        public string? ApiKey { get; init; }
    }
    internal sealed record CatalogResult(string Status, string[] ModelIds, bool Truncated);
    internal sealed record TestResult(string Status, long ElapsedMs, int? InputTokens, int? OutputTokens);

    private static bool StorageError(Exception error) => error is IOException or UnauthorizedAccessException or CryptographicException;
    private static IResult NotEditable() => Results.Problem(statusCode: 409, title: "Key management requires Windows current-user storage");
    private static IResult StorageUnavailable() => Results.Problem(statusCode: 503, title: "Protected IBM key storage is unavailable");
    private static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
