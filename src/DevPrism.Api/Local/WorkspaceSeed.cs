// Spec: Documentation V2.0/09-demo-echipa.md. Explicit provisioning for a dedicated demo project.
namespace DevPrism.Api.Local;

using System.Data;
using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Provisions accounts for an explicitly selected demo project.</summary>
internal static class WorkspaceSeed
{
    /// <summary>Preserves existing credentials unless the operator explicitly requests the simple demo accounts.</summary>
    internal static async Task<int> Run(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        if (!Guid.TryParse(config["DemoAuth:ProjectId"], out var projectId) || projectId == Guid.Empty)
        {
            logger.LogError("Set DemoAuth__ProjectId to the dedicated demo project before seeding.");
            return 1;
        }
        var simple = config.GetValue<bool>("DemoAuth:SimplePasswords");
        var create = config.GetValue<bool>("DemoAuth:CreateProject");
        if (simple && (create || !Guid.TryParse(config["DemoReset:ProjectId"], out var demoProject) || demoProject != projectId))
        {
            logger.LogError("Simple demo passwords require the existing dedicated project configured in DemoReset:ProjectId.");
            return 1;
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DevPrismDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<WorkspaceUser>>();
        try
        {
            if (simple)
            {
                try { _ = StartupMigrations.VerifiedTarget(config); }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                {
                    logger.LogError("Simple demo passwords require Database:ExpectedHost, ExpectedPort and ExpectedName to match the configured database.");
                    return 1;
                }
                if ((await db.Database.GetPendingMigrationsAsync(ct)).Any())
                {
                    logger.LogError("Apply the Prism migrations before provisioning simple demo accounts.");
                    return 1;
                }
            }
            await using var tx = await db.Database.BeginTransactionAsync(simple ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted, ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(129691246, 1)", ct);
            var project = await db.Projects.FindAsync([projectId], ct);
            if (project is null && !create)
            {
                logger.LogError("The demo project does not exist. Set DemoAuth__CreateProject only for a fresh demo target.");
                return 1;
            }
            if (simple)
            {
                if (!await ProvisionSimpleAccounts(db, hasher, projectId, ct))
                {
                    logger.LogError("An existing demo account has an unexpected role or access to another project. No account was changed.");
                    return 1;
                }
            }
            else
            {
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

    /// <summary>Sets known test passwords only for the reserved demo identities, without replacing account IDs.</summary>
    private static async Task<bool> ProvisionSimpleAccounts(DevPrismDbContext db, IPasswordHasher<WorkspaceUser> hasher,
        Guid projectId, CancellationToken ct)
    {
        (string Email, string Name, string Password, bool Manager)[] accounts =
        [
            ("manager@prism.demo", "Demo Manager", "manager", true),
            ("developer@prism.demo", "Demo Developer", "developer", false),
            ("developer1@prism.demo", "Developer 1", "developer", false),
            ("developer2@prism.demo", "Developer 2", "developer", false),
        ];
        foreach (var (email, name, password, manager) in accounts)
        {
            var user = await db.WorkspaceUsers.SingleOrDefaultAsync(row => row.Email == email, ct);
            if (user is null)
            {
                user = new WorkspaceUser { Id = Guid.NewGuid(), Email = email, Name = name, CanManageWorkstation = manager, PasswordHash = "" };
                db.WorkspaceUsers.Add(user);
            }
            else if (user.CanManageWorkstation != manager ||
                await db.ProjectMemberships.AnyAsync(row => row.UserId == user.Id && row.ProjectId != projectId, ct) ||
                await db.Projects.AnyAsync(row => row.OwnerId == user.Id && row.Id != projectId, ct)) return false;

            if (!await EnsureMembership(db, projectId, user.Id, manager, ct)) return false;
            if (user.PasswordHash.Length == 0 || hasher.VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed)
                user.PasswordHash = hasher.HashPassword(user, password);
        }
        return true;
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
