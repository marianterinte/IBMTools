// ADR-42. Deterministic planning and editing responses for the disposable managed-delivery E2E.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

internal sealed class ManagedDeliveryModel : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var messages = body.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        var system = messages[0].GetProperty("content").GetString()!;
        var user = messages.First(message => message.GetProperty("role").GetString() == "user");
        using var input = JsonDocument.Parse(user.GetProperty("content").GetString()!);
        object result;
        if (input.RootElement.TryGetProperty("sources", out var files))
        {
            const string path = "web/src/main.jsx";
            var feedback = input.RootElement.TryGetProperty("revisionFeedback", out var adjustment) && adjustment.ValueKind == JsonValueKind.String
                ? adjustment.GetString() : null;
            var (before, after) = feedback switch
            {
                "Fixture: fail the adjusted React build." => ("<p>Catalog preview is ready.</p>", "<p>Broken revision"),
                "Make the confirmation visually prominent." => ("<p>Catalog preview is ready.</p>", "<p><strong>Catalog preview is ready.</strong></p>"),
                "Move the prominent confirmation into a footer." => ("<p><strong>Catalog preview is ready.</strong></p>", "<footer><strong>Catalog preview is ready.</strong></footer>"),
                null => ("<p>Aplicația React rulează.</p>", "<p>Catalog preview is ready.</p>"),
                _ => throw new InvalidOperationException("Unexpected fixture feedback."),
            };
            var source = files.EnumerateArray().Single(item => item.GetProperty("path").GetString() == path).GetProperty("text").GetString()!;
            if (!source.Contains(before, StringComparison.Ordinal)) throw new InvalidOperationException("The expected tested source was not supplied.");
            result = new { edits = new[] { new { path, before, after } } };
        }
        else
        {
            if (!system.Contains("managed .NET + React starter", StringComparison.Ordinal))
                throw new InvalidOperationException("The reviewed prompt must identify the correct runner.");
            result = new
            {
                kind = "proposal", message = "Review the catalog welcome change.",
                proposal = new
                {
                    kind = "feature", title = "Catalog welcome", description = "Replace the React welcome text without changing API health.",
                    acceptanceCriteria = new[] { "The React page displays Catalog preview is ready.", "The health endpoint remains intact." },
                    assumptions = Array.Empty<string>(),
                    tasks = new[]
                    {
                        new { id = "web", area = "frontend", title = "Change welcome copy", details = "Update the paragraph on the React page.", dependsOn = Array.Empty<string>() },
                        new { id = "qa", area = "qa", title = "Check the starter", details = "Build React and keep the API health check working.", dependsOn = new[] { "web" } },
                    },
                },
            };
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
        {
            choices = new[] { new { finish_reason = "stop", message = new { content = JsonSerializer.Serialize(result) } } },
        }) };
    }
}
