// Spec: 06_CONNECTORS_AND_SYNC and 11_API_AND_EVENTS. Explicit Figma PAT setup and project-scoped REST previews.
namespace DevPrism.Api.Mcp;

using System.Security.Cryptography;
using System.Text.Json;
using DevPrism.Api.Local;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

/// <summary>Exposes the auxiliary REST route separately from Figma Remote MCP.</summary>
internal static class FigmaRestEndpoints
{
    /// <summary>Registers write-only token management and an explicit read of one project source.</summary>
    internal static void MapFigmaRest(this RouteGroupBuilder api)
    {
        var settings = api.MapGroup("/figma/rest/token");
        settings.MapGet("", (FigmaPat pat) => pat.Describe()).Produces<FigmaPat.Status>();
        settings.MapPut("", Save).Accepts<TokenInput>("application/json").Produces<FigmaPat.Status>()
            .ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);
        settings.MapDelete("", (FigmaPat pat) => Update(pat, pat.Remove)).Produces<FigmaPat.Status>()
            .ProducesProblem(409).ProducesProblem(503);
        api.MapPost("/projects/{projectId:guid}/figma/rest/sources/{selectionId:guid}/read", Read).AllowProjectMember()
            .Produces<FigmaRest.Observation>().Produces(404).ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Validates the token's shape without contacting Figma or returning its value.</summary>
    private static async Task<IResult> Save(HttpRequest request, FigmaPat pat, CancellationToken ct)
    {
        TokenInput? input;
        try { input = request.HasJsonContentType() ? await request.ReadFromJsonAsync<TokenInput>(ct) : null; }
        catch (JsonException) { input = null; }
        var token = input?.Token?.Trim();
        if (!FigmaPat.Valid(token)) return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["token"] = ["Enter a Figma personal access token without spaces or control characters."],
        });
        return Update(pat, () => pat.Save(token!));
    }

    /// <summary>Serializes local token changes with reads, so a replaced token cannot produce a later observation.</summary>
    private static IResult Update(FigmaPat pat, Action change)
    {
        if (!pat.CanEdit) return Results.Problem(statusCode: 409, title: "Protected Figma PAT storage requires Windows");
        if (!pat.Operation.Wait(0)) return Busy();
        try
        {
            change();
            return Results.Ok(pat.Describe());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { return Results.Problem(statusCode: 503, title: "Protected Figma PAT storage is unavailable"); }
        finally { pat.Operation.Release(); }
    }

    /// <summary>Accepts only saved Figma sources belonging to the requested local project.</summary>
    private static async Task<IResult> Read(Guid projectId, Guid selectionId, DevPrismDbContext db, IConfiguration config,
        FigmaPat pat, FigmaRest adapter, TimeProvider clock, CancellationToken ct)
    {
        if (!McpProfiles.Configured(config)) return McpProfiles.Unavailable();
        if (!pat.Operation.Wait(0, ct)) return Busy();
        try
        {
            if (!await SourceSelectionEndpoints.OwnsProject(db, projectId, ct)) return Results.NotFound();
            var saved = SourceSelectionEndpoints.SavedSelections(db, projectId).AsNoTracking()
                .Where(row => row.Id == selectionId && row.Provider == SourceSelection.Figma);
            var scope = await saved.Select(row => row.ScopeKey).SingleOrDefaultAsync(ct);
            if (scope is null || !SourceSelection.TryRead(SourceSelection.Figma, scope, out var source)) return Results.NotFound();
            var result = await Observe(source, pat, adapter, clock, ct);
            if (result.Status == "TokenRequired")
                return Results.Problem(statusCode: 409, title: "Save a Figma REST token on this PC first");
            return await saved.AnyAsync(row => row.ScopeKey == scope, ct) ? Results.Ok(result) : Results.NotFound();
        }
        catch (Exception error) when (McpProfiles.DbFailure(error)) { return McpProfiles.Unavailable(); }
        finally { pat.Operation.Release(); }
    }

    /// <summary>Reads one validated node under the caller's PAT lock and applies the shared provider cooldown.</summary>
    internal static async Task<FigmaRest.Observation> Observe(SourceSelection source, FigmaPat pat, FigmaRest adapter,
        TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (pat.Token is not { } token) return new("Figma REST (PAT)", "TokenRequired", now);
        if (pat.RetryAfter is { } retryAfter && retryAfter > now)
            return new("Figma REST (PAT)", "RateLimited", now, RetryAfterSeconds: (long)Math.Ceiling((retryAfter - now).TotalSeconds));
        var result = await adapter.Read(source, token, clock, ct);
        if (result is { Status: "RateLimited", RetryAfterSeconds: > 0 and var seconds })
            pat.RetryAfter = result.ObservedAt.AddSeconds(Math.Min(seconds, Math.Floor((DateTimeOffset.MaxValue - result.ObservedAt).TotalSeconds)));
        return result;
    }

    /// <summary>Reports that the PAT is currently in use without waiting or retrying.</summary>
    private static IResult Busy() => Results.Problem(statusCode: 409, title: "Another Figma REST operation is in progress");

    /// <summary>Write-only JSON input for the local password field.</summary>
    internal sealed class TokenInput { public string? Token { get; init; } }
}
