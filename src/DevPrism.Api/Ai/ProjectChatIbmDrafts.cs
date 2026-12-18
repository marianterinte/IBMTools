// Spec: 09_CHAT_AND_ACTIONS and 12_SECURITY_AND_OPERATIONS. Opt-in message-only drafting; no action execution.
namespace DevPrism.Api.Ai;

using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using State = OpenCodeModelProbe.TestState;

internal static partial class ProjectChatEndpoints
{
    private static readonly SemaphoreSlim DraftSlot = new(1, 1);

    /// <summary>Runs at most one draft at a time through persistence; never holds a database lock during inference.</summary>
    private static async Task<IResult> SaveIbmDraft(Guid projectId, Guid sessionId, PostTurn input, string text,
        DevPrismDbContext db, IbmProfiles profiles, OpenCodeModelProbe probe, TimeProvider clock, CancellationToken ct)
    {
        if (!DraftSlot.Wait(0, ct)) return DraftProblem(State.Busy);
        try
        {
            if (await Replay(projectId, sessionId, input, text, db, ct) is { } replay) return replay;
            var turns = await db.ChatSessions.AsNoTracking().Where(row => row.ProjectId == projectId && row.Id == sessionId)
                .Select(row => (int?)row.TurnCount).SingleOrDefaultAsync(ct);
            if (turns is null) return Results.NotFound();
            if (turns >= MaxTurns) return SessionFull();
            if (profiles.Find(IbmProfiles.CodingAgents) is not { } profile) return DraftProblem(State.ContractUnverified);
            var result = await probe.DraftFeature(profile, text, ct, new(projectId, "Feature specification", Correlation: input.RequestId));
            if (result is not { State: State.Succeeded, Title: { } title, Description: { } description,
                AcceptanceCriteria: { } criteria, ModelId: { } model }) return DraftProblem(result.State);
            // Local features use one editable description field; bounded criteria fit within its existing limit.
            var details = description + "\n\nAcceptance criteria:\n- " + string.Join("\n- ", criteria);
            var key = FeatureKey(title);
            if (key.Length == 0) key = "feature-" + input.RequestId.ToString("N")[..12];
            var reply = new Reply("IbmDraft", [], false, new FeatureDraft(key, title, details),
                new ModelUsage(model, result.ElapsedMs, result.InputTokens, result.OutputTokens));
            return await PersistTurn(projectId, sessionId, input, text, db, clock, reply, ct);
        }
        finally { DraftSlot.Release(); }
    }

    /// <summary>Exposes fixed diagnostics only; raw gateway errors, credentials and rejected drafts stay server-side.</summary>
    private static IResult DraftProblem(State state)
    {
        var (status, title) = state switch
        {
            State.Busy => (409, "An IBM request is already running. Try again when it finishes."),
            State.UsageUnavailable => (503, "Prism could not record model usage. No IBM request was sent."),
            State.ContractUnverified => (409, "IBM drafting requires an OpenCode profile. ICA and Cline keys are stored only."),
            State.KeyRequired => (409, "Save the OpenCode API key in AI settings before drafting."),
            State.ModelRequired => (409, "Save the approved OpenCode Model ID in AI settings before drafting."),
            State.StorageUnreadable => (409, "The saved OpenCode profile could not be opened. Replace its key in AI settings."),
            State.SensitiveInput => (422, "The message appears to include a secret. Remove it before sending to IBM."),
            State.NoFeatureDraft => (422, "IBM did not identify a feature request. Describe what the application should do."),
            State.AuthenticationRejected => (422, "IBM rejected authentication. Check the OpenCode key in AI settings."),
            State.AccessDenied => (422, "IBM denied access to this model or registration. Check your OpenCode permissions."),
            State.RequestRejected => (422, "IBM rejected the request. Check the approved OpenCode Model ID in AI settings."),
            State.RateLimited => (429, "IBM rate or quota limit reached. No retry was made."),
            State.TimedOut => (504, "IBM did not finish the draft in time. No retry was made."),
            State.InvalidDraft or State.InvalidResponse or State.NoAssistantText =>
                (502, "IBM did not return a usable feature draft. No feature was created."),
            _ => (502, "The IBM draft request could not be completed. No retry was made."),
        };
        return Results.Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = state.ToString() });
    }
}
