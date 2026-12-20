// Spec: Documentation V2.0/09-demo-echipa.md. Provision developers on projects managed by the signed-in admin.
namespace DevPrism.Api.Local;

using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Manages local demo developers without exposing password hashes or privileged account creation.</summary>
internal static class WorkspaceAdmin
{
    /// <summary>Registers project-scoped membership listing and developer provisioning.</summary>
    internal static void MapWorkspaceAdmin(this RouteGroupBuilder api)
    {
        var members = api.MapGroup("/projects/{projectId:guid}/admin/members")
            .RequireAuthorization(policy => policy.RequireRole(WorkspaceAccess.Manager));
        members.MapGet("", List).Produces<MemberList>().Produces(403).Produces(404).ProducesProblem(503);
        members.MapPost("", Create).Produces<CreatedDeveloper>(201).ProducesValidationProblem()
            .Produces(403).Produces(404).ProducesProblem(409).ProducesProblem(503);
        members.MapPost("/assign", Assign).Produces<Member>(201).Produces(403).Produces(404).ProducesProblem(409);
    }

    /// <summary>Assigns an existing developer without modifying their credentials or other memberships.</summary>
    private static Task<IResult> Assign(Guid projectId, ExistingDeveloper input, HttpContext context, DevPrismDbContext db,
        CancellationToken ct) => ForAdmin(context, db, ct, async () =>
    {
        var email = input.Email?.Trim().ToLowerInvariant();
        if (email is not { Length: > 0 and <= 254 } || !new EmailAddressAttribute().IsValid(email))
            return Results.Problem(statusCode: 400, title: "Enter the existing developer's email address.");
        var account = await db.WorkspaceUsers.AsNoTracking().SingleOrDefaultAsync(user => user.Email == email && !user.CanManageWorkstation, ct);
        if (account is null) return Results.NotFound();
        var membership = await db.ProjectMemberships.FindAsync([projectId, account.Id], ct);
        if (membership is null)
        {
            db.ProjectMemberships.Add(new() { ProjectId = projectId, UserId = account.Id });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            { return Results.Problem(statusCode: 409, title: "Membership changed. Refresh the member list."); }
        }
        return Results.Json(new Member(account.Id, account.Name, account.Email, membership?.CanManageProject == true ? "Manager" : "Developer"), statusCode: 201);
    });

    /// <summary>Lists member names, emails and project roles, but no credential data.</summary>
    private static Task<IResult> List(Guid projectId, HttpContext context, DevPrismDbContext db, CancellationToken ct) =>
        ForAdmin(context, db, ct, async () =>
        {
            var members = await (from membership in db.ProjectMemberships.AsNoTracking()
                                 join user in db.WorkspaceUsers on membership.UserId equals user.Id
                                 where membership.ProjectId == projectId
                                 orderby user.Email
                                 select new Member(user.Id, user.Name, user.Email, membership.CanManageProject ? "Manager" : "Developer"))
                .Take(101).ToArrayAsync(ct);
            return Results.Ok(new MemberList(members.Take(100).ToArray(), members.Length > 100));
        });

    /// <summary>Creates the account and project membership together and returns its initial password once.</summary>
    private static Task<IResult> Create(Guid projectId, NewDeveloper input, HttpContext context, DevPrismDbContext db,
        IPasswordHasher<WorkspaceUser> hasher, CancellationToken ct) => ForAdmin(context, db, ct, async () =>
    {
        var name = input.Name?.Trim();
        var email = input.Email?.Trim().ToLowerInvariant();
        var errors = new Dictionary<string, string[]>();
        if (name is not { Length: > 0 and <= 100 } || name.Any(char.IsControl))
            errors["name"] = ["Enter a display name of 1–100 characters."];
        if (email is not { Length: > 0 and <= 254 } || email.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch))
            || !new EmailAddressAttribute().IsValid(email))
            errors["email"] = ["Enter a valid email address (at most 254 characters)."];
        if (errors.Count != 0) return Results.ValidationProblem(errors);

        var password = $"Prism-{Convert.ToHexString(RandomNumberGenerator.GetBytes(12))}";
        var account = new WorkspaceUser { Id = Guid.NewGuid(), Email = email!, Name = name!, PasswordHash = "" };
        account.PasswordHash = hasher.HashPassword(account, password);
        db.WorkspaceUsers.Add(account);
        db.ProjectMemberships.Add(new() { ProjectId = projectId, UserId = account.Id });
        await db.SaveChangesAsync(ct);
        return Results.Json(new CreatedDeveloper(new(account.Id, account.Name, account.Email, "Developer"), password), statusCode: 201);
    });

    /// <summary>Rechecks the current admin role in PostgreSQL instead of relying only on the cookie claim.</summary>
    private static async Task<IResult> ForAdmin(HttpContext context, DevPrismDbContext db, CancellationToken ct, Func<Task<IResult>> action)
    {
        if (!context.CanManageProject()) return Results.Forbid();
        try
        {
            if (!await db.WorkspaceUsers.AsNoTracking().AnyAsync(user => user.Id == db.WorkspaceUserId && user.CanManageWorkstation, ct))
                return Results.Forbid();
            return await action();
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_workspace_users_Email" })
        { return Results.Problem(statusCode: 409, title: "An account already uses this email. No account or password was changed."); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        { return Results.NotFound(); }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or DbUpdateException { InnerException: NpgsqlException })
        { return Results.Problem(statusCode: 503, title: "User administration is unavailable. Refresh the member list before retrying."); }
    }

    internal sealed record NewDeveloper(string? Name, string? Email);
    internal sealed record ExistingDeveloper(string? Email);
    internal sealed record Member(Guid Id, string Name, string Email, string Role);
    internal sealed record MemberList(Member[] Items, bool Truncated);
    internal sealed record CreatedDeveloper(Member Member, string InitialPassword);
}
