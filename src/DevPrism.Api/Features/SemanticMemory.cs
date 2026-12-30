// Documentation V3/09-detectare-conflicte-semantice.md — scoped preview, explicit model consent, short-lived review receipt.
namespace DevPrism.Api.Features;

using System.Security.Cryptography;
using System.Text.Json;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using static DevPrism.Api.Ai.OpenCodeModelProbe;

internal static class SemanticMemory
{
    private const int Limit = 8;

    internal static void MapSemanticMemory(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId:guid}/feature-memory/settings", ReadSettings).Produces<Settings>().Produces(404);
        api.MapPut("/projects/{projectId:guid}/feature-memory/settings", SaveSettings).Produces<Settings>().Produces(404).ProducesProblem(409);
        api.MapPost("/projects/{projectId:guid}/feature-memory/semantic", CheckDraft).AllowProjectMember();
        api.MapPost("/projects/{projectId:guid}/features/{featureId:guid}/team-delivery/semantic", CheckSaved).AllowProjectMember();
    }

    internal sealed record Settings(bool Enabled, bool Allowed);
    internal sealed record SettingsChange(bool Enabled, bool Expected);

    private static bool Allowed(IConfiguration config, Guid projectId) =>
        config.GetValue<bool?>("ProjectIntelligence:SemanticAnalysisAllowed") is not false
        && config.GetValue<bool?>($"ProjectIntelligence:SemanticProjects:{projectId:D}") is not false;

    private static async Task<IResult> ReadSettings(Guid projectId, DevPrismDbContext db, IConfiguration config, CancellationToken ct)
    {
        var enabled = await WorkspaceAccess.Visible(db).Where(project => project.Id == projectId)
            .Select(project => (bool?)(project.SemanticAnalysisEnabled ?? true)).SingleOrDefaultAsync(ct);
        return enabled is bool value ? Results.Ok(new Settings(value, Allowed(config, projectId))) : Results.NotFound();
    }

    private static async Task<IResult> SaveSettings(Guid projectId, SettingsChange input, DevPrismDbContext db, IConfiguration config, CancellationToken ct)
    {
        var project = await WorkspaceAccess.Visible(db).SingleOrDefaultAsync(item => item.Id == projectId, ct);
        if (project is null) return Results.NotFound();
        if (!Allowed(config, projectId)) return Results.Problem(statusCode: 409, title: "Workstation policy disables semantic analysis for this project.");
        if (input.Expected != (project.SemanticAnalysisEnabled ?? true)) return SettingsChanged();
        project.SemanticAnalysisEnabled = input.Enabled;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return SettingsChanged(); }
        return Results.Ok(new Settings(input.Enabled, true));
    }

    private static IResult SettingsChanged() => Results.Problem(statusCode: 409, title: "Project settings changed. Reload and try again.");

    private static Task<bool> Enabled(Guid projectId, DevPrismDbContext db, CancellationToken ct) =>
        WorkspaceAccess.Visible(db).AnyAsync(project => project.Id == projectId && project.SemanticAnalysisEnabled != false, ct);

    private static Task<IResult> CheckDraft(Guid projectId, Input input, DevPrismDbContext db, IConfiguration config,
        IbmProfiles profiles, OpenCodeModelProbe model, IMemoryCache cache, CancellationToken ct) =>
        Check(projectId, null, input, db, config, profiles, model, cache, ct);

    private static Task<IResult> CheckSaved(Guid projectId, Guid featureId, Input input, DevPrismDbContext db, IConfiguration config,
        IbmProfiles profiles, OpenCodeModelProbe model, IMemoryCache cache, CancellationToken ct) =>
        Check(projectId, featureId, input, db, config, profiles, model, cache, ct);

    private static async Task<IResult> Check(Guid projectId, Guid? featureId, Input input, DevPrismDbContext db, IConfiguration config,
        IbmProfiles profiles, OpenCodeModelProbe model, IMemoryCache cache, CancellationToken ct)
    {
        if (!Allowed(config, projectId)) return Results.Problem(statusCode: 409, title: "Workstation policy disables semantic analysis for this project. Local discovery remains available.");
        if (db.WorkspaceUserId is not Guid actor) return Results.Unauthorized();
        ProbeCredentialFor(profiles, out var credential);
        if (credential is null) return Results.Problem(statusCode: 409, title: "Configure an approved IBM OpenCode model first.");
        if (featureId is null && Clean(input.Text) is not { Length: >= 8 and <= 3200 })
            return Results.Problem(statusCode: 400, title: "Enter 8–3,200 characters to analyze.");
        try
        {
            if (!await Enabled(projectId, db, ct))
                return Results.Problem(statusCode: 409, title: "Semantic analysis is off in Project settings. Local discovery remains available.");
            var batch = await Prepare(projectId, featureId, input.Text, input.ExcludeFeatureId, credential.ModelId, db, ct);
            if (batch is null) return Results.NotFound();
            if (Sensitive(batch.Proposed, credential.ApiKey) || batch.Sources.Any(item => Sensitive(item.Text, credential.ApiKey)))
                return Results.Problem(statusCode: 400, title: "The proposal or a selected source contains sensitive input. Nothing was sent.");
            if (input.Batch is null && !input.AllowIbm) return Results.Ok(batch);
            if (!input.AllowIbm || input.Batch != batch.Version || input.ExpectedModel != batch.Model)
                return Stale();
            if (batch.Sources.Length == 0) return Results.Ok(new Analysis(null, [], batch.Partial));
            var observed = await model.CompareBusinessRules(credential, batch.Proposed,
                batch.Sources.Select(item => new SemanticExcerpt(item.Id, item.Text)).ToArray(),
                new(projectId, "SemanticConflictAnalysis", featureId, Actor: actor), ct);
            if (observed.State != TestState.Succeeded) return Results.Problem(statusCode: observed.State == TestState.RateLimited ? 429 : 502,
                title: $"Semantic analysis did not complete ({observed.State}). Local discovery remains available.");
            ProbeCredentialFor(profiles, out var current);
            if (current?.ModelId != credential.ModelId || current.ApiKey != credential.ApiKey
                || !Allowed(config, projectId) || !await Enabled(projectId, db, ct)
                || (await Prepare(projectId, featureId, input.Text, input.ExcludeFeatureId, credential.ModelId, db, ct))?.Version != batch.Version)
                return Stale();
            var matches = observed.Matches!.Select(match =>
            {
                var source = batch.Sources.Single(item => item.Id == match.Source);
                var evidenceKey = Fingerprint(new { projectId, featureId, batch.Proposed, source.Kind, source.SourceId, source.Revision,
                    match.ProposedQuote, match.SourceQuote, MatchKind = match.Kind });
                return new Candidate(source, match.Kind, match.ProposedQuote, match.SourceQuote, match.Reason, match.Test, evidenceKey);
            }).ToArray();
            Guid? receipt = null;
            if (featureId is Guid saved && matches.Length > 0)
            {
                receipt = Guid.NewGuid();
                cache.Set((actor, projectId, saved, typeof(SemanticMemory)), new Receipt(receipt.Value, batch, matches), TimeSpan.FromMinutes(10));
            }
            return Results.Ok(new Analysis(receipt, matches, batch.Partial));
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        { return Results.Problem(statusCode: 503, title: "Project memory is unavailable. No result was confirmed."); }
    }

    internal static async Task<Candidate?> Resolve(Guid projectId, Guid featureId, Guid actor, Guid receiptId, int source,
        DevPrismDbContext db, IMemoryCache cache, CancellationToken ct)
    {
        if (!cache.TryGetValue<Receipt>((actor, projectId, featureId, typeof(SemanticMemory)), out var receipt) || receipt?.Id != receiptId)
            return null;
        var current = await Prepare(projectId, featureId, null, null, receipt.Batch.Model, db, ct);
        return current?.Version == receipt.Batch.Version ? receipt.Matches.SingleOrDefault(item => item.Source.Id == source) : null;
    }

    private static async Task<Batch?> Prepare(Guid projectId, Guid? featureId, string? text, Guid? exclude, string model,
        DevPrismDbContext db, CancellationToken ct)
    {
        object? savedVersion = null;
        if (featureId is Guid saved)
        {
            var feature = await db.Features.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == saved, ct);
            if (feature is null) return null;
            var row = await db.TeamFeatureWork.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == saved, ct);
            var criteria = row is null ? [] : TeamWorkData.Read(row).Criteria;
            text = string.Join('\n', new[] { feature.Name, feature.Description }.Concat(criteria.Select(item => item.Text)));
            savedVersion = new { feature.Id, feature.Version, feature.LifecycleRevision, criteria = criteria.Select(item => new { item.Id, item.Revision }) };
        }
        var proposed = Clip(Clean(text), 3200);
        var hidden = featureId ?? exclude;
        var features = await db.Features.AsNoTracking().Where(row => row.ProjectId == projectId && row.Id != hidden)
            .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id).Take(61).ToArrayAsync(ct);
        var decisions = await db.Decisions.AsNoTracking().Where(row => row.ProjectId == projectId && row.State == DecisionState.Approved)
            .OrderByDescending(row => row.ApprovedAt).ThenBy(row => row.Id).Take(81).ToArrayAsync(ct);
        var ids = features.Take(60).Select(row => row.Id).ToArray();
        var work = await db.TeamFeatureWork.AsNoTracking().Where(row => row.ProjectId == projectId && ids.Contains(row.FeatureId)).ToArrayAsync(ct);
        var names = features.ToDictionary(row => row.Id, row => row.Name);
        var sources = decisions.Take(80).Select(row => new Source(0, row.FeatureId, names.GetValueOrDefault(row.FeatureId, row.Key), "Decision",
                row.Id, row.Revision, Clip(Clean(row.Statement), 900), row.Key)).Concat(features.Take(60).Select(row => new Source(0, row.Id,
                row.Name, "Feature", row.Id, row.Version, Clip(Clean(row.Name + "\n" + row.Description), 900), row.Key)))
            .Concat(work.SelectMany(row => TeamWorkData.Read(row).Criteria.Select(item => new Source(0, row.FeatureId, names[row.FeatureId],
                "Criterion", item.Id, item.Revision, Clip(Clean(item.Text), 900))))).ToArray();
        var terms = ProjectBrain.RetrievalTerms(proposed);
        int Score(Source item) => ProjectBrain.RetrievalTerms(item.Text + " " + item.Key).Count(terms.Contains);
        var ranked = sources.OrderByDescending(Score).ThenByDescending(item => item.Kind == "Decision")
            .ThenBy(item => item.FeatureId).ThenBy(item => item.SourceId).ToArray();
        // Keep a small decision sample even when exact words don't overlap.
        var selected = ranked.Take(Limit - 2).Concat(ranked.Skip(Limit - 2).Where(item => item.Kind == "Decision")).Concat(ranked)
            .DistinctBy(item => (item.Kind, item.SourceId)).Take(Limit).Select((item, index) => item with { Id = index + 1 }).ToArray();
        var partial = features.Length > 60 || decisions.Length > 80 || ranked.Length > selected.Length || (text?.Length ?? 0) > proposed.Length;
        var fingerprint = Fingerprint(new { projectId, featureId, savedVersion, model, proposed, selected, partial });
        return new(fingerprint, model, proposed, selected, partial);
    }

    private static void ProbeCredentialFor(IbmProfiles profiles, out IbmProfiles.ProbeCredential? credential)
    {
        credential = null;
        profiles.Find(IbmProfiles.CodingAgents)?.PrepareTest(out credential);
    }

    private static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string Clean(string? value) => (value ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
    private static string Clip(string value, int length) => value.Length > length ? value[..length] : value;
    private static IResult Stale() => Results.Problem(statusCode: 409, title: "The approved batch or model changed. Preview the current excerpts again.");

    internal sealed record Input(string? Text, Guid? ExcludeFeatureId, string? Batch, string? ExpectedModel, bool AllowIbm);
    internal sealed record Source(int Id, Guid FeatureId, string Title, string Kind, Guid SourceId, long Revision, string Text, string? Key = null);
    internal sealed record Batch(string Version, string Model, string Proposed, Source[] Sources, bool Partial);
    internal sealed record Candidate(Source Source, string Kind, string ProposedQuote, string SourceQuote, string Reason, string? Test, string EvidenceKey);
    internal sealed record Analysis(Guid? Receipt, Candidate[] Matches, bool Partial);
    private sealed record Receipt(Guid Id, Batch Batch, Candidate[] Matches);
}
