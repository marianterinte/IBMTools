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
        routes.MapPost("/errors", Read).AllowProjectMember().Produces<GrafanaLocal.LogObservation>().Produces(404).ProducesProblem(503);
    }

    private static async Task<IResult> Read(Guid projectId, IConfiguration config, GrafanaLocalSession session, TimeProvider clock, CancellationToken ct) =>
        MonitoringDemo.Enabled(config, projectId) ? Results.Ok(await Observe(projectId, session, clock, ct)) : Results.NotFound();

    /// <summary>Rejects the read if the configured token changes while MCP is returning evidence.</summary>
    internal static async Task<GrafanaLocal.LogObservation> Observe(Guid projectId, GrafanaLocalSession session, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (session.Token is not { } token) return new("TokenRequired", MonitoringDemo.Selector(projectId), "", now.AddMinutes(-30), now, []);
        var result = await GrafanaLocal.ReadDemoErrors(projectId, token, now, ct);
        return token == session.Token ? result : new("TokenChanged", result.Query, "", result.From, result.To, []);
    }

    internal sealed record Profile(bool Configured, string? DashboardUrl = null, string? PreviewUrl = null);
}
