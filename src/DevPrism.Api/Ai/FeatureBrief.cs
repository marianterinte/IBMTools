// Spec: 09_CHAT_AND_ACTIONS, 11_API_AND_EVENTS, ADR-33. Standalone local feature design and reviewed GitHub publication.
namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FeatureDeliveryRecords;
using static OpenCodeModelProbe;

internal static partial class ProjectChatEndpoints
{
    /// <summary>Registers local brief creation and the separate GitHub review and approval operations.</summary>
    private static void MapFeatureBriefs(RouteGroupBuilder project)
    {
        project.MapPost("/feature-briefs", SaveFeatureBrief).AllowProjectMember().Produces<WizardAccepted>(201).Produces<WizardAccepted>()
            .ProducesValidationProblem().Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        project.MapPost("/feature-briefs/generate", GenerateDesignDraft).Produces<DesignDraftResult>()
            .ProducesValidationProblem().Produces(404).ProducesProblem(409).ProducesProblem(429).ProducesProblem(502).ProducesProblem(503).ProducesProblem(504);
        project.MapPost("/feature-briefs/penpot/destination", DiscoverPenpotDestination).WorkstationOnly().Produces<PenpotCanvas.Destination>()
            .Produces(403).Produces(404).ProducesProblem(503);
        project.MapPost("/feature-briefs/penpot", CreatePenpotDesign).WorkstationOnly().Produces<PenpotCreated>()
            .ProducesValidationProblem().Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        var brief = project.MapGroup("/features/{featureId:guid}/brief-publication");
        brief.MapGet("", ReviewBriefPublication).Produces<BriefPublicationReview>().Produces(404).ProducesProblem(503);
        brief.MapPost("", PublishReviewedBrief).Produces<WizardDelivery>().ProducesValidationProblem().Produces(404)
            .ProducesProblem(409).ProducesProblem(503);
    }

