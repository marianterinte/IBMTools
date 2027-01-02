// Spec: Documentation/dev-prism-ai-specs/05_DATA_MODEL.md (relational boundaries).
namespace DevPrism.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

/// <summary>Owns the schema for the durable local read model.</summary>
public sealed class DevPrismDbContext(DbContextOptions<DevPrismDbContext> options) : DbContext(options)
{
    /// <summary>Returns stored workspaces; callers must explicitly constrain operator scope.</summary>
    public DbSet<ProjectRecord> Projects => Set<ProjectRecord>();

    /// <summary>Returns source configuration rows; callers must explicitly constrain project scope.</summary>
    public DbSet<ConnectionRecord> Connections => Set<ConnectionRecord>();

    /// <summary>Returns recorded import attempts; callers constrain project scope.</summary>
    public DbSet<SyncRunRecord> SyncRuns => Set<SyncRunRecord>();

    /// <summary>Returns locally authored features within a caller-supplied project scope.</summary>
    public DbSet<FeatureRecord> Features => Set<FeatureRecord>();
    public DbSet<TeamFeatureWorkRecord> TeamFeatureWork => Set<TeamFeatureWorkRecord>();
    public DbSet<TeamGitHubIdentity> TeamGitHubIdentities => Set<TeamGitHubIdentity>();

    /// <summary>Returns local decision history scoped by project and feature.</summary>
    public DbSet<DecisionVersionRecord> Decisions => Set<DecisionVersionRecord>();

    public DbSet<McpProfileRecord> McpProfiles => Set<McpProfileRecord>();

    /// <summary>Returns active tracker selections, at most one per local project.</summary>
    public DbSet<ProjectTrackerRecord> ProjectTrackers => Set<ProjectTrackerRecord>();

    /// <summary>Returns observed tracker item links, always constrained by callers to a project.</summary>
    public DbSet<FeatureBoardLinkRecord> FeatureBoardLinks => Set<FeatureBoardLinkRecord>();
    public DbSet<FeatureTrackerSyncRecord> FeatureTrackerSync => Set<FeatureTrackerSyncRecord>();

    /// <summary>Returns durable sessions and their turns; API callers must check project ownership.</summary>
    public DbSet<ProjectChatSessionRecord> ChatSessions => Set<ProjectChatSessionRecord>();
    public DbSet<ProjectChatTurnRecord> ChatTurns => Set<ProjectChatTurnRecord>();
    public DbSet<ChatPlanReceiptRecord> ChatPlanReceipts => Set<ChatPlanReceiptRecord>();
    public DbSet<FeatureDeliveryPlanRecord> FeatureDeliveryPlans => Set<FeatureDeliveryPlanRecord>();
    public DbSet<FeatureSuggestionRun> FeatureSuggestionRuns => Set<FeatureSuggestionRun>();
    public DbSet<FeatureSuggestionChoice> FeatureSuggestionChoices => Set<FeatureSuggestionChoice>();
    public DbSet<FeatureSuggestionContextRecord> FeatureSuggestionContexts => Set<FeatureSuggestionContextRecord>();
    public DbSet<ProjectSpecRevision> ProjectSpecRevisions => Set<ProjectSpecRevision>();
    public DbSet<DevelopmentUsageRecord> DevelopmentUsage => Set<DevelopmentUsageRecord>();
    public DbSet<DevelopmentRateRecord> DevelopmentRates => Set<DevelopmentRateRecord>();

    /// <summary>Authenticated actor for a request scope, never populated by background jobs.</summary>
    public Guid? WorkspaceUserId { get; set; }

    public DbSet<WorkspaceUser> WorkspaceUsers => Set<WorkspaceUser>();
    public DbSet<ProjectMembership> ProjectMemberships => Set<ProjectMembership>();
    public DbSet<FeatureComment> FeatureComments => Set<FeatureComment>();
    public DbSet<RatingConflictReview> RatingConflictReviews => Set<RatingConflictReview>();

