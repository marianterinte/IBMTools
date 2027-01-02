namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    private static void MapFeatureSuggestions(RouteGroupBuilder project)
    {
        var suggestions = project.MapGroup("/feature-suggestions");
        suggestions.MapGet("", ReadSuggestions);
        suggestions.MapGet("/context", ReadPreparedSuggestionContext);
        suggestions.MapPost("/context", PrepareSuggestionContext);
        suggestions.MapPost("/generate", GenerateSuggestions);
        suggestions.MapPut("/{suggestionId:guid}/disposition", SetSuggestionDisposition);
        suggestions.MapPost("/{suggestionId:guid}/conflict-check", CheckSuggestionConflicts);
        suggestions.MapPost("/{suggestionId:guid}/adopt", AdoptSuggestion);
    }

    private static Task<IResult> ReadSuggestions(Guid projectId, DevPrismDbContext db, IConfiguration config, TimeProvider clock,
        HttpContext context, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
    {
        context.Response.Headers.CacheControl = "no-store";
        var project = await SuggestionProject(db, projectId, ct);
        if (project is null) return Results.NotFound();
        var runs = SuggestionRuns(db, projectId);
        var latest = await runs.OrderByDescending(row => row.StartedAt).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
        var completed = await runs.Where(row => row.Result != null).OrderByDescending(row => row.StartedAt).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
        var batch = completed?.Result is { } json ? JsonSerializer.Deserialize<SuggestionBatch>(json, SuggestionJson) : null;
        if (batch is not null)
        {
            var local = await ReadSuggestionRegistry(projectId, batch.Focus, db, ct);
            if (SuggestionProjectStamp(project) != batch.ProjectStamp || !CitedSourcesCurrent(batch.Sources, local)
                || batch.SpecsRevision != (await CurrentSpecs(db, projectId, ct))?.Revision)
                batch = batch with { Coverage = batch.Coverage with { Freshness = "Stale" } };
        }
        return Results.Ok(new { allowed = SuggestionAiAllowed(config, project), latest = latest is null ? null : SuggestionAttempt(latest, clock),
            batch = batch is null ? null : await SuggestionBatchView(projectId, batch, db, ct) });
    });

    private static Task<IResult> GenerateSuggestions(Guid projectId, SuggestionGenerateInput input, DevPrismDbContext db,
        IConfiguration config, IbmProfiles profiles, OpenCodeModelProbe model, GitHubRepoReader repos,
        GitHubAuthorization github, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, config, ct, async () =>
    {
        if (!input.AllowIbm || input.ContextId == Guid.Empty || input.RequestId == Guid.Empty)
            return Invalid("allowIbm", "Review the prepared context and approve the IBM request first.");
        if (db.WorkspaceUserId is not Guid actor) return Results.Unauthorized();
        if (!await CanManageSuggestions(db, projectId, ct)) return Results.NotFound();
        if (await SuggestionRuns(db, projectId).SingleOrDefaultAsync(row => row.Id == input.RequestId, ct) is { } prior)
            return ExistingAttempt(prior);
        if (await LoadSuggestionContext(db, projectId, actor, clock, ct) is not { } prepared || prepared.View.ContextId != input.ContextId)
            return SuggestionProblem("ContextExpired");
        var project = await SuggestionProject(db, projectId, ct);
        if (project is null) return Results.NotFound();
        if (!SuggestionAiAllowed(config, project)) return SuggestionProblem("AiDisabled");
        if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return SuggestionProblem("KeyRequired");
        var readiness = profile.PrepareTest(out var credential);
        if (credential is null) return SuggestionProblem(readiness.ToString());
        if (credential.ModelId != prepared.View.Model) return SuggestionProblem("ContextChanged");
        var envelope = prepared.View.Envelope;
        var freshness = await SuggestionFreshness(project, prepared.ProjectStamp, prepared.RegistryStamp, envelope.Focus, envelope.Coverage, db, repos, github, ct);
        if (freshness != "Observed") return SuggestionProblem(freshness == "Stale" ? "ContextChanged" : "SourceUnavailable");

        var now = clock.GetUtcNow();
        var run = new FeatureSuggestionRun { ProjectId = projectId, Id = input.RequestId, ContextId = input.ContextId, ActorId = actor,
            Stage = "Generating", StartedAt = now, ExpiresAt = now.AddMinutes(3) };
        await using (var admission = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await LockBriefProject(projectId, db, ct) || !await CanManageSuggestions(db, projectId, ct)) return Results.NotFound();
            if (await SuggestionRuns(db, projectId).SingleOrDefaultAsync(row => row.Id == input.RequestId, ct) is { } raced)
                return ExistingAttempt(raced);
            if (!await db.FeatureSuggestionContexts.AnyAsync(row => row.ProjectId == projectId && row.UserId == actor
                && row.Id == input.ContextId && row.ExpiresAt > now, ct)) return SuggestionProblem("ContextExpired");
            var active = ActiveSuggestions(db, projectId);
            await active.Where(row => row.ExpiresAt <= now).ExecuteUpdateAsync(set => set.SetProperty(row => row.Stage, "Failed")
                .SetProperty(row => row.Problem, "Interrupted"), ct);
            if (await active.AnyAsync(ct)) return SuggestionProblem("Busy");
            db.FeatureSuggestionRuns.Add(run);
            await db.SaveChangesAsync(ct);
            await admission.CommitAsync(ct);
        }

        var owned = ActiveSuggestions(db, projectId).Where(row => row.Id == run.Id);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var cancel = deadline.Token;
        try
        {
            // The admitted operation can finish across a browser reload, but still has an independent deadline.
            project = await SuggestionProject(db, projectId, cancel);
            if (project is null || !await CanManageSuggestions(db, projectId, cancel)) return await Fail("ContextChanged");
            if (!SuggestionAiAllowed(config, project)) return await Fail("AiDisabled");
            if (profile.PrepareTest(out var currentCredential) != TestState.Ready || currentCredential?.ModelId != credential.ModelId
                || currentCredential.ApiKey != credential.ApiKey
                || SuggestionProjectStamp(project) != prepared.ProjectStamp
                || (await ReadSuggestionRegistry(projectId, envelope.Focus, db, cancel)).Stamp != prepared.RegistryStamp)
                return await Fail("ContextChanged");
            var payload = JsonSerializer.Serialize(envelope, SuggestionJson);
            var generated = await model.GenerateSuggestions(credential, payload, envelope.Facts.Length,
                new(projectId, "Feature suggestions", Correlation: run.Id, Actor: actor), cancel);
            if (generated is not { State: TestState.Succeeded, Suggestions: { } drafts }) return await Fail(generated.State.ToString());
            if (await owned.Where(row => row.ExpiresAt > clock.GetUtcNow()).ExecuteUpdateAsync(set => set.SetProperty(row => row.Stage, "Checking"), cancel) != 1)
                return SuggestionProblem("Interrupted");
            var cards = await ValidateSuggestionCandidates(projectId, drafts, db, cancel);
            project = await SuggestionProject(db, projectId, cancel);
            if (project is null || !await CanManageSuggestions(db, projectId, cancel)) return await Fail("ContextChanged");
            freshness = await SuggestionFreshness(project, prepared.ProjectStamp, prepared.RegistryStamp, envelope.Focus, envelope.Coverage, db, repos, github, cancel);
            var cited = cards.SelectMany(card => card.Draft.SourceIds).ToHashSet();
            var sources = envelope.Facts.Where(fact => cited.Contains(fact.Id)).Select(fact => fact with { Text = "" }).ToArray();
            var batch = new SuggestionBatch(run.Id, 1, run.StartedAt, credential.ModelId, envelope.Focus, prepared.ProjectStamp,
                envelope.Coverage with { Freshness = freshness, CheckedAt = clock.GetUtcNow() }, sources, cards, generated.Rejected,
                long.TryParse(envelope.Facts.FirstOrDefault(fact => fact.Kind == "project-spec")?.Revision, out var specsRevision) ? specsRevision : null,
                drafts.Length - cards.Length);
            var json = JsonSerializer.Serialize(batch, SuggestionJson);
            if (await owned.Where(row => row.ExpiresAt > clock.GetUtcNow()).ExecuteUpdateAsync(set => set.SetProperty(row => row.Stage, "Complete")
                .SetProperty(row => row.Result, json), cancel) != 1) return SuggestionProblem("Interrupted");
            var old = await SuggestionRuns(db, projectId).Where(row => row.Result != null).OrderByDescending(row => row.StartedAt)
                .ThenByDescending(row => row.Id).Skip(5).Select(row => row.Id).ToArrayAsync(cancel);
            if (old.Length > 0) await SuggestionRuns(db, projectId).Where(row => old.Contains(row.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Result, (string?)null), cancel);
            return Results.Ok(SuggestionAttempt(run, clock, "Complete"));
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return await Fail("TimedOut"); }

        IResult ExistingAttempt(FeatureSuggestionRun existing) => existing.ActorId != actor || existing.ContextId != input.ContextId
            ? SuggestionProblem("RequestConflict") : Results.Ok(SuggestionAttempt(existing, clock));

        async Task<IResult> Fail(string problem)
        {
            using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await owned.ExecuteUpdateAsync(set => set.SetProperty(row => row.Stage, "Failed").SetProperty(row => row.Problem, problem), finish.Token);
            return SuggestionProblem(problem);
        }
    });

    private static async Task<bool> CanManageSuggestions(DevPrismDbContext db, Guid projectId, CancellationToken ct) =>
        await db.ProjectMemberships.AnyAsync(row => row.ProjectId == projectId && row.UserId == db.WorkspaceUserId && row.CanManageProject, ct);

    private static IQueryable<FeatureSuggestionRun> SuggestionRuns(DevPrismDbContext db, Guid projectId) =>
        db.FeatureSuggestionRuns.AsNoTracking().Where(row => row.ProjectId == projectId);

    private static IQueryable<FeatureSuggestionRun> ActiveSuggestions(DevPrismDbContext db, Guid projectId) =>
        SuggestionRuns(db, projectId).Where(row => row.Stage == "Generating" || row.Stage == "Checking");

    private static object SuggestionAttempt(FeatureSuggestionRun run, TimeProvider clock, string? stage = null)
    {
        var expired = run.Stage is "Generating" or "Checking" && run.ExpiresAt <= clock.GetUtcNow();
        var problem = expired ? "Interrupted" : run.Problem;
        return new { run.Id, stage = stage ?? (expired ? "Failed" : run.Stage), problem, message = problem is null ? null : SuggestionMessage(problem) };
    }

    private static IResult SuggestionProblem(string code, object? match = null, SuggestionConflictCheck? check = null) => Results.Problem(
        statusCode: code switch { "RateLimited" => 429, "TimedOut" => 504, "Busy" or "UsageUnavailable" => 503,
            "InvalidDraft" or "InvalidResponse" or "NoAssistantText" or "ProviderUnavailable" or "TransportFailed" => 502, _ => 409 },
        title: SuggestionMessage(code), extensions: new Dictionary<string, object?> { ["code"] = code, ["match"] = match, ["check"] = check });

    private static string SuggestionMessage(string code) => code switch
    {
        "AiDisabled" => "Project intelligence is disabled by project settings or workstation policy.",
        "KeyRequired" or "ModelRequired" or "ContractUnverified" or "StorageUnreadable" => "Configure a usable IBM Coding Agents / OpenCode model in AI settings.",
        "ContextExpired" or "ContextChanged" => "The project context expired or changed. Refresh it before generating suggestions.",
        "SourceUnavailable" => "The repository snapshot could not be verified. Refresh context or use the Prism registry only.",
        "Stale" => "The sources behind this suggestion changed. Generate a current suggestion before saving.",
        "RequestConflict" or "ChoiceChanged" => "This request no longer matches the saved choice. Refresh the suggestions.",
        "Busy" => "Prism is already generating or the IBM connection is busy. Try again once it finishes.",
        "Interrupted" => "The previous request was interrupted. Start a new request when ready.",
        "RateLimited" => "IBM is rate limiting requests. Wait before trying again.",
        "TimedOut" => "The model or source check did not finish in time. No automatic retry was made.",
        "InvalidDraft" or "InvalidResponse" or "NoAssistantText" => "IBM did not return usable suggestions. The previous batch was kept.",
        "Duplicate" => "A current feature already has this title. Open it or review a distinct title.",
        "Overlap" => "A current feature may overlap. Review it before saving this as separate work.",
        "SensitiveInput" => "The request contains sensitive content. Nothing was sent.",
        _ => "Prism could not complete the suggestion request. The previous batch was kept.",
    };

    private sealed record SuggestionGenerateInput(Guid ContextId, Guid RequestId, bool AllowIbm);
    private sealed record SuggestionCard(Guid Id, string Key, SuggestionDraft Draft, SuggestionMatch? Match);
    private sealed record SuggestionMatch(Guid FeatureId, string Title, string Kind, string? Source = null, string? Excerpt = null);
    private sealed record SuggestionBatch(Guid Id, int SchemaVersion, DateTimeOffset GeneratedAt, string Model, string Focus,
        string ProjectStamp, SuggestionCoverage Coverage, SuggestionFact[] Sources, SuggestionCard[] Cards, int Rejected, long? SpecsRevision = null,
        int? Filtered = null);
}
