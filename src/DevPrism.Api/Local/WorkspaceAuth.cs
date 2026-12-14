// Spec: Documentation V2.0/09-demo-echipa.md. Cookie sign-in for explicitly provisioned local accounts.
namespace DevPrism.Api.Local;

using System.Security.Claims;
using System.Threading.RateLimiting;
using DevPrism.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

/// <summary>Registers standard cookie authentication and a rate-limited local login endpoint.</summary>
internal static class WorkspaceAuth
{
    private const string LoginLimit = "workspace-login";
    private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;
    private static readonly Lazy<WorkspaceUser> UnknownAccount = new(() =>
    {
        var account = new WorkspaceUser { Email = "", Name = "", PasswordHash = "" };
        account.PasswordHash = new PasswordHasher<WorkspaceUser>().HashPassword(account, Guid.NewGuid().ToString("N"));
        return account;
    });

    /// <summary>Configures Secure, HttpOnly cookies and a bounded attempt rate for this single listener.</summary>
    internal static void AddWorkspaceAuth(this IServiceCollection services)
    {
        services.AddAuthentication(Scheme).AddCookie(options =>
        {
            options.Cookie.Name = "__Host-PrismSession";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax; // OAuth callbacks return on a top-level navigation.
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = context => SetStatus(context.Response, 401);
            options.Events.OnRedirectToAccessDenied = context => SetStatus(context.Response, 403);
        });
        services.AddAuthorization();
        services.AddScoped<IPasswordHasher<WorkspaceUser>, PasswordHasher<WorkspaceUser>>();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddPolicy(LoginLimit, _ => RateLimitPartition.GetFixedWindowLimiter(LoginLimit,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 12, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    /// <summary>Exposes only login, session status and logout. There is no public account creation.</summary>
    internal static void MapWorkspaceAuth(this RouteGroupBuilder api)
    {
        var routes = api.MapGroup("/auth");
        routes.MapPost("/login", Login).AllowAnonymous().RequireRateLimiting(LoginLimit)
            .Produces<Session>().Produces(401).Produces(429).ProducesProblem(503);
        routes.MapGet("/session", (HttpContext context) => Results.Ok(Current(context.User))).Produces<Session>();
        routes.MapPost("/logout", (Delegate)Logout).AllowProjectMember().Produces(204);
    }

    /// <summary>Verifies credentials without exposing which account field was incorrect.</summary>
    private static async Task<IResult> Login(LoginInput input, HttpContext context, DevPrismDbContext db,
        IPasswordHasher<WorkspaceUser> hasher, CancellationToken ct)
    {
        var email = input.Email?.Trim().ToLowerInvariant();
        if (email is not { Length: > 0 and <= 254 } || email.Any(char.IsControl)
            || input.Password is not { Length: > 0 and <= 256 }) return Results.Unauthorized();
        try
        {
            var account = await db.WorkspaceUsers.AsNoTracking().SingleOrDefaultAsync(row => row.Email == email, ct);
            var candidate = account ?? UnknownAccount.Value;
            if (hasher.VerifyHashedPassword(candidate, candidate.PasswordHash, input.Password) == PasswordVerificationResult.Failed
                || account is null) return Results.Unauthorized();
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, account.Id.ToString("D")), new(ClaimTypes.Name, account.Name) };
            if (account.CanManageWorkstation) claims.Add(new(ClaimTypes.Role, WorkspaceAccess.Manager));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme));
            await context.SignInAsync(Scheme, principal);
            return Results.Ok(Current(principal));
        }
        catch (Exception error) when (error is NpgsqlException or InvalidOperationException or TimeoutException)
        { return Results.Problem(statusCode: 503, title: "Workspace sign-in is unavailable."); }
    }

    /// <summary>Clears the browser session without changing provider account grants.</summary>
    private static async Task<IResult> Logout(HttpContext context)
    {
        await context.SignOutAsync(Scheme);
        return Results.NoContent();
    }

    /// <summary>Returns a public projection of the authenticated principal.</summary>
    private static Session Current(ClaimsPrincipal principal) => new(Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.Identity?.Name ?? "", principal.IsInRole(WorkspaceAccess.Manager));

    /// <summary>Keeps the REST contract on redirects generated by the cookie handler.</summary>
    private static Task SetStatus(HttpResponse response, int code)
    {
        response.StatusCode = code;
        return Task.CompletedTask;
    }

    internal sealed record LoginInput(string? Email, string? Password);
    internal sealed record Session(Guid Id, string Name, bool CanManageWorkstation);
}
