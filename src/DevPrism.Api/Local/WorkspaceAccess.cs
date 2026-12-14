// Spec: Documentation V2.0/09-demo-echipa.md. The loopback boundary is independent of account and project access.
namespace DevPrism.Api.Local;

using System.Security.Claims;
using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Enforces workspace authorization centrally, including read operations that use POST for provider checks.</summary>
internal static class WorkspaceAccess
{
    internal const string Manager = "Manager";

    /// <summary>Limits queries to projects explicitly assigned to the authenticated account.</summary>
    internal static IQueryable<ProjectRecord> Visible(DevPrismDbContext db) => db.Projects.Where(project =>
        db.ProjectMemberships.Any(member => member.ProjectId == project.Id && member.UserId == db.WorkspaceUserId));

    /// <summary>Marks an authenticated POST as safe for developers within the named project.</summary>
    internal static RouteHandlerBuilder AllowProjectMember(this RouteHandlerBuilder route) => route.WithMetadata(new MemberAction());

    /// <summary>Establishes the actor and checks project membership and write permissions before a handler runs.</summary>
    internal static async Task Enforce(HttpContext context, RequestDelegate next)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint is null || endpoint.Metadata.GetMetadata<IAuthorizeData>() is null
            || endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            await next(context);
            return;
        }

        if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            context.Response.StatusCode = 401;
            return;
        }

        var db = context.RequestServices.GetRequiredService<DevPrismDbContext>();
        db.WorkspaceUserId = userId;
        var request = context.Request;
        var managed = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
            && endpoint.Metadata.GetMetadata<MemberAction>() is null;
        var workstation = endpoint.Metadata.GetMetadata<WorkstationAction>() is not null;
        if (workstation && !context.User.IsInRole(Manager))
        {
            context.Response.StatusCode = 403;
            return;
        }

        if (request.RouteValues.TryGetValue("projectId", out var value) && Guid.TryParse(value?.ToString(), out var projectId))
        {
            bool? role;
            try
            {
                role = await db.ProjectMemberships.AsNoTracking().Where(row => row.ProjectId == projectId && row.UserId == userId)
                    .Select(row => (bool?)row.CanManageProject).SingleOrDefaultAsync(context.RequestAborted);
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException or InvalidOperationException)
            {
                await Results.Problem(statusCode: 503, title: "Project access is unavailable.").ExecuteAsync(context);
                return;
            }
            if (role is null)
            {
                context.Response.StatusCode = 404;
                return;
            }
            if (managed && !role.Value)
            {
                context.Response.StatusCode = 403;
                return;
            }
            context.Items[typeof(WorkspaceAccess)] = role.Value;
        }
        else if (managed && !context.User.IsInRole(Manager))
        {
            context.Response.StatusCode = 403;
            return;
        }

        await next(context);
    }

    private sealed class MemberAction;
    private sealed class WorkstationAction;

    /// <summary>Restricts scoped handlers that modify credentials shared by the workstation.</summary>
    internal static RouteHandlerBuilder WorkstationOnly(this RouteHandlerBuilder route) => route.WithMetadata(new WorkstationAction());

    /// <summary>Returns the project role already checked by the request middleware.</summary>
    internal static bool CanManageProject(this HttpContext context) => context.Items[typeof(WorkspaceAccess)] is true;
}
