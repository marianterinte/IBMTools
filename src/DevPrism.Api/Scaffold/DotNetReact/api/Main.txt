var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/api/health", () => new { status = "ok" });
app.MapGet("/api/dishes", () => new[]
{
    new { id = 1, name = "Tomato soup" },
    new { id = 2, name = "Mushroom risotto" },
});

app.Run();
