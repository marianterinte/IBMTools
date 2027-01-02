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
        if (system.StartsWith("Suggest useful next product features", StringComparison.Ordinal))
        {
            var context = input.RootElement;
            var facts = context.GetProperty("facts").EnumerateArray().ToArray();
            var focus = context.GetProperty("focus").GetString();
            if (request.Content is null || facts.Length == 0 || facts.Any(fact => fact.GetProperty("text").GetString()!.Contains("EXCLUDED_FIXTURE_CONTENT")))
                throw new InvalidOperationException("Expected nonempty, filtered suggestion evidence.");
            if (focus == "provider failure") return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            if (focus == "reservations" && facts.Any(fact => fact.GetProperty("kind").GetString()!.StartsWith("repository-")))
                throw new InvalidOperationException("A registry-only request must not include source code.");
            var id = facts[0].GetProperty("id").GetInt32();
            result = new { suggestions = focus == "reservations" ? new[] { Draft("Cancel a reservation", "cancel", "reservation", id) }
                : new[] { Draft("Product details", "details", "product", id), Draft("Duplicate product details", "detalii", "produs", id),
                    Draft("Remove a product", "delete", "product", id), Draft("Sort products by price", "sort", "product", id),
                    Draft("Filter products by availability", "filter", "product", id), Draft("Invented evidence", "invent", "fact", 99999) } };

            static object Draft(string title, string action, string subject, int id) => new { kind = "new", area = "Product workflow", action, subject, title,
                description = "Add the requested behavior to the existing user flow.", criteria = new[] { "The requested operation succeeds for a valid record.",
                    "An unavailable record displays a clear message." }, why = "The observed workflow can be extended with this next step.",
                sourceIds = new[] { id }, questions = Array.Empty<string>() };
        }
        else if (input.RootElement.TryGetProperty("sources", out var files))
        {
            const string path = "web/src/main.jsx";
            var feedback = input.RootElement.TryGetProperty("revisionFeedback", out var adjustment) && adjustment.ValueKind == JsonValueKind.String
                ? adjustment.GetString() : null;
            const string welcome = "web/src/components/CatalogWelcome.jsx";
            const string footer = "web/src/components/CatalogFooter.jsx";
            if (!system.Contains("web/src/components/", StringComparison.Ordinal) || !system.Contains("api/Endpoints/", StringComparison.Ordinal))
                throw new InvalidOperationException("The managed implementation must expose both module scopes.");
            if (feedback is null)
            {
                if (input.RootElement.GetProperty("proposal").GetProperty("title").GetString() == "Catalog welcome from Penpot")
                {
                    var design = input.RootElement.GetProperty("reviewedPenpotDesign");
                    if (!design.GetProperty("layers").EnumerateArray().Any(layer => layer.GetProperty("name").GetString() == "Catalog preview is ready."))
                        throw new InvalidOperationException("The implementation request did not contain the reviewed Penpot text layer.");
                }
                const string root = "createRoot(document.getElementById('root')).render(<App />)";
                result = new
                {
                    edits = new[] { new { path, before = ReadSource(path).Trim(), after = $"import React from 'react'\nimport {{ createRoot }} from 'react-dom/client'\nimport App from './App.jsx'\n\n{root}" } },
                    newFiles = new Dictionary<string, string> {
                        ["web/src/App.jsx"] = "import React from 'react'\nimport HomePage from './pages/HomePage.jsx'\nexport default function App() { return <HomePage /> }\n",
                        ["web/src/pages/HomePage.jsx"] = ReadSource(path).Replace("import { createRoot } from 'react-dom/client'", "import CatalogWelcome from '../components/CatalogWelcome.jsx'", StringComparison.Ordinal)
                            .Replace("function App()", "export default function HomePage()", StringComparison.Ordinal)
                            .Replace("<p>Aplicația React rulează.</p>", "<CatalogWelcome />", StringComparison.Ordinal)
                            .Replace("<main style={{ maxWidth: '42rem', margin: '12vh auto', padding: '0 1.5rem', fontFamily: 'system-ui, sans-serif' }}>", "<main className=\"catalog-home\">", StringComparison.Ordinal)
                            .Replace(root, "", StringComparison.Ordinal),
                        [welcome] = "import React from 'react'\nimport './CatalogWelcome.css'\nexport default function CatalogWelcome() { return <p>Catalog preview is ready.</p> }\n",
                        ["web/src/components/CatalogWelcome.css"] = ".catalog-home { max-width: 42rem; margin: 12vh auto; padding: 0 1.5rem; font-family: system-ui, sans-serif; }\n",
                    },
                };
            }
            else
            {
                var (before, after) = feedback switch
                {
                    "Fixture: reject a non-source file." => ("<p>Catalog preview is ready.</p>", "<p>Should not be saved</p>"),
                    "Fixture: fail the adjusted React build." => ("<p>Catalog preview is ready.</p>", "<p>Broken revision"),
                    "Fixture: embed the feature stylesheet." => ("<p>Catalog preview is ready.</p>", "<><style>{'p { color: red }'}</style><p>Catalog preview is ready.</p></>"),
                    "Fixture: put two components in one file." => ("<p>Catalog preview is ready.</p>", "<Confirmation />"),
                    "Fixture: put new UI in the entry point." => ("<p>Catalog preview is ready.</p>", "<p>Catalog preview is ready.</p>"),
                    "Fixture: put a new route in Program.cs." => ("<p>Catalog preview is ready.</p>", "<p>Catalog preview is ready.</p>"),
                    "Expose the catalog status through a separate endpoint module." => ("<p>Catalog preview is ready.</p>", "<p>Catalog preview is ready.</p>"),
                    "Fixture: remove an existing catalog entry." => ("<strong>Catalog preview is ready.</strong>", "<strong>Catalog preview is ready.</strong>"),
                    "Make the confirmation visually prominent." => ("<p>Catalog preview is ready.</p>", "<p><strong>Catalog preview is ready.</strong></p>"),
                    "Move the prominent confirmation into a footer." => ("<p><strong>Catalog preview is ready.</strong></p>", "<CatalogFooter />"),
                    _ => throw new InvalidOperationException("Unexpected fixture feedback."),
                };
                if (feedback != "Fixture: remove an existing catalog entry." && !ReadSource(welcome).Contains(before, StringComparison.Ordinal))
                    throw new InvalidOperationException("The expected component was not supplied.");
                var edits = new List<object> { new { path = welcome, before, after } };
                var newFiles = new Dictionary<string, string>();
                if (feedback == "Fixture: put two components in one file.")
                    edits.Add(new { path = welcome, before = "import './CatalogWelcome.css'", after = "import './CatalogWelcome.css'\nconst Confirmation = () => <p>Catalog preview is ready.</p>" });
                if (feedback == "Fixture: put new UI in the entry point.")
                    edits = [new { path, before = ".render(<App />)", after = ".render(<main><App /></main>)" }];
                if (feedback == "Fixture: put a new route in Program.cs.")
                    edits = [new { path = "api/Program.cs", before = "app.Run();", after = "app.MapGet(\"/api/catalog\", () => \"ready\");\napp.Run();" }];
                if (feedback == "Expose the catalog status through a separate endpoint module.")
                {
                    edits = [new { path = "api/Program.cs", before = "app.Run();", after = "app.MapCatalogEndpoints();\napp.Run();" }];
                    newFiles.Add("api/Endpoints/CatalogEndpoints.cs", """
                        internal static class CatalogEndpoints
                        {
                            internal static void MapCatalogEndpoints(this WebApplication app) =>
                                app.MapGet("/api/catalog", () => Results.Ok(new { status = "ready" }));
                        }
                        """);
                }
                if (feedback == "Move the prominent confirmation into a footer.")
                {
                    edits.Add(new { path = welcome, before = "import React from 'react'", after = "import React from 'react'\nimport CatalogFooter from './CatalogFooter.jsx'" });
                    newFiles.Add(footer, "import React from 'react'\nexport default function CatalogFooter() { return <footer><strong>Catalog preview is ready.</strong></footer> }\n");
                }
                if (feedback == "Fixture: remove an existing catalog entry.")
                    edits = [new { path = "api/Endpoints/CatalogEndpoints.cs", before = "status = \"ready\"", after = "status = \"empty\"" }];
                if (feedback == "Fixture: reject a non-source file.") newFiles.Add("web/package.json", "{}\n");
                result = new { edits, newFiles };
            }
            string ReadSource(string filePath) => files.EnumerateArray().Single(item => item.GetProperty("path").GetString() == filePath).GetProperty("text").GetString()!;
        }
        else if (input.RootElement.TryGetProperty("context", out _) && input.RootElement.TryGetProperty("request", out var designRequest)
            && designRequest.GetProperty("title").GetString() == "Catalog welcome from Penpot")
        {
            result = new { width = 640, height = 400, background = "#FFFFFF", layers = new object[] {
                new { kind = "rect", x = 24, y = 24, width = 592, height = 96, color = "#F0F4FF", radius = 8 },
                new { kind = "text", x = 40, y = 48, width = 520, height = 40, color = "#17264D", text = "Catalog preview is ready.", fontSize = 24 },
            } };
        }
        else
        {
            if (!system.Contains("managed .NET + React starter", StringComparison.Ordinal) || !system.Contains("web/src/components/", StringComparison.Ordinal))
                throw new InvalidOperationException("The reviewed prompt must identify the correct runner.");
            if (input.RootElement.GetProperty("message").GetString() == "Adjust the catalog welcome copy."
                && !input.RootElement.GetProperty("facts").EnumerateArray().Any(fact => fact.GetProperty("kind").GetString() == "reuse-candidate"
                    && fact.GetProperty("label").GetString() == "web/src/components/CatalogWelcome.jsx"))
                throw new InvalidOperationException("The new plan must highlight the existing catalog component for reuse.");
            result = new
            {
                kind = "proposal", message = "Review the catalog welcome change.",
                proposal = new
                {
                    kind = "feature", title = "Catalog welcome", description = "Compose a catalog homepage from React components without changing API health.",
                    acceptanceCriteria = new[] { "The React page displays Catalog preview is ready.", "The health endpoint remains intact." },
                    assumptions = Array.Empty<string>(),
                    tasks = new[]
                    {
                        new { id = "web", area = "frontend", title = "Compose the homepage", details = "Move the page and welcome section into source modules, keeping the entry point small.", dependsOn = Array.Empty<string>() },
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
