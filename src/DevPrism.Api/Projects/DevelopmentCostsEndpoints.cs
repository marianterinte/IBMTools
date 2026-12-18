// ADR-39. Reports recorded project usage and estimates using project overrides or public reference rates.
namespace DevPrism.Api.Projects;

using DevPrism.Api.Ai;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class DevelopmentCostsEndpoints
{
    private const int SampleLimit = 10_000;

    /// <summary>Adds project-member reads and project-manager rate configuration to Monitoring.</summary>
    internal static void MapDevelopmentCosts(this RouteGroupBuilder routes)
    {
        routes.MapGet("/development-costs", Read).Produces<Report>().ProducesValidationProblem().Produces(404).ProducesProblem(503);
        routes.MapPut("/development-costs/rates", SaveRate).Produces<Rate>().ProducesValidationProblem().Produces(403).Produces(404).ProducesProblem(503);
    }

    private static async Task<IResult> Read(Guid projectId, int? days, DevPrismDbContext db, IbmProfiles profiles, TimeProvider clock, CancellationToken ct)
    {
        if (days is not (null or 7 or 30 or 90)) return Invalid("days", "Choose 7, 30, or 90 days.");
        var now = clock.GetUtcNow();
        var from = now.AddDays(-(days ?? 30));
        try
        {
            // Earlier versions only recorded usage for some saved chat responses. Keep those as a distinct source,
            // and never count a saved turn a second time if the transport already recorded its request.
            var calls = await db.Database.SqlQuery<Call>($$"""
                SELECT u."Id", u."FeatureId", u."Model", u."Operation", u."StartedAt", u."Outcome", u."InputTokens", u."OutputTokens", false AS "Historical"
                FROM development_usage u WHERE u."ProjectId" = {{projectId}} AND u."StartedAt" >= {{from}} AND u."StartedAt" <= {{now}}
                UNION ALL
                SELECT t.id, CASE WHEN pg_input_is_valid(t.reply->>'FocusFeatureId', 'uuid')
                                  THEN (t.reply->>'FocusFeatureId')::uuid END,
                       t.reply->'Model'->>'ModelId', 'Ask Prism', t.created_at, 'Saved chat response',
                       CASE WHEN length(t.reply->'Model'->>'InputTokens') <= 9 AND t.reply->'Model'->>'InputTokens' ~ '^[0-9]+$' THEN (t.reply->'Model'->>'InputTokens')::integer END,
                       CASE WHEN length(t.reply->'Model'->>'OutputTokens') <= 9 AND t.reply->'Model'->>'OutputTokens' ~ '^[0-9]+$' THEN (t.reply->'Model'->>'OutputTokens')::integer END, true
                FROM project_chat_turns t
                WHERE t.project_id = {{projectId}} AND t.created_at >= {{from}} AND t.created_at <= {{now}}
                    AND t.reply->>'Origin' IN ('IbmConversation', 'IbmDraft', 'IbmPlanning')
                    AND length(t.reply->'Model'->>'ModelId') <= 160 AND t.reply->'Model'->>'ModelId' ~ '^[A-Za-z0-9][A-Za-z0-9._/@-]*$'
                    AND NOT EXISTS (SELECT 1 FROM development_usage u WHERE u."ProjectId" = t.project_id AND u."CorrelationId" = t.id
                        AND u."Operation" IN ('Ask Prism', 'Feature specification'))
                ORDER BY "StartedAt" DESC, "Id" DESC LIMIT {{SampleLimit + 1}}
                """).ToListAsync(ct);
            var sample = calls.Take(SampleLimit).ToArray();
            var rates = await db.DevelopmentRates.AsNoTracking().Where(row => row.ProjectId == projectId)
                .ToDictionaryAsync(row => row.Model, row => new Rate(row.Model, row.InputUsdPerMillion, row.OutputUsdPerMillion), ct);
            var features = db.Features.AsNoTracking().Where(row => row.ProjectId == projectId);
            var ids = sample.Where(call => call.FeatureId.HasValue).Select(call => call.FeatureId!.Value).Distinct().ToArray();
            var names = await features.Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, row => row.Name, ct);
            var featureCount = await features.CountAsync(ct);
            var active = profiles.Find(IbmProfiles.CodingAgents)?.Describe().ModelId;

            var models = sample.Select(call => call.Model).Concat(rates.Keys).Concat(DevelopmentRateCatalog.Rates.Keys).Concat(active is null ? [] : [active])
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var reported = sample.Select(call => new ReportedCall(call, call.FeatureId is Guid id ? names.GetValueOrDefault(id) : null,
                Estimate(call, rates))).ToArray();
            return Results.Ok(new Report(from, now, featureCount, calls.Count > SampleLimit, Summarize(reported),
                reported.GroupBy(row => row.Call.FeatureId).Select(group => new FeatureSummary(group.Key, group.First().FeatureName, Summarize(group)))
                    .OrderByDescending(row => row.Totals.Calls).Take(100).ToArray(),
                reported.GroupBy(row => row.Call.Model).Select(group => new ModelSummary(group.Key, Summarize(group))).OrderByDescending(row => row.Totals.Calls).ToArray(),
                reported.Take(50).ToArray(), models, rates.Values.OrderBy(rate => rate.Model).ToArray(), active,
                DevelopmentRateCatalog.Rates, DevelopmentRateCatalog.Source, DevelopmentRateCatalog.CheckedOn));
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException) { return Unavailable(); }
    }

    /// <summary>Prefers project rates, including explicit zero rates. Never estimates from incomplete usage.</summary>
    private static decimal? Estimate(Call call, Dictionary<string, Rate> rates)
    {
        if (call.InputTokens is not int input || call.OutputTokens is not int output) return null;
        if (rates.GetValueOrDefault(call.Model) is { InputUsdPerMillion: decimal inputRate, OutputUsdPerMillion: decimal outputRate })
            return DevelopmentRateCatalog.EstimateUsd(input, output, inputRate, outputRate);
        return DevelopmentRateCatalog.Rates.GetValueOrDefault(call.Model)?.Estimate(input, output);
    }

    /// <summary>Stores the current estimation rates for this project and exact model.</summary>
    private static async Task<IResult> SaveRate(Guid projectId, Rate input, DevPrismDbContext db, CancellationToken ct)
    {
        var model = input.Model?.Trim();
        if (string.IsNullOrEmpty(model) || !IbmProfiles.ValidModel(model)) return Invalid("model", "Choose a valid model ID.");
        if (!ValidRate(input.InputUsdPerMillion) || !ValidRate(input.OutputUsdPerMillion))
            return Invalid("rate", "Enter both rates in USD per million tokens (0–100,000, at most six decimal places).");
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO development_rates ("ProjectId", "Model", "InputUsdPerMillion", "OutputUsdPerMillion")
                VALUES ({projectId}, {model}, {input.InputUsdPerMillion}, {input.OutputUsdPerMillion})
                ON CONFLICT ("ProjectId", "Model") DO UPDATE SET "InputUsdPerMillion" = EXCLUDED."InputUsdPerMillion",
                    "OutputUsdPerMillion" = EXCLUDED."OutputUsdPerMillion"
                """, ct);
            return Results.Ok(input with { Model = model });
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException) { return Unavailable(); }
    }

    private static bool ValidRate(decimal? rate) => rate is >= 0 and <= 100_000 && decimal.Round(rate.Value, 6) == rate;
    private static Totals Summarize(IEnumerable<ReportedCall> rows)
    {
        int calls = 0, missingUsage = 0, missingRate = 0, historical = 0, priced = 0;
        long input = 0, output = 0;
        decimal estimate = 0;
        foreach (var row in rows)
        {
            calls++;
            input += row.Call.InputTokens ?? 0;
            output += row.Call.OutputTokens ?? 0;
            if (row.Call.Historical) historical++;
            if (row.Call.InputTokens is null || row.Call.OutputTokens is null) missingUsage++;
            else if (row.EstimatedUsd is null) missingRate++;
            if (row.EstimatedUsd is decimal cost) { priced++; estimate += cost; }
        }
        return new(calls, input, output, missingUsage, missingRate, historical, priced, priced == 0 ? null : estimate);
    }

    private static IResult Invalid(string key, string message) => Results.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Development cost records are unavailable.");

    internal sealed record Rate(string? Model, decimal? InputUsdPerMillion, decimal? OutputUsdPerMillion);
    internal sealed record Call(Guid Id, Guid? FeatureId, string Model, string Operation, DateTimeOffset StartedAt, string Outcome,
        int? InputTokens, int? OutputTokens, bool Historical);
    internal sealed record ReportedCall(Call Call, string? FeatureName, decimal? EstimatedUsd);
    internal sealed record Totals(int Calls, long InputTokens, long OutputTokens, int MissingUsage, int MissingRate,
        int Historical, int Priced, decimal? EstimatedUsd);
    internal sealed record FeatureSummary(Guid? FeatureId, string? Name, Totals Totals);
    internal sealed record ModelSummary(string Model, Totals Totals);
    internal sealed record Report(DateTimeOffset From, DateTimeOffset To, int ProjectFeatures, bool Limited, Totals Totals,
        FeatureSummary[] Features, ModelSummary[] Models, ReportedCall[] Recent, string[] KnownModels, Rate[] Rates, string? ActiveModel,
        IReadOnlyDictionary<string, DevelopmentRateCatalog.ReferenceRate> ReferenceRates, string ReferenceSource, string ReferenceCheckedOn);
}
