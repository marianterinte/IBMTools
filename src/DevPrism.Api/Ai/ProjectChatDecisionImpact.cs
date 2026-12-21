// Documentation V3/10-analiza-impactului.md — a factual answer from the same impact report as Decision memory.
namespace DevPrism.Api.Ai;

using System.Text.RegularExpressions;
using DevPrism.Api.Features;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static DevPrism.Api.Ai.OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    [GeneratedRegex(@"\b(?:impact|revalid\w*|reverific\w*)\b.*\b(?:decizi\w*|decision\w*|regul\w*|rule\w*)\b|\b(?:decizi\w*|decision\w*|regul\w*|rule\w*)\b.*\b(?:impact|revalid\w*|reverific\w*)\b", RegexOptions.NonBacktracking | RegexOptions.Singleline)]
    private static partial Regex ImpactQuestion();

    [GeneratedRegex(@"\b(?:v|rev(?:izie|ision)?\.?\s*)([0-9]{1,8})\b", RegexOptions.NonBacktracking)]
    private static partial Regex ImpactRevision();

    private static async Task<Reply> AskDecisionImpact(Guid projectId, FeatureRecord? focus, string text, DevPrismDbContext db, CancellationToken ct)
    {
        var question = NormalizeChat(text);
        var candidates = db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId);
        // Match complete decision keys; never choose a random rule on an ambiguous request.
        var words = Regex.Matches(question, @"[\p{L}\p{Nd}_-]+", RegexOptions.NonBacktracking).Select(match => match.Value).Distinct().Take(100).ToArray();
        var requested = ImpactRevision().Match(question);
        if (requested.Success && int.TryParse(requested.Groups[1].Value, out var revision)) candidates = candidates.Where(row => row.Revision == revision);
        else candidates = candidates.Where(row => row.State == DecisionState.Approved);
        var exact = candidates.Where(row => words.Contains(row.Key.ToLower()));
        var found = await exact.OrderBy(row => row.Id).Take(2).ToArrayAsync(ct);
        if (found.Length != 1 && focus is not null)
        {
            var onFeature = found.Length == 0 ? candidates : exact;
            found = await onFeature.Where(row => row.FeatureId == focus.Id).OrderBy(row => row.Id).Take(2).ToArrayAsync(ct);
        }
        if (found is not [var chosen]) return new("FeatureFacts", [], false, null,
            Guidance: "Indică cheia exactă a deciziei și, pentru un draft sau o decizie istorică, revizia (ex.: «Impact decizie BOOKING-GAP v2»).",
            FocusFeatureId: focus?.Id);
        var report = await DecisionImpact.Build(chosen, db, ct);
        var url = $"/projects/{projectId:D}/features/{chosen.FeatureId:D}?tab=overview#decision-memory";
        var evidence = new List<EvidenceSource> { new(chosen.Key, "recorded", Brief(chosen.Statement, 400), url, $"v{chosen.Revision}") };
        foreach (var row in report.Rows.Take(8))
            evidence.Add(new("Impact decizie", "recorded", $"{row.Feature}: {row.Criterion} — {Meaning(row.State)}. Legătură la v{row.LinkedDecisionRevision}.",
                $"/projects/{projectId:D}/features/{row.FeatureId:D}?tab=team-review", row.Head));
        foreach (var possible in report.Possible.Take(3))
            evidence.Add(new("Posibil impact", "partial", $"{possible.Title}: {possible.Excerpt}. Relație neconfirmată.",
                $"/projects/{projectId:D}/features/{possible.FeatureId:D}?tab=team-review", possible.Revision));
        var limited = report.Partial || report.Rows.Length > 8 || report.Possible.Length > 3;
        var lines = report.Rows.Take(4).Select(row => "- " + EscapeGroundedText($"{row.Feature}: {row.Criterion} — {Meaning(row.State)}."));
        var summary = $"Impact pentru {EscapeGroundedText(chosen.Key)} v{chosen.Revision} ({chosen.State}). Citire din datele locale; nicio sursă externă nu a fost recitită.\n\n"
            + (report.Rows.Length == 0 ? "Nu există legături confirmate în evidențele găsite; asta nu exclude alt impact." : string.Join('\n', lines));
        if (report.Possible.Length > 0) summary += "\n\nSugestiile fără legătură confirmată sunt separate de dovezi.";
        if (limited) summary += "\n\nAcoperire parțială; consultă Decision memory pentru detalii.";
        return new("FeatureFacts", [], limited, null, Guidance: summary, Evidence: evidence.ToArray(), FocusFeatureId: chosen.FeatureId);
    }

    private static string Meaning(string state) => state switch
    {
        "WouldNeedReview" => "ar necesita reevaluare dacă draftul este aprobat",
        "NeedsRevalidation" => "necesită revalidare față de regula activă",
        "Historical" => "legătură istorică",
        "RecordedEvidence" => "dovadă înregistrată pe ultima țintă observată",
        _ => "necesită dovadă",
    };
}
