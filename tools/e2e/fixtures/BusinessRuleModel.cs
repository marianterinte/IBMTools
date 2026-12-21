// Registered only in the disposable business-rule E2E host. No outbound HTTP.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

internal sealed class BusinessRuleModel : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var messages = body.RootElement.GetProperty("messages");
        if (!messages[0].GetProperty("content").GetString()!.Contains("Compare the proposed business requirement", StringComparison.Ordinal))
            throw new InvalidOperationException("An unexpected model call was attempted by the business-rule test.");
        using var input = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
        var proposed = input.RootElement.GetProperty("proposed").GetString()!;
        const string sourceQuote = "Adjacent reservations are allowed when their time ranges do not overlap.";
        const string proposedQuote = "Reject a booking if it begins at the precise end of another reservation.";
        var sources = input.RootElement.GetProperty("sources").EnumerateArray().ToArray();
        var rule = sources.FirstOrDefault(item => item.GetProperty("text").GetString()!.Contains(sourceQuote, StringComparison.Ordinal));
        var invalid = proposed.Contains("fixture rejects invented quotes", StringComparison.Ordinal);
        object[] matches = proposed.Contains(proposedQuote, StringComparison.Ordinal) && rule.ValueKind == JsonValueKind.Object
            ? [new { source = rule.GetProperty("source").GetInt32(), kind = "conflict", proposedQuote,
                sourceQuote = invalid ? "This quote does not exist in the source." : sourceQuote,
                reason = "For the same room and exact boundary, one rule allows the next booking and the other rejects it.",
                test = "Book from 10:00 to 11:00, then from 11:00 to 12:00." }]
            : [];
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { choices = new[]
        { new { message = new { content = JsonSerializer.Serialize(new { matches }) } } } }) };
    }
}
