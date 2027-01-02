// Copied only into the disposable E2E build. Never registered in the shipped application.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevPrism.Api.Ai;

internal sealed class CumulativeModel : HttpMessageHandler
{
    internal static IbmProfiles Profile(string storage)
    {
        var profiles = new IbmProfiles(storage);
        var error = profiles.Find(IbmProfiles.CodingAgents)!.Update(new IbmProfiles.Edit
        {
            Client = "opencode", ModelId = "fixture-model", ApiKey = "cumulative-fixture-only-credential",
        });
        return error is null ? profiles : throw new InvalidOperationException(error);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var user = body.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
        const string path = "web/src/main.jsx";
        using var input = JsonDocument.Parse(user);
        if (input.RootElement.TryGetProperty("providerFacts", out var providerFacts))
        {
            var feature = providerFacts.EnumerateArray().First(fact => fact.GetProperty("kind").GetString() == "registry-feature"
                && fact.GetProperty("summary").GetString()!.Contains("Fixture menu hours", StringComparison.Ordinal));
            return Reply(new { claims = new[] { new { text = "The feature displays the kitchen opening hours.",
                evidence = new[] { feature.GetProperty("id").GetInt32() } } }, limits = new[] { "Simulated IBM response." } });
        }
        if (input.RootElement.TryGetProperty("context", out var designContext))
        {
            var sourceRequest = input.RootElement.GetProperty("request");
            if (sourceRequest.TryGetProperty("title", out var existingTitle) && existingTitle.GetString() is { } existingLabel
                && existingLabel.StartsWith("Prism E2E existing feature ", StringComparison.Ordinal))
                return Reply(new { width = 480, height = 360, background = "#FFFFFF", layers = new object[] {
                    new { kind = "rect", x = 0, y = 0, width = 480, height = 64, color = "#F2F4F8" },
                    new { kind = "text", x = 12, y = 12, width = 380, height = 40, color = "#111111", text = "Editable product heading", fontSize = 24 },
                } });
            if (sourceRequest.TryGetProperty("title", out var canvasTitle) && canvasTitle.GetString() is { } label
                && label.StartsWith("Prism E2E frame ", StringComparison.Ordinal))
            {
                var library = input.RootElement.GetProperty("penpotLibrary");
                var token = library.GetProperty("tokens").EnumerateArray().Single(value => value.GetProperty("name").GetString() == "brand.accent");
                var assets = library.GetProperty("assets").EnumerateArray().ToArray();
                return Reply(new { width = 640, height = 420, background = "#FFFFFF", layers = new object[] {
                    new { kind = "text", x = 36, y = 36, width = 400, height = 44, color = token.GetProperty("value").GetString(),
                        colorToken = "brand.accent", text = label, fontSize = 24 },
                    new { kind = "asset", x = 64, y = 150, width = 32, height = 32, color = "#ee5500",
                        assetId = assets.First(value => value.GetProperty("kind").GetString() == "component" && value.GetProperty("name").GetString() == "Fixture icon").GetProperty("id").GetGuid() },
                    new { kind = "asset", x = 124, y = 150, width = 64, height = 64, color = "#ee5500",
                        assetId = assets.First(value => value.GetProperty("kind").GetString() == "image" && value.GetProperty("name").GetString() == "Fixture image").GetProperty("id").GetGuid() },
                } });
            }
            var evidence = designContext.GetProperty("evidence").EnumerateArray().ToArray();
            bool Has(string kind, string text) => evidence.Any(fact => fact.GetProperty("kind").GetString() == kind
                && fact.GetProperty("summary").GetString()!.Contains(text, StringComparison.Ordinal));
            if (designContext.GetProperty("projectName").GetString() != "Piese auto" || !Has("prism-feature", "After the existing hero")
                || !Has("repository-ui", "Piese auto") || !Has("repository-style", "--auto-accent")
                || !Has("repository-application", "/api/parts") || !Has("repository-schema", "part_number")
                || user.Contains("Synthetic excluded record", StringComparison.Ordinal) || user.Contains("synthetic-seed-row", StringComparison.Ordinal))
                throw new InvalidOperationException("The feature design prompt did not carry the expected project-scoped evidence.");
            if (input.RootElement.TryGetProperty("purpose", out var purpose) && purpose.GetString() == "feature-fit")
            {
                var cited = sourceRequest.GetProperty("idea").GetString()!.Contains("fixture-invalid-citation", StringComparison.Ordinal)
                    ? new[] { evidence.Length + 1 }
                    : evidence.Where(item => item.GetProperty("kind").GetString() is "repository-ui" or "repository-schema")
                        .Select(item => item.GetProperty("id").GetInt32()).ToArray();
                return Reply(new { fit = "fits", summary = "Use the existing homepage and the committed catalog contract.",
                    evidenceIds = cited, assumptions = new[] { "Reuse the current homepage layout." } });
            }
            if (sourceRequest.TryGetProperty("idea", out _) && input.RootElement.GetProperty("assessment").GetProperty("fit").GetString() != "fits")
                throw new InvalidOperationException("The specification did not receive the preceding fit review.");
            return sourceRequest.TryGetProperty("idea", out _) ? Reply(new { title = "Catalog piese auto",
                description = "Afișează catalogul după hero și folosește /api/parts.", criteria = new[] { "Afișează numărul piesei.", "Tratează lista goală." } })
                : Reply(new { width = 480, height = 360, background = "#FFFFFF", layers = new object[] {
                    new { kind = "rect", x = 0, y = 0, width = 480, height = 80, color = "#EE4400" },
                    new { kind = "text", x = 12, y = 12, width = 350, height = 40, color = "#111111", text = "Catalog piese auto", fontSize = 24 },
                } });
        }
        var title = input.RootElement.GetProperty("proposal").GetProperty("title").GetString();
        var source = input.RootElement.GetProperty("sources").EnumerateArray().Single(item => item.GetProperty("path").GetString() == path)
            .GetProperty("text").GetString()!;
        var (anchor, replacement) = title switch
        {
            "Catalog heading" => ("<h2>Dishes</h2>", "<h2>Product catalog</h2>"),
            "Catalog search" => ("<h2>Product catalog</h2>", "<h2>Product catalog</h2>\n    <label>Search products <input value={query} onChange={event => setQuery(event.target.value)} /></label>"),
            "Catalog empty state" => ("<ul>{dishes.filter(", "<ul aria-label=\"Matching products\">{dishes.filter("),
            "Catalog count" => ("<ul aria-label=\"Matching products\">", "<ul aria-label=\"Matching products\" data-testid=\"catalog-results\">"),
            _ => throw new InvalidOperationException("Unexpected fixture brief."),
        };
        if (!source.Contains(anchor, StringComparison.Ordinal)) throw new InvalidOperationException("The preceding feature is missing from the reviewed base.");
        object Edit(string before, string after) => new { path, before, after };
        var edits = new List<object> { Edit(anchor, replacement) };
        if (title == "Catalog search")
        {
            edits.Add(Edit("const [failed, setFailed] = useState(false)", "const [failed, setFailed] = useState(false)\n  const [query, setQuery] = useState('')"));
            edits.Add(Edit("<ul>{dishes.map(", "<ul>{dishes.filter(dish => dish.name.toLowerCase().includes(query.toLowerCase())).map("));
        }
        if (title == "Catalog empty state")
        {
            edits.Add(Edit("</main>", "{dishes && !dishes.some(dish => dish.name.toLowerCase().includes(query.toLowerCase())) ? <p>No matching products.</p> : null}\n  </main>"));
        }
        if (title == "Catalog count")
            edits.Add(Edit("</main>", "{dishes ? <output aria-label=\"Result count\">{dishes.filter(dish => dish.name.toLowerCase().includes(query.toLowerCase())).length}</output> : null}\n  </main>"));
        return Reply(new { edits });
    }

    private static HttpResponseMessage Reply(object content) => new(HttpStatusCode.OK) { Content = JsonContent.Create(new
        {
            choices = new[] { new { finish_reason = "stop", message = new { content = JsonSerializer.Serialize(content) } } },
        }) };
}
