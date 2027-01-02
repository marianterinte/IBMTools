namespace DevPrism.Api.Projects;

/// <summary>Fixed payloads for the preview overlay; container log text is never forwarded.</summary>
internal sealed record MonitoringDemoEvent(string Level, string Kind, string Message, int HttpStatus, string Path)
{
    internal static readonly MonitoringDemoEvent Error = new("error", "InvalidOperationException",
        "Intentional DishRating monitoring demo failure.", 500, "/api/demo/monitoring-failure");

    internal static MonitoringDemoEvent? For(string? level) => level switch
    {
        "error" => Error,
        "warning" => new("warning", "Warning", "Intentional DishRating monitoring demo warning.", 200, "/api/demo/monitoring-warning"),
        "info" => new("info", "Information", "Intentional DishRating monitoring demo information.", 200, "/api/demo/monitoring-info"),
        _ => null,
    };

    private string Prefix => $"{Kind}: {Message} HTTP {HttpStatus} {Path} event=";

    internal string Line(Guid id) => $"{Prefix}{id:N}";

    internal bool TryReadId(string line, out Guid id)
    {
        id = default;
        return line.Length == Prefix.Length + 32 && line.StartsWith(Prefix, StringComparison.Ordinal)
            && Guid.TryParseExact(line.AsSpan(Prefix.Length), "N", out id) && line == Line(id);
    }
}
