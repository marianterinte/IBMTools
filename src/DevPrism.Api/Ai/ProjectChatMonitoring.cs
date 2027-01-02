// ADR-37. Reports Grafana evidence in chat without sending logs to the model.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Mcp;

internal static partial class ProjectChatEndpoints
{
    internal sealed record MonitoringQuestion(int Minutes, bool ErrorsOnly);

    private static (MonitoringQuestion? Query, string? Clarification) RouteMonitoringQuestion(string message, MonitoringQuestion? previous)
    {
        var explicitSource = MonitoringSource().IsMatch(message);
        var followUp = previous is not null && IsMonitoringFollowUp(message);
        if (CodeQuestion().IsMatch(message) || MonitoringDefinition().IsMatch(message)) return default;
        var runtimeIssue = RuntimeIssue().IsMatch(message);
        if (!explicitSource && !followUp && !runtimeIssue) return default;
        var range = MonitoringRange().Match(message);
        if (!explicitSource && !followUp && !RuntimeContext().IsMatch(message) && !range.Success)
            return (null, "Te referi la erorile din aplicația rulată? Scrie «Verifică erorile din Grafana». Pentru erorile din cod, spune-mi despre ce feature e vorba.");

        var errorsOnly = followUp ? previous!.ErrorsOnly : ErrorQuestion().IsMatch(message) && !OtherLevel().IsMatch(message);
        if (!range.Success) return (new(followUp ? previous!.Minutes : 30, errorsOnly), null);
        var minutes = 0;
        if (range.Groups["hour"].Success) minutes = 60;
        else if (range.Groups["minutes"] is { Success: true } number) int.TryParse(number.ValueSpan, out minutes);
        return minutes is 5 or 15 or 30 or 60 ? (new(minutes, errorsOnly), null)
            : (new(followUp ? previous!.Minutes : 30, errorsOnly), "Pot verifica ultimele 5, 15, 30 sau 60 de minute în Grafana. Ce interval alegi?");
    }

    private static bool IsMonitoringFollowUp(string normalized) => MonitoringRangeFollowUp().IsMatch(normalized)
        || MonitoringRefresh().IsMatch(normalized);

    [GeneratedRegex(@"\b(?:grafana|loki|logs?|loguri(?:le)?|runtime)\b", RegexOptions.NonBacktracking)]
    private static partial Regex MonitoringSource();

    [GeneratedRegex(@"\b(?:ce|cate|care|vezi|exista|sunt|arata|verifica|what|which|any|show|check|list|recent)\b[^.?!]{0,100}\b(?:eror(?:i|ile|ea)|errors?|warnings?|avertismente|crashes)\b|\A(?:erori|errors|warnings)\??\z", RegexOptions.NonBacktracking)]
    private static partial Regex RuntimeIssue();

    [GeneratedRegex(@"\b(?:app(?:lication)?|aplicati(?:a|e)|preview|recent\w*|acum|today|azi|now|occurred|happened|aparut|intamplat|crashes)\b", RegexOptions.NonBacktracking)]
    private static partial Regex RuntimeContext();

    [GeneratedRegex(@"\b(?:errors?|eror(?:i|ile|ea)|crashes)\b", RegexOptions.NonBacktracking)]
    private static partial Regex ErrorQuestion();

    [GeneratedRegex(@"\b(?:warning(?:s)?|avertismente|info)\b", RegexOptions.NonBacktracking)]
    private static partial Regex OtherLevel();

    [GeneratedRegex(@"\b(?:in|din|the)\s+(?:cod(?:ul)?|code|repo(?:zitoriu)?|sursa)\b|\b(?:gestion(?:eaza|ate)|handled|handling|validation errors|erori de validare)\b", RegexOptions.NonBacktracking)]
    private static partial Regex CodeQuestion();

