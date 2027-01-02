// ADR-37. Resolves the monitoring target from workstation configuration and project membership.
namespace DevPrism.Api.Projects;

using DevPrism.Api.Local;
using DevPrism.Api.Mcp;

internal static class MonitoringEndpoints
{
    /// <summary>Exposes configured monitoring and an explicit bounded read to project members.</summary>
    internal static void MapMonitoring(this RouteGroupBuilder api)
    {
        var routes = api.MapGroup("/projects/{projectId:guid}/monitoring");
        routes.MapDevelopmentCosts();
        routes.MapGet("", (Guid projectId, IConfiguration config) => MonitoringDemo.Enabled(config, projectId)
                ? new Profile(true, MonitoringDemo.Dashboard(projectId), "http://127.0.0.1:5181/") : new Profile(false))
            .Produces<Profile>().Produces(404).ProducesProblem(503);
        routes.MapPost("/errors", Read).AllowProjectMember().Produces<GrafanaLocal.LogObservation>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(503);
        routes.MapPost("/logs", ReadLogs).AllowProjectMember().Produces<LogsView>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(503);
    }

    private static async Task<IResult> ReadLogs(Guid projectId, int? minutes, bool? errorsOnly, IConfiguration config,
        GrafanaLocalSession session, TimeProvider clock, CancellationToken ct)
    {
        if (ValidateRead(projectId, minutes, config) is { } error) return error;
        var result = await Observe(projectId, session, clock, ct, minutes ?? 30, errorsOnly: errorsOnly == true);
        return Results.Ok(new LogsView(result.Status, result.ExploreUrl, result.From, result.To, result.Errors, result.Limit, result.LimitReached));
    }

    private static async Task<IResult> Read(Guid projectId, int? minutes, IConfiguration config, GrafanaLocalSession session, TimeProvider clock, CancellationToken ct)
    {
        if (ValidateRead(projectId, minutes, config) is { } error) return error;
        return Results.Ok(await Observe(projectId, session, clock, ct, minutes ?? 30));
    }

    private static IResult? ValidateRead(Guid projectId, int? minutes, IConfiguration config)
    {
        if (!MonitoringDemo.Enabled(config, projectId)) return Results.NotFound();
        if (minutes is not (null or 5 or 15 or 30 or 60))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["minutes"] = ["Select 5, 15, 30 or 60 minutes."] });
        return null;
    }

    /// <summary>Rejects the read if the configured token changes while MCP is returning evidence.</summary>
    internal static async Task<GrafanaLocal.LogObservation> Observe(Guid projectId, GrafanaLocalSession session, TimeProvider clock,
        CancellationToken ct, int minutes = 30, bool errorsOnly = true)
    {
        const int limit = 10; // Matches the local MCP query limit.
        var now = clock.GetUtcNow();
        if (session.Token is not { } token) return new("TokenRequired", MonitoringDemo.Selector(projectId, errorsOnly), "", now.AddMinutes(-minutes), now, [], limit, false);
        var result = await GrafanaLocal.ReadDemoLogs(projectId, token, now, minutes, limit, errorsOnly, ct);
        return token == session.Token ? result : new("TokenChanged", result.Query, "", result.From, result.To, [], limit, false);
    }

    internal sealed record Profile(bool Configured, string? DashboardUrl = null, string? PreviewUrl = null);
    internal sealed record LogsView(string Status, string ExploreUrl, DateTimeOffset From, DateTimeOffset To, GrafanaLocal.DemoLog[] Entries,
        int Limit, bool LimitReached);
}
