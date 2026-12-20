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
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
        {
            choices = new[] { new { finish_reason = "stop", message = new { content = JsonSerializer.Serialize(new { edits }) } } },
        }) };
    }
}
