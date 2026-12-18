// ADR-39. Records each admitted model dispatch independently of chat and feature transactions.
namespace DevPrism.Api.Ai;

using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal sealed class DevelopmentUsage(IServiceScopeFactory scopes, TimeProvider clock, ILogger<DevelopmentUsage> logger)
{
    internal sealed record Attribution(Guid Project, string Operation, Guid? Feature = null, Guid? Correlation = null, Guid? Actor = null);

    /// <summary>Records the dispatch before calling IBM, so an interrupted process still leaves an unknown outcome.</summary>
    internal async Task<Guid?> Begin(Attribution target, string model, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var saved = await Write(async (db, token) =>
        {
            db.DevelopmentUsage.Add(new() { Id = id, ProjectId = target.Project, FeatureId = target.Feature,
                CorrelationId = target.Correlation, ActorId = target.Actor, Operation = target.Operation, Model = model,
                StartedAt = clock.GetUtcNow(), Outcome = "Unconfirmed" });
            await db.SaveChangesAsync(token);
        }, ct);
        return saved ? id : null;
    }

    /// <summary>Completes the entry even if the browser has disconnected. Missing usage remains null.</summary>
    internal Task Complete(Guid id, string outcome, int? input, int? output) => Write(async (db, ct) =>
    {
        await db.DevelopmentUsage.Where(row => row.Id == id).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Outcome, outcome).SetProperty(row => row.InputTokens, input)
            .SetProperty(row => row.OutputTokens, output), ct);
    }, CancellationToken.None);

    private async Task<bool> Write(Func<DevPrismDbContext, CancellationToken, Task> write, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await write(scope.ServiceProvider.GetRequiredService<DevPrismDbContext>(), deadline.Token);
            return true;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (DbUpdateException or NpgsqlException or TimeoutException or OperationCanceledException))
        {
            logger.LogWarning("Prism could not persist model usage metadata.");
            return false;
        }
    }
}
