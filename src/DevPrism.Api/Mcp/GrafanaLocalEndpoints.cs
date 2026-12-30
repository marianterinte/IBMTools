// ADR-36. Manager-only configuration and verification of workstation Grafana MCP.
namespace DevPrism.Api.Mcp;

using System.Security.Cryptography;
using DevPrism.Api.Local;

internal static class GrafanaLocalEndpoints
{
    /// <summary>Registers the redacted status and workstation credential actions without accepting provider URLs.</summary>
    internal static void MapGrafanaLocal(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/mcp/grafana");
        group.MapGet("/status", Status).WorkstationOnly()
            .Produces<GrafanaLocalSession.Status>().Produces(403);
        group.MapPut("/credentials", Save).WorkstationOnly().Produces<GrafanaLocalSession.Status>()
            .ProducesValidationProblem().Produces(403).ProducesProblem(409).ProducesProblem(422).ProducesProblem(503);
        group.MapPost("/refresh", Refresh).WorkstationOnly().Produces<GrafanaLocalSession.Status>()
            .Produces(403).ProducesProblem(409).ProducesProblem(503);
        group.MapPost("/disconnect", Disconnect).WorkstationOnly().Produces<GrafanaLocalSession.Status>()
            .Produces(403).ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Verifies dashboard search when the shared observation is due, including after a restart.</summary>
    private static async Task<IResult> Status(GrafanaLocalSession session, TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var observed = session.Describe();
        if (observed.Configured && ConnectionVerification.IsDue(observed.State, observed.CheckedAt, clock.GetUtcNow())
            && session.Gate.Wait(0))
        {
            try
            {
                observed = session.Describe();
                if (session.Token is { } token && ConnectionVerification.IsDue(observed.State, observed.CheckedAt, clock.GetUtcNow()))
                    session.SetCheck(await GrafanaLocal.Check(token, ct), clock.GetUtcNow());
            }
            finally { session.Gate.Release(); }
        }
        observed = session.Describe();
        return Results.Ok(observed with { State = ConnectionVerification.VisibleState(observed.State, observed.CheckedAt, clock.GetUtcNow()) });
    }

    /// <summary>Rejects an unverified replacement without affecting the operator's current connection.</summary>
    private static Task<IResult> Save(Credential input, GrafanaLocalSession session, TimeProvider clock, CancellationToken ct)
    {
        if (!GrafanaLocal.ValidToken(input.Token)) return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["token"] = ["Enter a Grafana service account token (glsa_…) without spaces."],
        }));
        if (!session.CanEdit) return Task.FromResult(StorageUnavailable());
        return RunExclusive(session, async () =>
        {
            var state = await GrafanaLocal.Check(input.Token!, ct);
            if (state != "Connected") return Results.Problem(statusCode: state is "TokenRejected" or "AccessDenied" ? 422 : 503, title: state switch
            {
                "TokenRejected" => "Grafana rejected the token. Check the local instance and the token's expiration.",
                "AccessDenied" => "The Grafana service account cannot list dashboards. Check its Viewer role.",
                _ => "Grafana MCP could not verify the token. Check the local Grafana and MCP services and try again.",
            });
            session.Save(input.Token!, clock.GetUtcNow());
            return Results.Ok(session.Describe());
        });
    }

    private static Task<IResult> Refresh(GrafanaLocalSession session, TimeProvider clock, CancellationToken ct) => RunExclusive(session, async () =>
    {
        if (session.Token is { } token) session.SetCheck(await GrafanaLocal.Check(token, ct), clock.GetUtcNow());
        return Results.Ok(session.Describe());
    });

    private static Task<IResult> Disconnect(GrafanaLocalSession session) => !session.CanEdit ? Task.FromResult(StorageUnavailable())
        : RunExclusive(session, () =>
        {
            session.Disconnect();
            return Task.FromResult<IResult>(Results.Ok(session.Describe()));
        });

    /// <summary>Serializes check, save and disconnect to keep the visible result tied to the current token.</summary>
    private static async Task<IResult> RunExclusive(GrafanaLocalSession session, Func<Task<IResult>> action)
    {
        if (!session.Gate.Wait(0)) return Results.Problem(statusCode: 409, title: "Another Grafana connection action is running.");
        try { return await action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException) { return StorageUnavailable(); }
        finally { session.Gate.Release(); }
    }

    private static IResult StorageUnavailable() => Results.Problem(statusCode: 503, title: "Protected Grafana credential storage is unavailable.");

    internal sealed record Credential(string? Token);
}
