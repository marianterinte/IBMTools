// Spec: 11_API_AND_EVENTS and 12_SECURITY_AND_OPERATIONS. Redacted IBM settings on the existing loopback boundary.
namespace DevPrism.Api.Ai;

using System.Security.Cryptography;
using System.Text.Json;

/// <summary>Manages write-only key settings; no route can send a key while the provider contract is unverified.</summary>
internal static class IbmProfileEndpoints
{
    /// <summary>Registers settings and the fail-closed test endpoint.</summary>
    internal static void MapIbmProfiles(this RouteGroupBuilder api)
    {
        var routes = api.MapGroup("/ai/profiles");
        routes.MapGet("", (IbmProfiles profiles) => Results.Ok(profiles.Describe())).Produces<IbmProfiles.Status[]>();
        routes.MapPut("/{id}", Save).Accepts<IbmProfiles.Edit>("application/json").Produces<IbmProfiles.Status>()
            .Produces(404).ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        routes.MapDelete("/{id}/key", Remove).Produces<IbmProfiles.Status>().Produces(404).ProducesProblem(409).ProducesProblem(503);
        routes.MapPost("/{id}/test", Test).Produces(404).ProducesProblem(409);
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

    /// <summary>Fails closed until a dedicated adapter is validated for this exact credential type and client.</summary>
    private static IResult Test(string id, IbmProfiles profiles) => profiles.Find(id) is null
        ? Results.NotFound()
        : Results.Problem(statusCode: 409, title: "IBM inference contract is not verified",
            extensions: new Dictionary<string, object?> { ["code"] = "ContractUnverified" });

    private static bool StorageError(Exception error) => error is IOException or UnauthorizedAccessException or CryptographicException;
    private static IResult NotEditable() => Results.Problem(statusCode: 409, title: "Key management requires Windows current-user storage");
    private static IResult StorageUnavailable() => Results.Problem(statusCode: 503, title: "Protected IBM key storage is unavailable");
    private static IResult Invalid(string field, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
