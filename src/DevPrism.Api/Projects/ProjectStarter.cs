namespace DevPrism.Api.Projects;

using System.IO.Compression;
using System.Net;
using System.Resources;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevPrism.Infrastructure.Persistence;

/// <summary>One versioned, dependency-locked template for both the source download and the offline preview.</summary>
internal static class ProjectStarter
{
    internal const string DotNetReact = "dotnet-react-v1";
    internal const string ApiProject = "Starter.Api.csproj";

    internal static bool Supports(string? backend, string? frontend) => backend == ".NET" && frontend == "React";

    internal static bool IsInitialized(ProjectRecord project) => project.StarterTemplate == DotNetReact;

    internal static void Stage(string directory, string slug, string name)
    {
        foreach (var (path, text) in Files(slug, name))
        {
            var destination = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, text);
        }
    }

    internal static byte[] Download(string slug, string name)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, text) in Files(slug, name))
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(text);
            }
        return stream.ToArray();
    }

    internal static Dictionary<string, string> Source(ProjectRecord project) => Files(project.Slug, project.Name)
        .ToDictionary(file => file.Path, file => file.Text.ReplaceLineEndings("\n"), StringComparer.Ordinal);

    private static IEnumerable<(string Path, string Text)> Files(string slug, string name)
    {
        // Use the same pinned inputs as the DishRating offline build image; keep the application itself independent.
        yield return ("api/" + ApiProject, Read("DishRatingStarter/api/DishRating.Api.csproj"));
        yield return ("api/Program.cs", Read("ProjectStarter/Program.cs.txt"));
        yield return ("web/index.html", Read("ProjectStarter/index.html").Replace("__PROJECT_TITLE__", WebUtility.HtmlEncode(name), StringComparison.Ordinal));
        yield return ("web/src/main.jsx", Read("ProjectStarter/main.jsx").Replace("__PROJECT_NAME__", JsonSerializer.Serialize(name), StringComparison.Ordinal));
        yield return ("web/vite.config.js", Read("ProjectStarter/vite.config.js"));
        yield return ("README.md", Read("ProjectStarter/README.md"));

        var package = JsonNode.Parse(Read("DishRatingStarter/web/package.json"))!.AsObject();
        package["name"] = slug + "-web";
        package["scripts"]!.AsObject().Remove("test");
        var locked = JsonNode.Parse(Read("DishRatingStarter/web/package-lock.json"))!;
        locked["name"] = slug + "-web";
        locked["packages"]![""]!["name"] = slug + "-web";
        var format = new JsonSerializerOptions(JsonSerializerOptions.Default) { WriteIndented = true };
        yield return ("web/package.json", package.ToJsonString(format) + "\n");
        yield return ("web/package-lock.json", locked.ToJsonString(format) + "\n");
    }

    private static string Read(string resource)
    {
        var assembly = typeof(ProjectStarter).Assembly;
        var name = assembly.GetManifestResourceNames().SingleOrDefault(name => name.Replace('\\', '/') == resource);
        using var stream = (name is null ? null : assembly.GetManifestResourceStream(name))
            ?? throw new MissingManifestResourceException("A packaged starter source file is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
