// Spec: Documentation V2.0/04-design-si-livrare.md. Reads of design references fixed in saved delivery plans.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Shows a stored design link without making a provider call or claiming file access.</summary>
    private static Task<IResult> ReadWizardDesignLink(Guid projectId, Guid featureId, DevPrismDbContext db, IConfiguration configuration,
        CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        if (row is null) return Results.NotFound();
        var target = ReadWizardSnapshot(row);
        if (target.BriefDesign is { } link && TryBriefDesign(link.Provider, link.ScopeKey, out var design))
        {
            CanvasLayout? layout = null;
            if (link is { Direct: false, OperationId: Guid operation, FrameId: Guid frameId })
            {
                var receipt = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId
                    && item.Id == operation && item.State == "DesignConfirmed", ct);
                if (receipt is not null && ReadWizardSnapshot(receipt).PenpotAttempt is { } attempt
                    && attempt.FrameId == frameId && attempt.SavedFeatureId == featureId
                    && (attempt.ConfirmedLayout ?? attempt.Layout) is { } savedLayout && ValidCanvas(savedLayout)) layout = savedLayout;
            }
            return Results.Ok(new WizardDesign(link.FrameId is null ? "LinkOnly" : "FrameLinked",
                link.FrameId is Guid frame && !SourceSelection.TryPenpotBoard(design.SourceUrl, out _)
                    ? $"{design.SourceUrl}&board-id={frame:D}" : design.SourceUrl, null, Provider: design.Provider,
                Layout: layout, CanRecreate: row.State == "BriefSaved" && row.Publication is null && target.ManualBrief
                    && link.FrameId is not null && link.OperationId is not null));
        }
        return target.DesignId is { } id && await LoadWizardFrame(projectId, id, db, ct) is { } source
            ? Results.Ok(new WizardDesign("NotChecked", source.SourceUrl, null)) : Results.NotFound();
    });

    /// <summary>Reads either metadata or an image on demand, never both and never sends the result to IBM.</summary>
    private static Task<IResult> ReadWizardDesign(Guid projectId, Guid featureId, bool? preview, DevPrismDbContext db, IConfiguration configuration,
        McpSessionState sessions, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (await FeatureFrame(projectId, featureId, db, ct) is not { } source) return Results.NotFound();
        WizardDesign Result(string status, string[]? layers = null, byte[]? png = null, long? retry = null) =>
            new(status, source.SourceUrl, clock.GetUtcNow(), layers, png, RetryAfterSeconds: retry);
        if (!sessions.Operation.Wait(0)) return McpOperations.Busy();
        try
        {
            var profile = await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct);
            if (!profile.Enabled || profile.Endpoint is null || sessions.Token(profile) is not { } token) return Results.Ok(Result("SignInRequired"));
            if (sessions.FigmaCooldown() is { } wait) return Results.Ok(Result("RateLimited", retry: wait));
            var result = await McpRemote.Check(profile, token, source, ct, figmaMetadata: preview != true, figmaScreenshot: preview == true);
            if (profile != await McpProfiles.Effective(db, projectId, SourceSelection.Figma, ct)) return McpProfiles.Conflict();
            if (await FeatureFrame(projectId, featureId, db, ct) != source) return Results.NotFound();
            sessions.Set(profile, result.Status, result.Status is "SignInRequired" or "AccessDenied" ? null : token);
            return Results.Ok(Result(result.SourceStatus ?? result.Status, result.Layers, result.Png,
                result.Status == "RateLimited" ? sessions.PauseFigma(result.RetryAfterSeconds) : null));
        }
        finally { sessions.Operation.Release(); }
    });

    /// <summary>Resolves only the saved Figma frame for the feature currently being viewed.</summary>
    private static async Task<SourceSelection?> FeatureFrame(Guid projectId, Guid featureId, DevPrismDbContext db, CancellationToken ct)
    {
        var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        return row is not null && ReadWizardSnapshot(row).DesignId is { } id ? await LoadWizardFrame(projectId, id, db, ct) : null;
    }

    /// <summary>Resolves authorized node links without widening the project's provider scope.</summary>
    private static async Task<SourceSelection?> LoadWizardFrame(Guid projectId, Guid id, DevPrismDbContext db, CancellationToken ct)
    {
        var key = await SourceSelectionEndpoints.SavedSelections(db, projectId).Where(row => row.Id == id && row.Provider == SourceSelection.Figma)
            .Select(row => row.ScopeKey).SingleOrDefaultAsync(ct);
        return key is not null && key.Contains("?node-id=", StringComparison.Ordinal) && SourceSelection.TryRead(SourceSelection.Figma, key, out var source)
            ? source : null;
    }
}