    /// <summary>Defines stable IDs, provider scope keys, and optimistic concurrency.</summary>
    /// <param name="modelBuilder">The EF Core schema builder.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var project = modelBuilder.Entity<ProjectRecord>();
        project.ToTable("projects");
        project.HasKey(row => row.Id);
        project.Property(row => row.Id).HasColumnName("id");
        project.Property(row => row.OwnerId).HasColumnName("owner_id");
        project.Property(row => row.Slug).HasColumnName("slug").HasMaxLength(80);
        project.Property(row => row.Name).HasColumnName("name").HasMaxLength(160);
        project.Property(row => row.CreatedAt).HasColumnName("created_at");
        project.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        project.Property(row => row.BackendStack).HasColumnName("backend_stack").HasMaxLength(30);
        project.Property(row => row.FrontendStack).HasColumnName("frontend_stack").HasMaxLength(30);
        project.Property(row => row.GitHubRepository).HasColumnName("github_repository").HasMaxLength(140);
        project.Property(row => row.TeamTargetBranch).HasColumnName("team_target_branch").HasMaxLength(255);
        project.Property(row => row.CodeRules).HasColumnName("code_rules").HasColumnType("jsonb");
        project.Property(row => row.CodeRulesRevision).HasColumnName("code_rules_revision").IsConcurrencyToken();
        project.Property(row => row.Provisioning).HasColumnName("provisioning").HasColumnType("jsonb").IsConcurrencyToken();
        project.Property(row => row.StarterTemplate).HasColumnName("starter_template").HasMaxLength(32);
        project.Property(row => row.SemanticAnalysisEnabled).HasColumnName("semantic_analysis_enabled").IsConcurrencyToken();
        project.HasIndex(row => new { row.OwnerId, row.Slug }).IsUnique();

