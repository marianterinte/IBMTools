namespace DevPrism.Api.Ai;

using DevPrism.Api.Features;

/// <summary>Versioned web product defaults shared by specification, visual drafting and implementation.</summary>
internal static class WebFeaturePlaybook
{
    internal const string Version = "web-feature-v1";
    internal const string Baseline = """
        Web feature playbook (web-feature-v1): explicit requirements and applicable approved project rules take precedence over these defaults. Respect the current app's verified components, design tokens, data contracts and conventions. Preserve unrelated behavior and surface conflicts for review. Fill reversible gaps with clearly labeled assumptions; never override explicit fields, workflow, layout, labels or constraints. When evidence is missing, do not claim an existing route, schema, permission, design system or data. For user-facing changes, join the frontend workflow to backend behavior when applicable: actor and entry point, normal flow and feedback, validation and failure recovery, data source and persistence, and observable acceptance checks. Keep scope proportional to the request; a UI-only change does not require a new endpoint.
        """;

    internal static Pattern For(string request)
    {
        var terms = ProjectBrain.RetrievalTerms(request);
        if (terms.Contains("create") && terms.Contains("product")) return new("Product creation", """
            For a vague add-product request, default to an Add product action on the existing catalog and a responsive, accessible modal with a clear heading, labeled inputs, Cancel and Add product. Name and price are reasonable suggested fields if the schema is unknown. Use the existing media mechanism; if an image is requested, specify selection/preview and validation without inventing storage. If the user lists the fields, use those fields and do not add unrelated ones. Respect existing currency and price rules, or mark them for review when unknown. Validate in the UI and on the server, prevent double submission while saving, and keep values and feedback on failure. On successful persistence, close the dialog and show the new item without disrupting the existing list and filters. Include observable checks for success and invalid or failed saves. For a modal mockup, keep the catalog recognizable behind it and show a clear focal point, spacing, aligned fields and a primary action; do not replace an explicitly requested page, drawer or inline form with a modal.
            """);
        if (terms.Contains("search")) return new("Search and filtering", """
            Keep the existing list and controls; define what is matched, how search combines with current filters, how to clear it, and separate no results from loading and errors. Reuse the existing API and data flow; do not assume a new search service.
            """);
        if (terms.Contains("create") || terms.Contains("edit")) return new("Create or edit form", """
            Default to the app's existing form pattern. For short focused changes, prefer a responsive dialog if that fits the app and request. Define required data, client/server validation, pending and error feedback, and what updates when saving succeeds. Keep user input on recoverable failures.
            """);
        return new("Web feature", """
            Choose only the states relevant to this change, including keyboard/mobile behavior for interactive controls. Match the surrounding app visually, use readable hierarchy and a clearly labeled primary action, and make success and recovery observable.
            """);
    }

    internal sealed record Pattern(string Name, string Guidance);
}
