// PC-wide Penpot sign-in and project-scoped reads of saved local design links.
namespace DevPrism.Api.Mcp;

using System.Security.Cryptography;
using DevPrism.Api.Local;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class PenpotLocalEndpoints
{
    internal static void MapPenpotLocal(this RouteGroupBuilder api)
    {
        var settings = api.MapGroup("/mcp/penpot");
        settings.MapGet("/status", Status).Produces<PenpotLocalSession.Status>();
        settings.MapPut("/credentials", Save).Produces<PenpotLocalSession.Status>().ProducesValidationProblem()
            .ProducesProblem(409).ProducesProblem(422).ProducesProblem(503);
        settings.MapPost("/refresh", Refresh).Produces<PenpotLocalSession.Status>().ProducesProblem(409).ProducesProblem(503);
        settings.MapPost("/disconnect", Disconnect).Produces<PenpotLocalSession.Status>().ProducesProblem(409).ProducesProblem(503);

        var penpot = api.MapGroup("/projects/{projectId:guid}/penpot-local");
        penpot.MapPost("/check", Check).AllowProjectMember().Produces<PenpotLocal.Observation>().Produces(404).ProducesProblem(503);
        penpot.MapPost("/{selectionId:guid}/inspect", Inspect).AllowProjectMember().Produces<PenpotLocal.Observation>()
            .Produces(404).ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Rechecks the saved PAT when due. Reuses the same observation for all clients on this workstation.</summary>
    private static async Task<IResult> Status(PenpotLocalSession session, TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var observed = session.Describe();
        if (session.Token is not null && ConnectionVerification.IsDue(observed.State, observed.CheckedAt, clock.GetUtcNow())
            && session.Gate.Wait(0))
        {
            try
            {
                observed = session.Describe();
                if (session.Token is { } token && ConnectionVerification.IsDue(observed.State, observed.CheckedAt, clock.GetUtcNow()))
                    session.SetCheck(await PenpotLocal.CheckProfile(token, ct), clock.GetUtcNow());
            }
            finally { session.Gate.Release(); }
        }
        observed = session.Describe();
        var state = ConnectionVerification.VisibleState(observed.State, observed.CheckedAt, clock.GetUtcNow());
        return Results.Ok(observed with { State = state, Connected = state == "Connected" });
    }

    private static async Task<IResult> Save(PenpotLocal.Access access, PenpotLocalSession session, TimeProvider clock, CancellationToken ct)
    {
        if (!PenpotLocal.ValidToken(access.Token)) return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["token"] = ["Introdu un token personal Penpot valid, fără spații."],
        });
        if (!session.CanEdit) return StorageUnavailable();
        return await RunExclusive(session, async () =>
        {
            var status = await PenpotLocal.CheckProfile(access.Token, ct);
            if (status is not "Connected") return Results.Problem(statusCode: 422, title: status switch
            {
                "SignInRequired" or "NotAccessible" => "Penpot nu a acceptat tokenul. Verifică dacă este un PAT emis de instanța locală și nu a expirat.",
                _ => "Tokenul nu a putut fi verificat. Asigură-te că instanța locală Penpot răspunde și reîncearcă.",
            });
            session.SaveVerified(access.Token!, clock.GetUtcNow());
            return Results.Ok(session.Describe());
        });
    }

    private static Task<IResult> Refresh(PenpotLocalSession session, TimeProvider clock, CancellationToken ct) =>
        RunExclusive(session, async () =>
        {
            if (session.Token is { } token)
                session.SetCheck(await PenpotLocal.CheckProfile(token, ct), clock.GetUtcNow());
            return Results.Ok(session.Describe());
        });

    private static Task<IResult> Disconnect(PenpotLocalSession session) => !session.CanEdit ? Task.FromResult(StorageUnavailable())
        : RunExclusive(session, () =>
        {
            session.Disconnect();
            return Task.FromResult<IResult>(Results.Ok(session.Describe()));
        });

    private static Task<IResult> Check(Guid projectId, DevPrismDbContext db, CancellationToken ct) =>
        InProject(projectId, db, async () => Results.Ok(await PenpotLocal.Check(ct)), ct);

    private static Task<IResult> Inspect(Guid projectId, Guid selectionId, PenpotLocalSession session, DevPrismDbContext db,
        TimeProvider clock, CancellationToken ct) => InProject(projectId, db, async () =>
        {
            var scope = await SourceSelectionEndpoints.SavedSelections(db, projectId).AsNoTracking()
                .Where(row => row.Id == selectionId && row.Provider == SourceSelection.Penpot)
                .Select(row => row.ScopeKey).SingleOrDefaultAsync(ct);
            if (scope is null || !SourceSelection.TryRead(SourceSelection.Penpot, scope, out var selection)
                || !SourceSelection.TryPenpotLink(selection.SourceUrl, out var file, out _, out _)) return Results.NotFound();
            return await RunExclusive(session, async () =>
            {
                if (session.Token is not { } token) return Results.Ok(new PenpotLocal.Observation("TokenRequired"));
                var result = await PenpotLocal.Inspect(file, token, ct);
                var state = result.Status switch
                {
                    "Ready" or "Partial" when result.DetailStatus != "SignInRequired" => "Connected",
                    "SignInRequired" => "SignInRequired",
                    "Unavailable" or "TimedOut" => result.Status,
                    _ when result.DetailStatus == "SignInRequired" => "SignInRequired",
                    // Missing file access is not itself evidence the account is disconnected.
                    _ => null,
                };
                if (state is not null) session.SetCheck(state, clock.GetUtcNow());
                return Results.Ok(result);
            });
        }, ct);

    private static async Task<IResult> RunExclusive(PenpotLocalSession session, Func<Task<IResult>> action)
    {
        if (!session.Gate.Wait(0)) return Results.Problem(statusCode: 409, title: "O altă operație Penpot este în curs. Încearcă din nou.");
        try { return await action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { return StorageUnavailable(); }
        finally { session.Gate.Release(); }
    }

    private static IResult StorageUnavailable() => Results.Problem(statusCode: 503,
        title: "Stocarea protejată Penpot nu este disponibilă pe acest calculator.");

    private static async Task<IResult> InProject(Guid projectId, DevPrismDbContext db, Func<Task<IResult>> operation, CancellationToken ct)
    {
        try
        {
            return await SourceSelectionEndpoints.OwnsProject(db, projectId, ct) ? await operation() : Results.NotFound();
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return Results.Problem(statusCode: 503, title: "Datele proiectului Prism sunt indisponibile.");
        }
    }
}
