// Spec: Documentation V2.0/09-demo-echipa.md. Explicit provisioning for a dedicated demo project.
namespace DevPrism.Api.Local;

using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Seeds accounts and memberships without changing existing credentials or project data.</summary>
internal static class WorkspaceSeed
{
    /// <summary>Provisions the two demo identities for the explicitly selected project.</summary>
    internal static async Task<int> Run(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        if (!Guid.TryParse(config["DemoAuth:ProjectId"], out var projectId) || projectId == Guid.Empty)
        {
            logger.LogError("Set DemoAuth__ProjectId to the dedicated demo project before seeding.");
            return 1;
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DevPrismDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<WorkspaceUser>>();
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(129691246, 1)", ct);
            var project = await db.Projects.FindAsync([projectId], ct);
            if (project is null && !config.GetValue<bool>("DemoAuth:CreateProject"))
            {
                logger.LogError("The demo project does not exist. Set DemoAuth__CreateProject only for a fresh demo target.");
                return 1;
            }
            var manager = await EnsureUser(db, hasher, "manager@prism.demo", "Demo Manager", true, config["DemoAuth:ManagerPassword"], ct);
            var developer = await EnsureUser(db, hasher, "developer@prism.demo", "Demo Developer", false, config["DemoAuth:DeveloperPassword"], ct);
            if (manager is null || developer is null)
            {
                logger.LogError("Supply private demo passwords (12–256 characters) for new accounts; existing roles must match.");
                return 1;
            }
            if (project is null)
                db.Projects.Add(new() { Id = projectId, OwnerId = manager.Id, Name = "DishRating demo", Slug = "dishrating-demo", CreatedAt = DateTimeOffset.UtcNow });
            if (!await EnsureMembership(db, projectId, manager.Id, true, ct) || !await EnsureMembership(db, projectId, developer.Id, false, ct))
            {
                logger.LogError("An existing demo membership has a different role; review it before provisioning.");
                return 1;
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            logger.LogInformation("Demo accounts and project memberships are ready.");
            return 0;
        }
        catch (Exception error) when (error is NpgsqlException or DbUpdateException or InvalidOperationException or OperationCanceledException)
        {
            logger.LogError("Demo provisioning failed. Check the dedicated database connection and current migrations.");
            return 1;
        }
    }

    /// <summary>Uses an existing account as-is and requires a password only for a new row.</summary>
    private static async Task<WorkspaceUser?> EnsureUser(DevPrismDbContext db, IPasswordHasher<WorkspaceUser> hasher,
        string email, string name, bool manager, string? password, CancellationToken ct)
    {
        var existing = await db.WorkspaceUsers.SingleOrDefaultAsync(row => row.Email == email, ct);
        if (existing is not null) return existing.CanManageWorkstation == manager ? existing : null;
        if (password is not { Length: >= 12 and <= 256 } || string.IsNullOrWhiteSpace(password)) return null;
        var user = new WorkspaceUser { Id = Guid.NewGuid(), Email = email, Name = name, CanManageWorkstation = manager, PasswordHash = "" };
        user.PasswordHash = hasher.HashPassword(user, password);
        db.WorkspaceUsers.Add(user);
        return user;
    }

    /// <summary>Adds a missing membership; an unexpected existing role aborts provisioning.</summary>
    private static async Task<bool> EnsureMembership(DevPrismDbContext db, Guid project, Guid user, bool manager, CancellationToken ct)
    {
        var existing = await db.ProjectMemberships.FindAsync([project, user], ct);
        if (existing is not null) return existing.CanManageProject == manager;
        db.ProjectMemberships.Add(new() { ProjectId = project, UserId = user, CanManageProject = manager });
        return true;
    }
}
