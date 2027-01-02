// Spec: Documentation V2.0/04-design-si-livrare.md. HTTP and persisted snapshot shapes for feature delivery.
namespace DevPrism.Api.Ai;

using DevPrism.Api.Projects;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    internal sealed record WizardCapability(bool Enabled, string? Blocker = null, string? Reason = null, string? Runner = null,
        WizardPrerequisites? Prerequisites = null, WizardRunnerDiagnostic? RunnerDiagnostic = null);
    internal sealed record WizardRunnerDiagnostic(string Message, bool CanStartPodman = false);
    internal sealed record WizardPrerequisites(bool RepositoryConfigured, string Model, string Runner, bool BoardConfigured);
    internal sealed record WizardSetup(string RepositoryStatus, string? Commit, string BoardStatus, bool HasBoardWriteGrant,
        string[] Columns, DateTimeOffset ObservedAt, string? RepositoryBranch = null, string? RepositoryMessage = null);
    internal sealed record WizardInput(string? Request, bool AllowIbm, string? Answer = null, Guid? DesignId = null, Guid? RequestId = null,
        string? CheckProfile = null);
    internal sealed record WizardExecute(bool Approved, PlanningProposal? Proposal);
    internal sealed record WizardResume(bool Approved, string? Base);
    internal sealed record WizardRevise(bool Approved, string? Base, string? Head, string? Feedback);
    internal sealed record WizardPublish(bool Approved, string? Base, string? Head, bool SyncBoard = false, string? BoardColumn = null, string? BoardUrl = null);
    internal sealed record WizardMerge(bool Approved, int Number, string? Base, string? Head);
    internal sealed record WizardDraft(string Kind, string Message, Guid? PlanId = null, string? Repository = null, string? Base = null,
        string? Board = null, string? Branch = null, bool CanWriteBoard = false, PlanningProposal? Proposal = null,
        Guid? DesignId = null, DateTimeOffset? ExpiresAt = null, PlanningSource[]? Sources = null, string[]? Files = null, string? CheckProfile = null,
        WizardDesignInput? DesignContext = null, long? CodeRulesRevision = null, bool ReactModules = false, bool ManagedCodeStandard = false,
        long? SpecsRevision = null);
    internal sealed record WizardDesignInput(string Url, DateTimeOffset ObservedAt, CanvasLayout? Layout, long? Revision = null,
        DevPrism.Api.Mcp.PenpotCanvas.DesignData? Design = null, int AssetCount = 0);
    internal sealed record WizardAccepted(Guid FeatureId);
    internal sealed record WizardSnapshot(string Request, string Repo, string Base, Guid TrackerVersion, string Board, long ProjectVersion,
        string Model, PlanningSource[] Sources, bool CanWriteBoard, PlanningProposal Proposal, Guid? DesignId = null, bool TrackDuringExecution = false,
        Guid? BriefFeatureId = null, string? Branch = null, DateTimeOffset? PreviousRevision = null,
        string[]? Files = null, string? Clarification = null, string? CheckProfile = null, bool ManualBrief = false,
        BriefDesignReference? BriefDesign = null, PenpotAttempt? PenpotAttempt = null, ReviewedPenpotContext? PenpotContext = null,
        long? CodeRulesRevision = null, string[]? CodeRules = null, long? ExistingRecordVersion = null, FeatureVisualAttempt? VisualAttempt = null,
        CanvasLayout? DesignPreview = null, Guid? ManagedWorkspace = null, Guid? ApprovedBy = null, WizardRevision? Revision = null,
        bool ReactModules = false, Guid? VisualPreviewBaseOperation = null, bool ManagedCodeStandard = false, long? SpecsRevision = null);
    internal sealed record WizardRevision(Guid Id, string Head, string Feedback, DotNetReactBootstrap.PullRequest? Pull, Guid SourceEvidenceId)
    {
        internal string LocalBranch => "prism/revision-" + Id.ToString("N");
    }
    internal sealed record WizardEvidence(DotNetReactBootstrap.Result Run, string? Diff = null, FeatureReview? Review = null, SpecsChecks? Specs = null);
    internal sealed record WizardPublication(DotNetReactBootstrap.DeliveryResult Result, string? BoardStatus, BriefApproval? BriefApproval = null,
        bool IssueAttempted = false);
    internal sealed record WizardDelivery(string State, string Repository, string Base, string Board, string Request, PlanningProposal Proposal,
        WizardEvidence? Evidence, DotNetReactBootstrap.DeliveryResult? Publication, string? BoardStatus, DateTimeOffset UpdatedAt, bool HasDesign,
        Guid? FeatureId = null, string? CheckProfile = null, bool ManualBrief = false, bool HasPenpotFrame = false,
        CriterionEvidence[]? CriteriaCoverage = null, bool Managed = false, bool CanRequestRevision = false,
        bool RevisionPendingPublication = false, string? RevisionFromHead = null, string? Branch = null, bool CanReplaceRevision = false,
        bool HasDesignPreview = false);
    internal sealed record WizardDesign(string Status, string Url, DateTimeOffset? ObservedAt, string[]? Layers = null, byte[]? Png = null,
        long? RetryAfterSeconds = null, string Provider = SourceSelection.Figma, CanvasLayout? Layout = null, bool CanRecreate = false);
    internal sealed record WizardBoardObservation(string Status, string Url, DateTimeOffset ObservedAt, string? Column = null);
}
