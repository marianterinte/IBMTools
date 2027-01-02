// Spec: Documentation V2.0/04-design-si-livrare.md. Delivery persistence shared by endpoints and the worker.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using static OpenCodeModelProbe;
using static ProjectChatEndpoints;

/// <summary>Uses the existing delivery record format independently of HTTP request handling.</summary>
internal static class FeatureDeliveryRecords
{
    internal static readonly string[] WizardImplementationStates = ["Implementing", "PreparingTask", "StartingTask", "WritingCode", "RecoveringEdit", "FixingChecks", "CheckingStructure", "TestingApi", "TestingWeb", "SavingCommit", "CheckingProjectSpecs"];
    internal static readonly string[] WizardPublicationStates = ["Publishing", "PushingBranch", "ConfirmingIssue", "OpeningPullRequest", "SyncingBoard", "BoardUpdating"];

    /// <summary>Records an observed stage so Delivery can follow work across reloads.</summary>
    internal static async Task SaveWizardStage(DevPrismDbContext db, FeatureDeliveryPlanRecord row, string stage, TimeProvider clock, CancellationToken ct)
    {
        row.State = stage;
        row.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Reads the approved target and preserves defaults in older snapshots.</summary>
    internal static WizardSnapshot ReadWizardSnapshot(FeatureDeliveryPlanRecord row) => JsonSerializer.Deserialize<WizardSnapshot>(row.Snapshot)!;

    /// <summary>Older approved plans keep their original branch name for retries and publication.</summary>
    internal static string WizardBranch(Guid id, WizardSnapshot snapshot) => snapshot.Branch ?? DotNetReactBootstrap.FeatureBranch(id, "Feature");

    /// <summary>Projects the saved plan, test evidence and publication without contacting a provider.</summary>
    internal static WizardDelivery WizardView(FeatureDeliveryPlanRecord row)
    {
        var target = ReadWizardSnapshot(row);
        var publication = row.Publication is null ? null : JsonSerializer.Deserialize<WizardPublication>(row.Publication);
        var plan = JsonSerializer.Deserialize<PlanningProposal>(row.ApprovedPlan!)!;
        var evidence = row.Evidence is null ? null : JsonSerializer.Deserialize<WizardEvidence>(row.Evidence);
        var branch = WizardBranch(row.Id, target);
        var canRevise = evidence is { Run: { Status: "Passed", Branch: { } testedBranch, Commit: { } tested }, Diff: not null }
            && testedBranch == (target.Revision?.LocalBranch ?? branch) && GitHubRepoReader.ValidCommit(target.Base) && GitHubRepoReader.ValidCommit(tested)
            && (row.State == "ReadyToPublish" && publication?.Result is not { BranchUrl: not null } && publication?.Result.PullRequest is null
                || row.State is ("Published" or "PublishPartial") && publication?.Result is { PullRequest: { Merged: false } pull, IssueUrl: not null }
                    && pull.Head == tested && pull.Base == target.Base);
        return new(row.State, target.Repo, target.Base, target.Board, target.Request, plan, evidence, publication?.Result, publication?.BoardStatus,
            row.UpdatedAt, target.DesignId is not null || target.BriefDesign is not null, row.FeatureId, target.CheckProfile, target.ManualBrief,
            target.BriefDesign is { Provider: SourceSelection.Penpot, FrameId: not null, OperationId: not null },
            CriterionCoverage(plan.AcceptanceCriteria, target.CheckProfile, evidence?.Run), Managed: target.ManagedWorkspace is not null,
            CanRequestRevision: canRevise, RevisionPendingPublication: target.Revision is not null
                && !(publication?.Result.PullRequest is { } recorded && evidence?.Run is { Status: "Passed" } run && recorded.Head == run.Commit),
            RevisionFromHead: target.Revision?.Head, Branch: branch,
             CanReplaceRevision: target.Revision is { SourceEvidenceId: var id } && id != Guid.Empty && row.State is ("Blocked" or "Interrupted"),
             HasDesignPreview: target.DesignPreview is not null);
    }
}