        var connection = modelBuilder.Entity<ConnectionRecord>();
        connection.ToTable("connections");
        connection.HasKey(row => row.Id);
        connection.HasAlternateKey(row => new { row.ProjectId, row.Id });
        connection.Property(row => row.Id).HasColumnName("id");
        connection.Property(row => row.ProjectId).HasColumnName("project_id");
        connection.Property(row => row.Provider).HasColumnName("provider").HasMaxLength(32);
        connection.Property(row => row.ScopeKey).HasColumnName("scope_key").HasMaxLength(400);
        connection.Property(row => row.SecretReference).HasColumnName("secret_ref").HasMaxLength(180);
        connection.Property(row => row.Enabled).HasColumnName("enabled");
        connection.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        connection.HasIndex(row => new { row.ProjectId, row.Provider, row.ScopeKey }).IsUnique();
        connection.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        var profile = modelBuilder.Entity<McpProfileRecord>();
        profile.ToTable("mcp_profiles", table => table.HasCheckConstraint("ck_mcp_profiles_provider",
            "provider IN ('AzureDevOpsBoards','Figma')"));
        profile.HasKey(row => row.Id);
        profile.Property(row => row.Id).HasColumnName("id");
        profile.Property(row => row.ProjectId).HasColumnName("project_id");
        profile.Property(row => row.Provider).HasColumnName("provider").HasMaxLength(32);
        profile.Property(row => row.Endpoint).HasColumnName("endpoint").HasMaxLength(255);
        profile.Property(row => row.Enabled).HasColumnName("enabled");
        profile.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        profile.HasIndex(row => row.Provider).HasFilter("project_id IS NULL").IsUnique();
        profile.HasIndex(row => new { row.ProjectId, row.Provider }).HasFilter("project_id IS NOT NULL").IsUnique();
        profile.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);

        var tracker = modelBuilder.Entity<ProjectTrackerRecord>();
        tracker.ToTable("project_trackers");
        tracker.HasKey(row => row.ProjectId);
        tracker.Property(row => row.ProjectId).HasColumnName("project_id").ValueGeneratedNever();
        tracker.Property(row => row.SelectionId).HasColumnName("selection_id");
        tracker.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        tracker.Property(row => row.AutoSync).HasColumnName("auto_sync").IsConcurrencyToken();
        tracker.HasOne<ConnectionRecord>().WithMany()
            .HasForeignKey(row => new { row.ProjectId, row.SelectionId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_project_trackers_scoped_connection");

        ConfigureSyncRuns(modelBuilder);
        ConfigureFeatures(modelBuilder);
        ConfigureFeatureBoardLinks(modelBuilder);
        var trackerSync = modelBuilder.Entity<FeatureTrackerSyncRecord>();
        trackerSync.ToTable("feature_tracker_sync").HasKey(row => new { row.ProjectId, row.FeatureId });
        trackerSync.HasIndex(row => row.NextAttemptAt);
        trackerSync.HasOne<FeatureRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.FeatureId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Cascade);
        ConfigureDecisions(modelBuilder);
        ConfigureChat(modelBuilder);
        ConfigureFeatureDelivery(modelBuilder);
        var suggestion = modelBuilder.Entity<FeatureSuggestionRun>();
        suggestion.ToTable("feature_suggestion_runs").HasKey(row => new { row.ProjectId, row.Id });
        suggestion.Property(row => row.Stage).HasMaxLength(32);
        suggestion.Property(row => row.Result).HasColumnType("jsonb");
        suggestion.Property(row => row.Problem).HasMaxLength(64);
        suggestion.HasIndex(row => new { row.ProjectId, row.StartedAt });
        suggestion.HasIndex(row => row.ProjectId).IsUnique().HasFilter("\"Stage\" IN ('Generating', 'Checking')");
        suggestion.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        var choice = modelBuilder.Entity<FeatureSuggestionChoice>();
        choice.ToTable("feature_suggestion_choices").HasKey(row => new { row.ProjectId, row.Key });
        choice.Property(row => row.Key).HasMaxLength(180);
        choice.Property(row => row.Revision).IsConcurrencyToken();
        choice.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        var context = modelBuilder.Entity<FeatureSuggestionContextRecord>();
        context.ToTable("feature_suggestion_contexts").HasKey(row => new { row.ProjectId, row.UserId });
        context.Property(row => row.Snapshot).HasColumnType("jsonb");
        context.HasOne<ProjectMembership>().WithMany().HasForeignKey(row => new { row.ProjectId, row.UserId }).OnDelete(DeleteBehavior.Cascade);
        var spec = modelBuilder.Entity<ProjectSpecRevision>();
        spec.ToTable("project_spec_revisions").HasKey(row => new { row.ProjectId, row.Revision });
        spec.Property(row => row.Document).HasColumnType("jsonb");
        spec.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        ConfigureWorkspaceAccounts(modelBuilder);
        ConfigureDevelopmentCosts(modelBuilder);
        var work = modelBuilder.Entity<TeamFeatureWorkRecord>();
        work.ToTable("team_feature_work").HasKey(row => new { row.ProjectId, row.FeatureId });
        work.Property(row => row.Version).IsConcurrencyToken();
        work.Property(row => row.Data).HasColumnType("jsonb");
        work.HasOne<FeatureRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.FeatureId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Cascade);
        var identity = modelBuilder.Entity<TeamGitHubIdentity>();
        identity.ToTable("team_github_identities").HasKey(row => new { row.ProjectId, row.UserId });
        identity.Property(row => row.AccountId).HasMaxLength(256);
        identity.Property(row => row.Login).HasMaxLength(100);
        identity.HasIndex(row => new { row.ProjectId, row.AccountId }).IsUnique();
        identity.HasOne<ProjectMembership>().WithMany().HasForeignKey(row => new { row.ProjectId, row.UserId }).OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>Indexes the project ledger; deleting a feature does not erase its recorded consumption.</summary>
    private static void ConfigureDevelopmentCosts(ModelBuilder modelBuilder)
    {
        var usage = modelBuilder.Entity<DevelopmentUsageRecord>();
        usage.ToTable("development_usage").HasKey(row => row.Id);
        usage.Property(row => row.Model).HasMaxLength(160);
        usage.Property(row => row.Operation).HasMaxLength(32);
        usage.Property(row => row.Outcome).HasMaxLength(40);
        usage.HasIndex(row => new { row.ProjectId, row.StartedAt });
        usage.HasIndex(row => new { row.ProjectId, row.CorrelationId });
        usage.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        var rate = modelBuilder.Entity<DevelopmentRateRecord>();
        rate.ToTable("development_rates").HasKey(row => new { row.ProjectId, row.Model });
        rate.Property(row => row.Model).HasMaxLength(160);
        rate.Property(row => row.InputUsdPerMillion).HasPrecision(12, 6);
        rate.Property(row => row.OutputUsdPerMillion).HasPrecision(12, 6);
        rate.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>Enforces user identity and project-scoped feature collaboration references.</summary>
    private static void ConfigureWorkspaceAccounts(ModelBuilder modelBuilder)
    {
        var user = modelBuilder.Entity<WorkspaceUser>();
        user.ToTable("workspace_users");
        user.HasKey(row => row.Id);
        user.Property(row => row.Email).HasMaxLength(254);
        user.Property(row => row.Name).HasMaxLength(100);
        user.Property(row => row.PasswordHash).HasMaxLength(512);
        user.HasIndex(row => row.Email).IsUnique();

        var membership = modelBuilder.Entity<ProjectMembership>();
        membership.ToTable("project_memberships");
        membership.HasKey(row => new { row.ProjectId, row.UserId });
        membership.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        membership.HasOne<WorkspaceUser>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);

        var comment = modelBuilder.Entity<FeatureComment>();
        comment.ToTable("feature_comments");
        comment.HasKey(row => row.Id);
        comment.Property(row => row.Text).HasMaxLength(2000);
        comment.HasIndex(row => new { row.ProjectId, row.FeatureId, row.CreatedAt, row.Id });
        comment.HasOne<FeatureRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.FeatureId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Cascade);
        comment.HasOne<WorkspaceUser>().WithMany().HasForeignKey(row => row.AuthorId).OnDelete(DeleteBehavior.Restrict);

        var review = modelBuilder.Entity<RatingConflictReview>();
        review.ToTable("rating_conflict_reviews");
        review.HasKey(row => new { row.ProjectId, row.FeatureId, row.Fingerprint });
        review.Property(row => row.Fingerprint).HasMaxLength(64);
        review.HasOne<FeatureRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.FeatureId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Cascade);
        review.HasOne<WorkspaceUser>().WithMany().HasForeignKey(row => row.ReviewerId).OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>Constrains delivery to a project and keeps one initial plan per feature in the pilot.</summary>
    private static void ConfigureFeatureDelivery(ModelBuilder modelBuilder)
    {
        var plan = modelBuilder.Entity<FeatureDeliveryPlanRecord>();
        plan.ToTable("feature_delivery_plans");
        plan.HasKey(row => new { row.ProjectId, row.Id });
        plan.HasIndex(row => new { row.ProjectId, row.FeatureId }).IsUnique();
        plan.HasIndex(row => new { row.State, row.UpdatedAt });
        plan.Property(row => row.Snapshot).HasColumnType("jsonb");
        plan.Property(row => row.ApprovedPlan).HasColumnType("jsonb");
        plan.Property(row => row.Evidence).HasColumnType("jsonb");
        plan.Property(row => row.Candidate).HasColumnType("jsonb");
        plan.Property(row => row.Publication).HasColumnType("jsonb");
        plan.Property(row => row.State).HasMaxLength(24).IsConcurrencyToken();
        plan.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        plan.HasOne<FeatureRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.FeatureId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>Scopes turns by project and session, with deterministic order and cascading deletion of a session's history.</summary>
    private static void ConfigureChat(ModelBuilder modelBuilder)
    {
        var session = modelBuilder.Entity<ProjectChatSessionRecord>();
        session.ToTable("project_chat_sessions");
        session.HasKey(row => new { row.ProjectId, row.Id });
        session.Property(row => row.ProjectId).HasColumnName("project_id");
        session.Property(row => row.Id).HasColumnName("id");
        session.Property(row => row.CreatedAt).HasColumnName("created_at");
        session.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        session.Property(row => row.TurnCount).HasColumnName("turn_count");
        session.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Cascade);
        var turn = modelBuilder.Entity<ProjectChatTurnRecord>();
        turn.ToTable("project_chat_turns");
        turn.HasKey(row => new { row.ProjectId, row.SessionId, row.Id });
        turn.Property(row => row.ProjectId).HasColumnName("project_id");
        turn.Property(row => row.SessionId).HasColumnName("session_id");
        turn.Property(row => row.Id).HasColumnName("id");
        turn.Property(row => row.Position).HasColumnName("position");
        turn.Property(row => row.Intent).HasColumnName("intent").HasMaxLength(16);
        turn.Property(row => row.Text).HasColumnName("text").HasMaxLength(2200);
        turn.Property(row => row.ReplyJson).HasColumnName("reply").HasColumnType("jsonb");
        turn.Property(row => row.CreatedAt).HasColumnName("created_at");
        turn.HasIndex(row => new { row.ProjectId, row.SessionId, row.Position }).IsUnique();
        turn.HasOne<ProjectChatSessionRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, Id = row.SessionId })
            .OnDelete(DeleteBehavior.Cascade);

        var receipt = modelBuilder.Entity<ChatPlanReceiptRecord>();
        receipt.ToTable("chat_plan_receipts");
        receipt.HasKey(row => new { row.ProjectId, row.SessionId, row.PlanVersion });
        receipt.Property(row => row.ProjectId).HasColumnName("project_id");
        receipt.Property(row => row.SessionId).HasColumnName("session_id");
        receipt.Property(row => row.PlanId).HasColumnName("plan_id");
        receipt.Property(row => row.PlanVersion).HasColumnName("plan_version");
        receipt.Property(row => row.FeatureId).HasColumnName("feature_id");
        receipt.Property(row => row.FeatureName).HasColumnName("feature_name").HasMaxLength(160);
        receipt.Property(row => row.CreatedAt).HasColumnName("created_at");
        receipt.HasIndex(row => new { row.ProjectId, row.SessionId, row.PlanId }).IsUnique();
        receipt.HasOne<ProjectChatTurnRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.SessionId, Id = row.PlanVersion })
            .OnDelete(DeleteBehavior.Cascade);
        receipt.HasOne<FeatureRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.FeatureId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>Keeps one feature per external card within the same configured source, with scoped references on both ends.</summary>
    private static void ConfigureFeatureBoardLinks(ModelBuilder modelBuilder)
    {
        var link = modelBuilder.Entity<FeatureBoardLinkRecord>();
        link.ToTable("feature_board_links");
        link.HasKey(row => row.Id);
        link.Property(row => row.Id).HasColumnName("id");
        link.Property(row => row.ProjectId).HasColumnName("project_id");
        link.Property(row => row.FeatureId).HasColumnName("feature_id");
        link.Property(row => row.SelectionId).HasColumnName("selection_id");
        link.Property(row => row.ItemId).HasColumnName("item_id").HasMaxLength(24);
        link.Property(row => row.Title).HasColumnName("title").HasMaxLength(350);
        link.Property(row => row.SourceUrl).HasColumnName("source_url").HasMaxLength(2048);
        link.Property(row => row.ObservedAt).HasColumnName("observed_at");
        link.HasIndex(row => new { row.ProjectId, row.SelectionId, row.ItemId }).IsUnique().HasDatabaseName("ux_feature_board_links_item");
        link.HasOne<FeatureRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.FeatureId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Restrict);
        link.HasOne<ConnectionRecord>().WithMany().HasForeignKey(row => new { row.ProjectId, row.SelectionId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_feature_board_links_scoped_connection");
    }

    /// <summary>Constrains decision versions and keeps the approved version unique per project key.</summary>
    private static void ConfigureDecisions(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<DecisionVersionRecord>();
        row.ToTable("decision_versions", table =>
        {
            table.HasCheckConstraint("ck_decision_revision", "revision > 0");
            table.HasCheckConstraint("ck_decision_approval", "(state = 'Draft' AND approved_by IS NULL AND approved_at IS NULL) OR (state IN ('Approved','Superseded') AND approved_by IS NOT NULL AND approved_at IS NOT NULL)");
        });
        row.HasKey(value => value.Id);
        row.Property(value => value.Id).HasColumnName("id");
        row.Property(value => value.ProjectId).HasColumnName("project_id");
        row.Property(value => value.FeatureId).HasColumnName("feature_id");
        row.Property(value => value.Key).HasColumnName("key").HasMaxLength(80);
        row.Property(value => value.Revision).HasColumnName("revision");
        row.Property(value => value.Statement).HasColumnName("statement").HasMaxLength(2000);
        row.Property(value => value.Rationale).HasColumnName("rationale").HasMaxLength(2000);
        row.Property(value => value.AuthoredBy).HasColumnName("authored_by");
        row.Property(value => value.CreatedAt).HasColumnName("created_at");
        row.Property(value => value.State).HasColumnName("state").HasConversion<string>().HasMaxLength(16).IsConcurrencyToken();
        row.Property(value => value.ApprovedBy).HasColumnName("approved_by");
        row.Property(value => value.ApprovedAt).HasColumnName("approved_at");
        row.HasOne<FeatureRecord>().WithMany().HasForeignKey(value => new { value.ProjectId, value.FeatureId })
            .HasPrincipalKey(value => new { value.ProjectId, value.Id }).OnDelete(DeleteBehavior.Restrict);
        row.HasIndex(value => new { value.ProjectId, value.Key, value.Revision }).IsUnique();
        row.HasIndex(value => new { value.ProjectId, value.Key, value.State }).IsUnique()
            .HasFilter("state IN ('Draft','Approved')");
    }

    /// <summary>Keeps feature identity and keys scoped to their project.</summary>
    private static void ConfigureFeatures(ModelBuilder modelBuilder)
    {
        var feature = modelBuilder.Entity<FeatureRecord>();
        feature.ToTable("features", table => table.HasCheckConstraint("ck_features_kind", "kind IN ('feature', 'user-story')"));
        feature.HasKey(row => row.Id);
        feature.HasAlternateKey(row => new { row.ProjectId, row.Id });
        feature.Property(row => row.Id).HasColumnName("id");
        feature.Property(row => row.ProjectId).HasColumnName("project_id");
        feature.Property(row => row.Key).HasColumnName("key").HasMaxLength(80);
        feature.Property(row => row.Kind).HasColumnName("kind").HasMaxLength(16).HasDefaultValue(FeatureRecord.Feature);
        feature.Property(row => row.Name).HasColumnName("name").HasMaxLength(160);
        feature.Property(row => row.Description).HasColumnName("description").HasMaxLength(2000);
        feature.Property(row => row.CreatedAt).HasColumnName("created_at");
        feature.Property(row => row.CreatedBy).HasColumnName("created_by");
        feature.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
        feature.Property(row => row.DoneAt).HasColumnName("done_at");
        feature.Property(row => row.ArchivedAt).HasColumnName("archived_at");
        feature.Property(row => row.LifecycleRevision).HasColumnName("lifecycle_revision").IsConcurrencyToken();
        feature.Property(row => row.DesignOperationId).HasColumnName("design_operation_id");
        feature.HasIndex(row => new { row.ProjectId, row.Key }).IsUnique().HasDatabaseName("ux_features_project_key");
        feature.HasOne<ProjectRecord>().WithMany().HasForeignKey(row => row.ProjectId).OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>Enforces scoped references and the one-active-run laptop limit in PostgreSQL.</summary>
    private static void ConfigureSyncRuns(ModelBuilder modelBuilder)
    {
        var run = modelBuilder.Entity<SyncRunRecord>();
        run.ToTable("sync_runs", table =>
        {
            table.HasCheckConstraint("ck_sync_runs_slot", "active_slot = 1");
            table.HasCheckConstraint("ck_sync_runs_state", "state IN ('Queued','Running','Succeeded','Partial','Failed','Interrupted','Cancelled')");
            table.HasCheckConstraint("ck_sync_runs_operation", "operation IN ('Probe','Import')");
            table.HasCheckConstraint("ck_sync_runs_version", "connection_version > 0");
        });
        run.HasKey(row => row.Id);
        run.Property(row => row.Id).HasColumnName("id");
        run.Property(row => row.ProjectId).HasColumnName("project_id");
        run.Property(row => row.ConnectionId).HasColumnName("connection_id");
        run.Property(row => row.ConnectionVersion).HasColumnName("connection_version");
        run.Property(row => row.Operation).HasColumnName("operation").HasConversion<string>().HasMaxLength(16);
        run.Property(row => row.State).HasColumnName("state").HasConversion<string>().HasMaxLength(16).IsConcurrencyToken();
        run.Property(row => row.RequestedAt).HasColumnName("requested_at");
        run.Property(row => row.StartedAt).HasColumnName("started_at");
        run.Property(row => row.FinishedAt).HasColumnName("finished_at");
        run.Property(row => row.ReasonCode).HasColumnName("reason_code").HasMaxLength(64);
        run.HasOne<ConnectionRecord>().WithMany()
            .HasForeignKey(row => new { row.ProjectId, row.ConnectionId })
            .HasPrincipalKey(row => new { row.ProjectId, row.Id })
            .OnDelete(DeleteBehavior.Restrict);
        run.HasIndex(row => new { row.ProjectId, row.RequestedAt, row.Id });

        // All active attempts share a single slot, even across connections and projects.
        run.Property<int>("ActiveSlot").HasColumnName("active_slot").HasDefaultValue(1);
        run.HasIndex("ActiveSlot").HasDatabaseName("ux_sync_runs_single_active").IsUnique()
            .HasFilter("state IN ('Queued','Running')");
    }
}
