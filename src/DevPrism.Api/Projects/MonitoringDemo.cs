// ADR-37. Relays only the explicit synthetic failure from the dedicated preview into local Loki.
namespace DevPrism.Api.Projects;

using System.Globalization;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

internal sealed partial class MonitoringDemo(IConfiguration configuration, DishRatingPreview preview, ILogger<MonitoringDemo> logger) : BackgroundService
{
    internal const string Grafana = "http://127.0.0.1:3000";
    private const string Loki = "http://127.0.0.1:3100/loki/api/v1/push";
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(4) };

    internal static bool Enabled(IConfiguration config, Guid project) => ConfiguredProject(config) == project;
    internal static string Uid(Guid project) => $"prism-{project:N}";
    internal static string Dashboard(Guid project) => $"{Grafana}/d/{Uid(project)}/dishrating-monitoring?orgId=1";
    internal static string Selector(Guid project, bool errorsOnly = true) => errorsOnly
        ? $$"""{project="{{project:N}}",app="dishrating",level="error"}"""
        : $$"""{project="{{project:N}}",app="dishrating",level=~"error|warning|info"}""";

    /// <summary>Allows the operator to opt in only for the configured DishRating preview.</summary>
    private static Guid? ConfiguredProject(IConfiguration config) => Guid.TryParse(config["Monitoring:ProjectId"], out var project)
        && project != Guid.Empty && Guid.TryParse(config["AppPreview:ProjectId"], out var previewId) && project == previewId ? project : null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (ConfiguredProject(configuration) is not Guid project) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        var sent = new Dictionary<Guid, DateTimeOffset>();
        var deliveryFailed = false;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                var log = await preview.ReadMonitoringLog(project, deadline.Token);
                if (log is null) continue;
                var events = Marker().Matches(log).Select(match => EventFrom(match)).OfType<DemoEvent>()
                    .Where(item => !sent.ContainsKey(item.Id)).DistinctBy(item => item.Id).OrderBy(item => item.At).ToArray();
                foreach (var id in sent.Where(item => item.Value < DateTimeOffset.UtcNow.AddMinutes(-3)).Select(item => item.Key).ToArray()) sent.Remove(id);
                if (events.Length == 0) continue;
                // Never forward raw container text, request data or a captured stack trace.
                var streams = events.GroupBy(item => item.Definition.Level).Select(group => new
                {
                    stream = new { project = project.ToString("N"), app = "dishrating", level = group.Key },
                    values = group.Select(item => new[] { ToNanoseconds(item.At), item.Definition.Line(item.Id) }),
                });
                var push = new { streams };
                using var response = await Http.PostAsJsonAsync(Loki, push, deadline.Token);
                response.EnsureSuccessStatusCode();
                foreach (var item in events) sent[item.Id] = item.At;
                deliveryFailed = false;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested && error is (HttpRequestException or OperationCanceledException or IOException))
            {
                if (!deliveryFailed) logger.LogWarning("Could not deliver the local DishRating demo event to Loki.");
                deliveryFailed = true;
            }
        }
    }

    private static DemoEvent? EventFrom(Match match) => DateTimeOffset.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
        && Guid.TryParseExact(match.Groups[3].Value, "N", out var id)
        && MonitoringDemoEvent.For(match.Groups[2].Success ? match.Groups[2].Value : "error") is { } definition ? new(id, time, definition) : null;

    private static string ToNanoseconds(DateTimeOffset time) => ((time.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) * 100).ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^([^\s]+)[ \t]+(?:DISH_RATING_MONITORING_FAILURE|DISH_RATING_MONITORING_EVENT (warning|info)) ([a-f0-9]{32})[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.NonBacktracking)]
    private static partial Regex Marker();

    private sealed record DemoEvent(Guid Id, DateTimeOffset At, MonitoringDemoEvent Definition);
}
