// ADR-37. Reports Grafana evidence in chat without sending logs to the model.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;

internal static partial class ProjectChatEndpoints
{
    private static Reply MonitoringReply(GrafanaLocal.LogObservation observation)
    {
        var detail = observation.Status switch
        {
            "Read" => $"Grafana a returnat {observation.Errors.Length} {(observation.Errors.Length == 1 ? "eroare demo" : "erori demo")} în ultimele 30 de minute (maximum 10 rezultate).",
            "Empty" => "Interogarea Grafana a reușit, dar nu a găsit erori demo în ultimele 30 de minute.",
            "TokenRequired" => "Conectează un Service Account Token în Connectivity → Grafana MCP.",
            "TokenRejected" or "AccessDenied" => "Grafana a respins tokenul sau accesul la sursa Loki. Verifică setările din Connectivity.",
            _ => $"Citirea Grafana MCP nu a putut fi verificată ({observation.Status}).",
        };
        var text = observation.Errors.FirstOrDefault() is { } latest
            ? $"{detail}\n\nUltima: HTTP 500 · {MonitoringDemo.ErrorType} · {MonitoringDemo.DemoPath}. {MonitoringDemo.Message} Eveniment `{latest.Id:D}`, {latest.Timestamp:yyyy-MM-dd HH:mm:ss} UTC."
            : detail;
        var evidence = new List<EvidenceSource>
        {
            new("Interogare Grafana Explore", observation.Status switch { "Read" => "read", "Empty" => "empty", _ => "unavailable" },
                $"{detail} LogQL: {observation.Query}", string.IsNullOrEmpty(observation.ExploreUrl) ? null : observation.ExploreUrl),
        };
        evidence.AddRange(observation.Errors.Select(error => new EvidenceSource("DishRating · HTTP 500", "read",
            $"{error.Timestamp:yyyy-MM-dd HH:mm:ss} UTC · {MonitoringDemo.ErrorType} · eveniment {error.Id:D}")));
        return new("MonitoringErrors", [], false, null, Guidance: text, Evidence: [.. evidence]);
    }
}
