// ADR-39. Public list-price benchmarks for the model IDs used by Prism.
namespace DevPrism.Api.Projects;

/// <summary>Provides OpenAI Standard list prices in USD per million tokens, independent of IBM billing.</summary>
internal static class DevelopmentRateCatalog
{
    internal const string Source = "https://developers.openai.com/api/docs/pricing#standard";
    internal const string CheckedOn = "2026-12-18";
    private const int LongContextThreshold = 272_000;

    internal static readonly IReadOnlyDictionary<string, ReferenceRate> Rates = new Dictionary<string, ReferenceRate>(StringComparer.Ordinal)
    {
        ["gpt-5.1"] = new(1.25m, 10m),
        ["gpt-5.6-terra"] = new(2m, 12m, 4m, 18m, LongContextThreshold),
        ["gpt-6-luna"] = new(0.10m, 0.50m, 0.20m, 0.75m, LongContextThreshold),
        ["gpt-6.1-sol"] = new(2m, 10m, 4m, 15m, LongContextThreshold),
        ["gpt-6.1-terra"] = new(1m, 5m, 2m, 7.50m, LongContextThreshold),
        ["gpt-6.2-sol"] = new(2m, 10m, 4m, 15m, LongContextThreshold),
    };

    internal sealed record ReferenceRate(decimal InputUsdPerMillion, decimal OutputUsdPerMillion,
        decimal? LongInputUsdPerMillion = null, decimal? LongOutputUsdPerMillion = null, int? LongContextAbove = null)
    {
        /// <summary>Applies the selected tier to all input and output tokens of a single request.</summary>
        internal decimal Estimate(int input, int output) => LongContextAbove is int threshold && input > threshold
            && LongInputUsdPerMillion is decimal longInput && LongOutputUsdPerMillion is decimal longOutput
            ? EstimateUsd(input, output, longInput, longOutput)
            : EstimateUsd(input, output, InputUsdPerMillion, OutputUsdPerMillion);
    }

    internal static decimal EstimateUsd(int input, int output, decimal inputRate, decimal outputRate) =>
        (input * inputRate + output * outputRate) / 1_000_000m;
}
