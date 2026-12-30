// Spec: Documentation/dev-prism-ai-specs/04_ARCHITECTURE.md and 11_API_AND_EVENTS.md.
// Composition root for the loopback API and packaged React application.
using DevPrism.Api.Ai;
using DevPrism.Api.Features;
using DevPrism.Api.Local;
using DevPrism.Api.Mcp;
using DevPrism.Api.Projects;
using DevPrism.Api.Sync;
using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
// OAuth callback queries can contain a one-time code. Do not log request URLs.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 64 * 1024;
    options.ListenLocalhost(LocalWorkspace.Port, endpoint => endpoint.UseHttps());
});
builder.Services.AddProblemDetails();
builder.Services.AddMemoryCache();
builder.Services.AddWorkspaceAuth();
builder.Services.AddOpenApi("v1");
builder.Services.AddDbContext<DevPrismDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DevPrism")));
builder.Services.AddHostedService<SyncRunRecovery>();
builder.Services.AddHostedService<FeatureWizardWorker>();
builder.Services.AddHostedService<FeatureTrackerWorker>();
builder.Services.AddHostedService<MonitoringDemo>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<McpSessionState>();
builder.Services.AddSingleton<FigmaCredentials>();
builder.Services.AddSingleton<FigmaPat>();
builder.Services.AddSingleton<FigmaRest>();
builder.Services.AddSingleton<PenpotLocalSession>();
builder.Services.AddSingleton<GrafanaLocalSession>();
builder.Services.AddSingleton<McpAuthorization>();
builder.Services.AddSingleton<GitHubCredentials>();
builder.Services.AddSingleton<GitHubSessionStore>();
builder.Services.AddSingleton<GitHubAuthorization>();
builder.Services.AddSingleton<GitHubRepoReader>();
builder.Services.AddSingleton(services => new TeamGitHub(services.GetRequiredService<IConfiguration>(), services.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<IbmProfiles>();
builder.Services.AddSingleton<DevelopmentUsage>();
builder.Services.AddSingleton<OpenCodeModelProbe>();
builder.Services.AddSingleton<RatingCodingPilot>();
builder.Services.AddSingleton<LocalRepoCoding>();
builder.Services.AddSingleton<GitHubRepositoryRun>();
builder.Services.AddSingleton<ManagedDeliveryWorkspace>();
builder.Services.AddSingleton<DotNetReactBootstrap>();
builder.Services.AddSingleton<BoardItemProofs>();
builder.Services.AddSingleton<DishRatingPreview>();
if (builder.Configuration.GetValue<bool>("AppPreview:StartOnStartup"))
    builder.Services.AddHostedService<DemoPreviewStartup>();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(LocalWorkspace.EnforceBoundary);
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.Use(WorkspaceAccess.Enforce);

var api = app.MapGroup("/api/v1").RequireAuthorization();
api.MapWorkspaceAuth();
api.MapWorkspaceAdmin();
api.MapProjects();
api.MapProjectCode();
api.MapDemoReset();
api.MapAppPreview();
api.MapMonitoring();
api.MapSourceSelections();
api.MapProjectTrackers();
api.MapMcp();
api.MapFigmaCredentials();
api.MapFigmaRest();
api.MapPenpotLocal();
api.MapGrafanaLocal();
api.MapGitHubProjects(app);
api.MapIbmProfiles();
api.MapProjectChat();
api.MapFeatureWizard();
api.MapPost("/mcp/figma-desktop/check", FigmaDesktopCheck.Run)
    .Produces<FigmaDesktopCheck.Observation>().ProducesProblem(409);
McpOperations.MapCallbacks(app, api);
api.MapFeatures();
api.MapFeatureBoardLinks();
api.MapDecisions();
api.MapDecisionImpact();
api.MapFeatureCollaboration();
api.MapProjectBrain();
api.MapSemanticMemory();
api.MapTeamDelivery();
api.MapTeamActivity();
api.MapSyncRuns();
app.MapOpenApi("/api/openapi/{documentName}.json");
api.MapGet("/health", LocalHealth.Check).AllowAnonymous().Produces<LocalHealth.Status>().Produces<LocalHealth.Status>(503);

app.MapFallback(static async context =>
{
    var request = context.Request;
    var index = context.RequestServices.GetRequiredService<IWebHostEnvironment>()
        .WebRootFileProvider.GetFileInfo("index.html");

    // Keep browser navigation separate from API errors and missing static assets.
    if ((!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        || request.Path.StartsWithSegments("/api")
        || request.Path.StartsWithSegments("/media")
        || !request.GetTypedHeaders().Accept.Any(header =>
            header.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && header.Quality != 0)
        || !index.Exists)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    context.Response.ContentType = "text/html; charset=utf-8";
    context.Response.Headers.CacheControl = "no-cache";
    if (!HttpMethods.IsHead(request.Method))
    {
        await context.Response.SendFileAsync(index, context.RequestAborted);
    }
});

if (args.Contains("--seed-demo", StringComparer.Ordinal))
{
    var exit = await WorkspaceSeed.Run(app.Services, app.Configuration, app.Logger);
    await app.DisposeAsync();
    return exit;
}

// Do not start HTTP traffic or hosted workers until the opted-in database upgrade succeeds.
if (!await StartupMigrations.ApplyIfEnabledAsync(app.Configuration, app.Logger))
{
    await app.DisposeAsync();
    return 1;
}

await app.RunAsync();
return 0;