    /// <summary>Saves the feature and its immutable brief atomically; no model, provider or worker is called.</summary>
    private static Task<IResult> SaveFeatureBrief(Guid projectId, FeatureBriefInput input, HttpContext context, DevPrismDbContext db,
        IConfiguration configuration, TimeProvider clock, CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if ((input.FeatureId is not null || input.DesignOperationId is not null) && !context.CanManageProject()) return Results.StatusCode(403);
        if (input.RequestId == Guid.Empty) return Invalid("requestId", "A save request identifier is required.");
        var title = input.Title?.Trim() ?? "";
        var description = input.Description?.ReplaceLineEndings("\n").Trim() ?? "";
        if (input.Criteria?.Length > 4) return Invalid("criteria", "Use at most four acceptance criteria.");
        var proposal = new PlanningProposal(FeatureRecord.Feature, title, description,
            input.Criteria?.Select(line => line?.Trim() ?? "").ToArray() ?? [], [], []);
        if (!ValidManualBrief(proposal)) return Invalid("brief", "Enter a title (up to 120 characters), a description (up to 2,000), and up to four single-line criteria (140 characters each). Do not include credentials or HTML comments.");
        var preview = input.DesignPreview;
        if (preview is not null && (input.FeatureId is not null || !ValidCanvas(preview)))
            return Invalid("designPreview", "Review a valid visual draft before saving it with a new feature.");
        if ((input.DesignSelectionId is not null ? 1 : 0) + (input.DesignOperationId is not null ? 1 : 0) + (preview is not null ? 1 : 0)
            + (input.DesignUrl is not null || input.DesignProvider is not null ? 1 : 0) > 1)
            return Invalid("design", "Choose only one design source.");
        SourceSelection? design = null;
        if (input.DesignSelectionId is { } id)
        {
            var saved = await SourceSelectionEndpoints.SavedSelections(db, projectId).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            if (saved is null || !TryBriefDesign(saved.Provider, saved.ScopeKey, out design)) return Results.NotFound();
        }
        else if (input.DesignUrl is not null || input.DesignProvider is not null)
        {
            if (input.DesignProvider is not (SourceSelection.Figma or SourceSelection.Penpot)
                || !SourceSelection.TryParse(input.DesignProvider, input.DesignUrl, out design))
                return Invalid("designUrl", "Paste a Figma Design file or frame link, or a file link from local Penpot on port 9001.");
        }
        var approved = JsonSerializer.Serialize(proposal);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockBriefProject(projectId, db, ct) || !await WorkspaceAccess.Visible(db).AnyAsync(row => row.Id == projectId, ct)) return Results.NotFound();
        var link = design is null ? null : new BriefDesignReference(design.Provider, design.ScopeKey);
        FeatureDeliveryPlanRecord? designReceipt = null;
        WizardSnapshot? designSnapshot = null;
        if (input.DesignOperationId is { } operation)
        {
            designReceipt = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == operation && row.State == "DesignConfirmed", ct);
            designSnapshot = designReceipt is null ? null : ReadWizardSnapshot(designReceipt);
            if (designReceipt is null || designSnapshot?.PenpotAttempt is not { FrameId: { } frame } confirmed
                || confirmed.Actor != db.WorkspaceUserId) return Results.NotFound();
            if (!SameApproval(designReceipt.ApprovedPlan, approved)) return Conflict("The specification changed after creating the frame. Restore the reviewed specification or create a new design.");
            if (!SourceSelection.TryParse(SourceSelection.Penpot, confirmed.TargetUrl, out var penpot)) return Results.NotFound();
            link = new(SourceSelection.Penpot, penpot.ScopeKey, frame, operation, confirmed.Direct);
        }
        var prior = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == input.RequestId, ct);
        if (prior is not null)
            return prior.FeatureId is { } existing && ReadWizardSnapshot(prior) is { ManualBrief: true } savedBrief
                && savedBrief.BriefDesign == link && SameApproval(prior.ApprovedPlan, approved)
                && SameDesignPreview(savedBrief.DesignPreview, preview)
                ? Results.Ok(new WizardAccepted(existing)) : Conflict("This save request already belongs to a different brief.");
        // A browser can lose its save request ID on reload. The confirmed canvas operation still points to exactly one feature.
        if (designSnapshot?.PenpotAttempt is { SavedFeatureId: Guid savedFeature } completed)
            return completed.RevisionFeatureId == input.FeatureId && completed.RevisionAt == input.ExpectedRevision
                ? Results.Ok(new WizardAccepted(savedFeature)) : Conflict("This frame already belongs to another feature.");
        if (input.FeatureId is Guid revisionFeature)
        {
            if (designReceipt is null || designSnapshot?.PenpotAttempt is not { } revision
                || revision.RevisionFeatureId != revisionFeature || revision.RevisionAt != input.ExpectedRevision)
                return Conflict("Create a new Penpot frame for this exact feature revision before saving.");
            var current = await EditableDesignBrief(projectId, revisionFeature, input.ExpectedRevision, db, ct);
            if (current is null) return Conflict("The brief changed or delivery has begun. Open the current feature before revising it.");
            var featureEntry = db.Entry(await db.Features.SingleAsync(item => item.ProjectId == projectId && item.Id == revisionFeature, ct));
            featureEntry.Property(item => item.Name).CurrentValue = title;
            featureEntry.Property(item => item.Description).CurrentValue = description;
            featureEntry.Entity.Version++;
            current.ApprovedPlan = approved;
            current.Snapshot = JsonSerializer.Serialize(ReadWizardSnapshot(current) with { Request = description, Proposal = proposal, BriefDesign = link });
            current.UpdatedAt = DatabaseTime(clock);
            designReceipt.Snapshot = JsonSerializer.Serialize(designSnapshot with { PenpotAttempt = revision with { SavedFeatureId = revisionFeature } });
            await db.SaveChangesAsync(ct);
            await LinkDesignUsage(revisionFeature);
            await transaction.CommitAsync(ct);
            return Results.Ok(new WizardAccepted(revisionFeature));
        }
        if (designSnapshot?.PenpotAttempt?.RevisionFeatureId is not null) return Conflict("This frame was reviewed for an existing feature.");
        var slug = FeatureKey(title);
        slug = (slug.Length == 0 ? "feature" : slug[..Math.Min(slug.Length, 40)].TrimEnd('-')) + "-" + input.RequestId.ToString("N");
        if (FeatureEndpoints.Validate(projectId, new(slug, title, description), clock, out var feature) is { } error) return error;
        if (await db.Features.AnyAsync(row => row.ProjectId == projectId && row.Key == slug, ct)) return Conflict("This feature key already exists.");
        var projectVersion = await db.Projects.Where(row => row.Id == projectId).Select(row => row.Version).SingleAsync(ct);
        var snapshot = new WizardSnapshot(description, "", "", Guid.Empty, "", projectVersion, "", [], false, proposal,
            ManualBrief: true, BriefDesign: link, DesignPreview: preview);
        feature!.CreatedBy = db.WorkspaceUserId;
        db.Features.Add(feature);
        db.FeatureDeliveryPlans.Add(new() { Id = input.RequestId, ProjectId = projectId, FeatureId = feature!.Id,
            Snapshot = JsonSerializer.Serialize(snapshot), ApprovedPlan = approved, State = "BriefSaved", UpdatedAt = DatabaseTime(clock) });
        if (designReceipt is not null && designSnapshot?.PenpotAttempt is { } attempt)
            designReceipt.Snapshot = JsonSerializer.Serialize(designSnapshot with { PenpotAttempt = attempt with { SavedFeatureId = feature.Id } });
        await db.SaveChangesAsync(ct);
        await LinkDesignUsage(feature.Id);
        await transaction.CommitAsync(ct);
        return Results.Created($"/api/v1/projects/{projectId:D}/features/{feature.Id:D}", new WizardAccepted(feature.Id));

        async Task LinkDesignUsage(Guid featureId)
        {
            if (input.UsageGroup is not Guid group || group == Guid.Empty || db.WorkspaceUserId is not Guid actor) return;
            await db.DevelopmentUsage.Where(row => row.ProjectId == projectId && row.CorrelationId == group
                && row.ActorId == actor && row.FeatureId == null && (row.Operation == "Visual design" || row.Operation == "Feature specification"))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.FeatureId, featureId), ct);
        }
    });

    /// <summary>Compares the persisted display data and layer order; array identity is not part of a preview.</summary>
    private static bool SameDesignPreview(CanvasLayout? saved, CanvasLayout? requested) => saved is null ? requested is null
        : requested is not null && saved.Width == requested.Width && saved.Height == requested.Height
            && saved.Background == requested.Background && saved.Layers.SequenceEqual(requested.Layers);

    /// <summary>Checks operator-authored content without imposing the model-generated task graph contract.</summary>
    private static bool ValidManualBrief(PlanningProposal proposal, string? modelKey = null, bool existingRecord = false)
    {
        bool Valid(string? text, int max, bool multiline = false) => text is { Length: > 0 } && text.Length <= max
            && !string.IsNullOrWhiteSpace(text) && !text.Any(ch => char.IsControl(ch) && !(multiline && ch == '\n'))
            && !text.Contains("<!--", StringComparison.Ordinal) && !Sensitive(text, modelKey);
        return (proposal.Kind == FeatureRecord.Feature || existingRecord && proposal.Kind == FeatureRecord.UserStory)
            && Valid(proposal.Title, existingRecord ? 160 : 120) && Valid(proposal.Description, 2000, multiline: true)
            && proposal.AcceptanceCriteria is { Length: <= 4 } && proposal.AcceptanceCriteria.All(line => Valid(line, 140))
            && proposal.Assumptions is { Length: 0 } && proposal.Tasks is { Length: 0 };
    }

    /// <summary>Allows only the two design providers and reconstructs their canonical, credential-free links.</summary>
    private static bool TryBriefDesign(string provider, string scopeKey,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SourceSelection? design)
    {
        design = null;
        return provider is SourceSelection.Figma or SourceSelection.Penpot && SourceSelection.TryRead(provider, scopeKey, out design);
    }

    /// <summary>Reads the exact proposed issue and board operation without contacting a provider.</summary>
    private static Task<IResult> ReviewBriefPublication(Guid projectId, Guid featureId, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, GitHubAuthorization github, TimeProvider clock, CancellationToken ct) =>
        InProject(projectId, db, configuration, ct, async () =>
        {
            var row = await db.FeatureDeliveryPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
            if (row is null || !ReadWizardSnapshot(row).ManualBrief) return Results.NotFound();
            return Results.Ok(await BuildBriefPublicationReview(row, db, runner, github, clock, ct));
        });

    /// <summary>Derives approval from server-stored content, the current destination, and the persisted attempt state.</summary>
    private static async Task<BriefPublicationReview> BuildBriefPublicationReview(FeatureDeliveryPlanRecord row,
        DevPrismDbContext db, DotNetReactBootstrap runner, GitHubAuthorization github, TimeProvider clock, CancellationToken ct)
    {
        if (row.State is not ("BriefSaved" or "BriefPending")) return new("This brief is no longer awaiting publication.");
        var snapshot = ReadWizardSnapshot(row);
        var project = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == row.ProjectId, ct);
        var tracker = await ProjectTrackerEndpoints.LoadActive(row.ProjectId, db, ct);
        if (GitHubRepoRef.Parse(project.GitHubRepository) is not { } repo)
            return new("Choose the repository that should receive the issue in Delivery settings.", Blocker: "RepositorySettings");
        if (tracker is null || !TryWizardBoard(tracker, out var board))
            return new("Choose an active GitHub Projects board for this brief.", Blocker: "TrackerSettings");
        if (row.State == "BriefPending" && (!string.Equals(snapshot.Repo, repo, StringComparison.OrdinalIgnoreCase) || snapshot.Board != board.Url))
            return new("An earlier attempt targeted a different repository or board. Restore that destination before checking the publication.");
        var provisioned = ProjectEndpoints.IsProvisionedRepository(project, repo);
        if (!provisioned && !runner.IsFeatureConfigured(row.ProjectId, repo))
            return new("This repository was not provisioned by Prism and is not an approved delivery destination on this workstation.", Blocker: "RepositorySettings");
        if (provisioned && ProjectEndpoints.ProvisionedRepositoryGrant(project, repo, github) is null)
            return new("Authorize access to the GitHub repository to create or verify the issue. Your brief and design are saved.", Blocker: "RepositoryAuthorization");
        if (!provisioned && await runner.ReadDemoRepositoryCredential(row.ProjectId, repo, ct) is not { Length: > 0 })
            return new("Sign in using the workstation Git credential helper for this repository. The GitHub Projects grant does not authorize issues.", Blocker: "GitCredential");
        if ((await ProjectEndpoints.BoardGrant(row.ProjectId, board, db, github, ct))?.CanWriteProjects != true)
            return new("Authorize GitHub Projects writing to add the issue to the selected board.", Blocker: "BoardAuthorization");
        var view = WizardView(row);
        var operation = view.Publication?.IssueUrl is not null ? "VerifyAndLink" : view.Publication?.Status is "BriefWriteStarted" or "IssueUnconfirmed" ? "ReconcileAndLink" : "CreateAndLink";
        // Use a short server-derived approval window; replay still requires the identical stored brief and target.
        const int windowSeconds = 600;
        var window = clock.GetUtcNow().ToUnixTimeSeconds() / windowSeconds;
        var approval = new BriefApproval(repo, board.Url, tracker.Version, project.Version, row.UpdatedAt,
            DateTimeOffset.FromUnixTimeSeconds((window + 1) * windowSeconds),
            view.Proposal.Title, DotNetReactBootstrap.FeatureIssueBody(view.Proposal, row.FeatureId, null, null, includeAssumptions: true),
            "Todo", operation, view.Publication?.IssueUrl);
        return new(null, approval);
    }

    /// <summary>Records the attempt before GitHub egress. Ambiguous creation can only be reconciled, never repeated blindly.</summary>
    private static Task<IResult> PublishReviewedBrief(Guid projectId, Guid featureId, PublishBriefInput input, DevPrismDbContext db,
        IConfiguration configuration, DotNetReactBootstrap runner, GitHubAuthorization github, RatingCodingPilot pilot, TimeProvider clock,
        CancellationToken ct) => InProject(projectId, db, configuration, ct, async () =>
    {
        if (!input.Approved || input.Review is null) return Invalid("approved", "Review and approve the exact GitHub publication first.");
        if (!pilot.Slot.Wait(0)) return Conflict("Another delivery operation is in progress. Refresh and review again.");
        try
        {
            FeatureDeliveryPlanRecord row;
            BriefApproval approval;
            GitHubProjectRef board;
            McpSessionState.AccessToken token;
            McpSessionState.AccessToken? repositoryGrant;
            PlanningProposal proposal;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                if (!await LockBriefProject(projectId, db, ct)) return Results.NotFound();
                var found = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
                if (found is null || !ReadWizardSnapshot(found).ManualBrief) return Results.NotFound();
                if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return ClosedFeature();
                row = found;
                var review = await BuildBriefPublicationReview(row, db, runner, github, clock, ct);
                if (review.Approval is not { } current) return Conflict(review.Reason!);
                if (current != input.Review || !GitHubProjectRef.TryParse(new Uri(current.Board), out var verified)
                    || await ProjectEndpoints.BoardGrant(projectId, verified, db, github, ct) is not { CanWriteProjects: true } granted)
                    return Conflict("The brief, destination or permission changed. Refresh and review before publishing.");
                approval = current;
                board = verified;
                token = granted;
                var project = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == projectId, ct);
                repositoryGrant = ProjectEndpoints.ProvisionedRepositoryGrant(project, approval.Repository, github);
                if (ProjectEndpoints.IsProvisionedRepository(project, approval.Repository) && repositoryGrant is null)
                    return Conflict("Repository authorization expired. Reopen review and authorize access.");
                proposal = WizardView(row).Proposal;
                if (!ValidManualBrief(proposal)) return Invalid("brief", "Remove secret-like content before publication.");
                var target = ReadWizardSnapshot(row) with { Repo = approval.Repository, Board = approval.Board,
                    TrackerVersion = approval.TrackerVersion, ProjectVersion = approval.ProjectVersion };
                row.Snapshot = JsonSerializer.Serialize(target);
                row.Publication = JsonSerializer.Serialize(new WizardPublication(new("BriefWriteStarted",
                    "GitHub publication is not yet confirmed. Prism checks for the existing issue before reconciling.", IssueUrl: approval.IssueUrl), null, approval));
                await SaveWizardStage(db, row, "BriefPending", clock, ct);
                await transaction.CommitAsync(ct);
            }
            var targetCurrent = await WizardTargetCurrent(projectId, ReadWizardSnapshot(row), db, ct)
                && await ProjectTrackerEndpoints.LoadActive(projectId, db, ct) is { } active && active.Version == approval.TrackerVersion;
            var issueAttempted = approval.Operation != "CreateAndLink";
            Task RecordAttempt(bool attempted, CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                if (attempted && repositoryGrant is not null && github.SetupGrantFor(approval.Repository.Split('/')[0]) != repositoryGrant)
                    throw new InvalidOperationException("Repository authorization changed before dispatch.");
                issueAttempted = attempted;
                return Task.CompletedTask;
            }
            // The provisioning marker is rechecked before dispatch; a recreated repository at the same URL is not the original target.
            if (targetCurrent && repositoryGrant is not null)
                targetCurrent = await GitHubRepositoryProvisioning.VerifiedNode(approval.Repository, projectId, repositoryGrant, ct) is not null;
            var result = targetCurrent && approval.ExpiresAt > clock.GetUtcNow()
                && (repositoryGrant is null || github.SetupGrantFor(approval.Repository.Split('/')[0]) == repositoryGrant)
                ? await runner.PrepareFeatureTask(projectId, approval.Repository, featureId, proposal, board,
                      await ProjectEndpoints.BoardGrant(projectId, board, db, github, ct) == token ? token : null,
                      approval.Column, ct, expectedIssue: approval.IssueUrl, includeAssumptions: true,
                     reconcileOnly: approval.Operation != "CreateAndLink", reviewedBrief: true, provisionedCredential: repositoryGrant?.Value,
                     recordAttempt: RecordAttempt)
                : new DotNetReactBootstrap.DeliveryResult("ReviewRequired", "The repository, board or authorization could not be reverified. No issue write was sent. Open a fresh review.");
            if (result.Status == "IssueAuthRequired" && repositoryGrant is not null)
                github.ForgetRepository(repositoryGrant);
            if (issueAttempted && result.IssueUrl is null) result = result with { Status = "IssueUnconfirmed" };
            row.Publication = JsonSerializer.Serialize(new WizardPublication(result with { IssueUrl = result.IssueUrl ?? approval.IssueUrl }, result.BoardColumn, approval));
            await SaveWizardStage(db, row, result is { IssueUrl: not null, BoardUrl: not null } ? "BriefPublished" : "BriefPending", clock, ct);
            return Results.Ok(WizardView(row));
        }
        finally { pilot.Slot.Release(); }
    });

    /// <summary>Serializes brief changes with feature adoption, project reset and local deletion.</summary>
    private static async Task<bool> LockBriefProject(Guid projectId, DevPrismDbContext db, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"SELECT id FROM projects WHERE id = {projectId} FOR UPDATE").ToArrayAsync(ct) is [_];

    /// <summary>Allows replacement only while the original brief has no GitHub issue or approved implementation.</summary>
    private static async Task<FeatureDeliveryPlanRecord?> EditableDesignBrief(Guid projectId, Guid featureId, DateTimeOffset? expected,
        DevPrismDbContext db, CancellationToken ct)
    {
        if (!await FeatureWorkIsOpen(projectId, featureId, db, ct)) return null;
        var row = await db.FeatureDeliveryPlans.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.FeatureId == featureId, ct);
        return row is { State: "BriefSaved", Publication: null } && row.UpdatedAt == expected
            && ReadWizardSnapshot(row) is { ManualBrief: true, BriefDesign: { Provider: SourceSelection.Penpot, FrameId: not null, OperationId: not null } }
            ? row : null;
    }

    internal sealed record FeatureBriefInput(Guid RequestId, string? Title, string? Description, string?[]? Criteria,
        Guid? DesignSelectionId = null, string? DesignProvider = null, string? DesignUrl = null, Guid? DesignOperationId = null,
        Guid? FeatureId = null, DateTimeOffset? ExpectedRevision = null, Guid? UsageGroup = null, CanvasLayout? DesignPreview = null);
    // Keep the route flag on any frame from the short-lived API pilot; those links are still valid references.
    internal sealed record BriefDesignReference(string Provider, string ScopeKey, Guid? FrameId = null, Guid? OperationId = null, bool Direct = false);
    internal sealed record BriefPublicationReview(string? Reason, BriefApproval? Approval = null, string? Blocker = null);
    internal sealed record BriefApproval(string Repository, string Board, Guid TrackerVersion, long ProjectVersion,
        DateTimeOffset BriefVersion, DateTimeOffset ExpiresAt, string Title, string Body, string Column, string Operation, string? IssueUrl = null);
    internal sealed record PublishBriefInput(bool Approved, BriefApproval? Review);
}