    [GeneratedRegex(@"\b(?:(?<minutes>\d+)\s*(?:de\s+)?(?:minute|minutes|min)|(?<hour>ultima ora|o ora|(?:(?:last|past)\s+)(?:1\s+)?hour|one hour|1 hour)|\d+\s*(?:de\s+)?(?:ore|hours|days|zile)|ieri|yesterday|astazi|azi|today)\b", RegexOptions.NonBacktracking)]
    private static partial Regex MonitoringRange();

    [GeneratedRegex(@"\A(?:(?:ce este|ce inseamna|cum functioneaza|what is|what are|how does)\s+(?:grafana|loki|runtime|log(?:s|urile)?))\s*[?!.]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex MonitoringDefinition();

    [GeneratedRegex(@"\A(?:(?:si|and|dar|but|what about)\s+)?(?:in\s+)?(?:(?:ultimele|last|past)\s+)?(?:\d+\s*(?:de\s+)?(?:minute|minutes|min|ore|hours|hour|days|zile)|ultima ora|o ora|hour|one hour|ieri|yesterday|astazi|azi|today)[?!.\s]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex MonitoringRangeFollowUp();

    [GeneratedRegex(@"\A(?:si\s+)?(?:refresh|recheck|verifica din nou|actualizeaza|mai sunt|any more)(?:[?!.\s]*)\z", RegexOptions.NonBacktracking)]
    private static partial Regex MonitoringRefresh();

    private static Reply MonitoringReply(GrafanaLocal.LogObservation observation, MonitoringQuestion question)
    {
        var target = question.ErrorsOnly ? "erori demo" : "evenimente demo";
        var interval = $"ultimele {question.Minutes} minute";
        var detail = observation.Status switch
        {
            "Read" => $"Grafana MCP · {observation.Errors.Length} rezultate ({target}) în {interval}, din preview-ul local DishRating."
                + (observation.LimitReached ? $" Limita de {observation.Limit} linii a fost atinsă; pot exista mai multe evenimente." : ""),
            "Empty" => $"Grafana MCP nu a găsit {target} în {interval} pentru preview-ul local DishRating. Acest rezultat nu acoperă alte medii sau loguri.",
            "TokenRequired" => "Conectează un Service Account Token în Connectivity → Grafana MCP.",
            "TokenRejected" or "AccessDenied" or "McpAccessDenied" => "Grafana a respins tokenul sau accesul la sursa Loki. Verifică setările din Connectivity.",
            _ => $"Citirea Grafana MCP nu a putut fi verificată ({observation.Status}). Poți încerca din nou cu «Verifică din nou».",
        };
        var verified = observation.Status is "Read" or "Empty";
        var text = verified ? $"{detail}\n\n**Interval UTC:** {observation.From:yyyy-MM-dd HH:mm:ss} – {observation.To:yyyy-MM-dd HH:mm:ss}\n\n"
            + $"```logql\n{observation.Query}\n```" : detail;
        if (observation.Errors.Length > 0)
            text += "\n\n" + string.Join('\n', observation.Errors.Select(entry =>
                $"- **{entry.Level.ToUpperInvariant()}** · {entry.Timestamp:HH:mm:ss} UTC · HTTP {entry.HttpStatus} · `{entry.Path}` · {entry.Message} ID `{entry.Id:D}`"));
        if (verified) text += "\n\nVrei să verific alt interval? Poți răspunde, de exemplu, «Și în ultima oră?».";
        var evidence = new List<EvidenceSource>
        {
            new("Interogare Grafana Explore", observation.Status switch { "Read" => "read", "Empty" => "empty", _ => "unavailable" },
                verified ? "Deschide aceeași interogare și același interval în Grafana." : detail,
                verified ? observation.ExploreUrl : null),
        };
        evidence.AddRange(observation.Errors.Select(entry => new EvidenceSource($"{entry.Level.ToUpperInvariant()} · HTTP {entry.HttpStatus}", "read", entry.Line)));
        return new("MonitoringErrors", [], false, null, Guidance: text, Evidence: [.. evidence], Monitoring: question);
    }
}
