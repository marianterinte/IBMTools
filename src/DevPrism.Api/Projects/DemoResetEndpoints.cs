// Spec: 05_DATA_MODEL, 11_API_AND_EVENTS and 12_SECURITY_AND_OPERATIONS. Read-only inventory for one opt-in demo workspace.
namespace DevPrism.Api.Projects;

using System.Data;
using DevPrism.Api.Ai;
using DevPrism.Api.Local;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Shows the proposed scope without modifying Prism or contacting a provider.</summary>
internal static class DemoResetEndpoints
{
    /// <summary>Exposes only the review route; there is no reset mutation in this increment.</summary>
    internal static void MapDemoReset(this RouteGroupBuilder api) => api
        .MapGet("/projects/{projectId:guid}/demo-reset/preview", Preview)
        .Produces<Review>().Produces(404).ProducesProblem(403).ProducesProblem(503);

    /// <summary>Enables review only for the workstation's explicitly selected demo project.</summary>
    internal static bool ReviewEnabled(Guid projectId, IConfiguration configuration) => projectId != Guid.Empty
        && Guid.TryParse(configuration["DemoReset:ProjectId"], out var allowed) && allowed == projectId;

    /// <summary>Reads a consistent inventory for the explicitly enabled demo and local operator.</summary>
    private static async Task<IResult> Preview(Guid projectId, IConfiguration configuration, DevPrismDbContext db, CancellationToken ct)
    {
        if (!ReviewEnabled(projectId, configuration)) return Results.NotFound();
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("DevPrism"))) return Unavailable();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", token);
            var implementation = ProjectChatEndpoints.WizardImplementationStates;
            var publication = ProjectChatEndpoints.WizardPublicationStates;
            var row = await db.Projects.AsNoTracking()
                .Where(p => p.Id == projectId && p.OwnerId == LocalWorkspace.OperatorId)
                .Select(p => new
                {
                    p.Name,
                    p.Slug,
                    p.GitHubRepository,
                    Counts = new Inventory(
                        db.Features.Count(f => f.ProjectId == p.Id && f.Kind == FeatureRecord.Feature),
                        db.Features.Count(f => f.ProjectId == p.Id && f.Kind == FeatureRecord.UserStory),
                        db.ChatSessions.Count(s => s.ProjectId == p.Id),
                        db.ChatTurns.Count(t => t.ProjectId == p.Id),
                        db.ChatPlanReceipts.Count(r => r.ProjectId == p.Id),
                        db.Decisions.Count(d => d.ProjectId == p.Id),
                        db.FeatureBoardLinks.Count(l => l.ProjectId == p.Id),
                        db.FeatureDeliveryPlans.Count(d => d.ProjectId == p.Id)),
                    HasActiveWork = db.SyncRuns.Any(r => r.ProjectId == p.Id && (r.State == SyncRunState.Queued || r.State == SyncRunState.Running))
                        || db.FeatureDeliveryPlans.Any(d => d.ProjectId == p.Id
                            && (d.State == "Queued" || implementation.Contains(d.State) || publication.Contains(d.State))),
                }).SingleOrDefaultAsync(token);
            if (row is null) return Results.NotFound();
            await transaction.CommitAsync(token);
            return Results.Ok(new Review(row.Name, row.Slug, row.Counts, row.HasActiveWork,
                GitHubRepoRef.Parse(row.GitHubRepository)));
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Unavailable();
        }
    }

    /// <summary>Distinguishes a failed inventory from an empty demo without leaking database details.</summary>
    private static IResult Unavailable() => Results.Problem(statusCode: 503, title: "The demo inventory could not be read. No reset was run.");

    /// <summary>Counts only rows in the selected project, with no content or credentials.</summary>
    internal sealed record Inventory(int Features, int UserStories, int Conversations, int Messages, int Receipts,
        int Decisions, int BoardLinks, int DeliveryPlans);

    /// <summary>Contains the locally saved repository, not a list of remotely verified issues.</summary>
    internal sealed record Review(string ProjectName, string ProjectSlug, Inventory Counts, bool HasActiveWork,
        string? SavedRepository);
}
