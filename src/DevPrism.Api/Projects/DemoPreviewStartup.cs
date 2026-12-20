// Documentation V2.0/08-demo-local.md — starts the explicitly configured local demo checkout for starter.bat.
namespace DevPrism.Api.Projects;

using DevPrism.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal sealed class DemoPreviewStartup(IConfiguration config, IServiceScopeFactory scopes, DishRatingPreview preview,
    ILogger<DemoPreviewStartup> logger) : BackgroundService
{
    /// <summary>Starts the configured preview when stopped; leaves other pods and running previews alone.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Guid.TryParse(config["AppPreview:ProjectId"], out var projectId) || projectId == Guid.Empty)
        {
            logger.LogWarning("Demo preview startup needs an AppPreview project profile.");
            return;
        }
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DevPrismDbContext>();
            var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectId, stoppingToken);
            if (project is null)
            {
                logger.LogWarning("The configured demo preview project was not found.");
                return;
            }
            var state = await preview.RestoreOnStartup(projectId, project.GitHubRepository, stoppingToken);
            if (state == "Starting") logger.LogInformation("Queued the local DishRating preview from its configured checkout.");
            else if (state == "Resumed") logger.LogInformation("Resumed the existing DishRating preview pod.");
            else if (state != "Ready") logger.LogWarning("Demo preview was not started: {State}. Use App preview to inspect it.", state);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or InvalidOperationException)
        { logger.LogWarning("Demo preview startup could not read the project settings."); }
    }
}
