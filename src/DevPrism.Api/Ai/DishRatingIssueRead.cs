// Spec: 06_CONNECTORS_AND_SYNC and feature-delivery-poc/03. Bounded reads of confirmed delivery artifacts.
namespace DevPrism.Api.Ai;

using System.Globalization;
using System.Net;
using System.Text.Json;
using DevPrism.Api.Mcp;
using static RatingCodingPilot;

internal sealed partial class DotNetReactBootstrap
{
    /// <summary>Reads the recorded issue identity using the configured repository's local Git credentials.</summary>
    internal async Task<IssueObservation> ReadDeliveredIssue(Guid projectId, string repo, string url, CancellationToken ct)
    {
        var prefix = $"https://github.com/{repo}/issues/";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(url.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
            return new("Unavailable");
        return await ReadDeliveredArtifact(projectId, repo, $"issues/{number}", new IssueObservation("Unavailable"),
            status => new(status), issue => ProjectIssue(issue, number, url), ct);
    }

    /// <summary>Reads a PR by recorded number and verifies both repository/ref identities before projecting its current state.</summary>
    internal Task<PullObservation> ReadDeliveredPull(Guid projectId, string repo, string branch, int number, CancellationToken ct) =>
        ReadDeliveredArtifact(projectId, repo, $"pulls/{number}", new PullObservation("Unavailable"), status => new(status), item =>
        {
            if (!McpJson.Property(item, "head", out var head) || !McpJson.Property(item, "base", out var basis)
                || !McpJson.Property(head, "repo", out var headRepo) || !McpJson.Property(basis, "repo", out var baseRepo)
                || !string.Equals(McpJson.Text(headRepo, "full_name"), repo, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(McpJson.Text(baseRepo, "full_name"), repo, StringComparison.OrdinalIgnoreCase)
                || McpJson.Text(head, "ref") != branch || McpJson.Text(basis, "ref") != "main"
                || !GitHubRepoReader.ValidCommit(McpJson.Text(head, "sha")) || !GitHubRepoReader.ValidCommit(McpJson.Text(basis, "sha"))
                || McpJson.Text(item, "state") is not ("closed" or "open") || McpJson.Text(item, "title") is not { } title)
                return new("TargetUnconfirmed");
            var merged = McpJson.Property(item, "merged", out var marker) && marker.ValueKind == JsonValueKind.True;
            return new("ReadSucceeded", new(number, title[..Math.Min(title.Length, 350)], merged ? "merged" : McpJson.Text(item, "state")!,
                McpJson.Text(head, "sha")!, McpJson.Text(basis, "sha")!, DateTimeOffset.UtcNow));
        }, ct);

    /// <summary>Projects bounded GitHub data at a fixed, server-resolved endpoint.</summary>
    private async Task<T> ReadDeliveredArtifact<T>(Guid projectId, string repo, string path, T unavailable, Func<string, T> error,
        Func<JsonElement, T> project, CancellationToken ct)
    {
        if (Target(projectId, repo, feature: true) is not { } target) return unavailable;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var cancel = deadline.Token;
        try
        {
            if (!await CheckOrigin(target, cancel)) return unavailable;
            var login = await Run(target.Git, ["-C", target.Directory, "credential", "fill"],
                $"protocol=https\nhost=github.com\npath={repo}.git\n\n", cancel, 8192, nonInteractiveGit: true);
            var secret = login.Exit == 0 ? login.Output.Split('\n').Select(line => line.TrimEnd('\r'))
                .FirstOrDefault(line => line.StartsWith("password=", StringComparison.Ordinal))?[9..] : null;
            if (string.IsNullOrWhiteSpace(secret)) return error("SignInRequired");
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DevPrism/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Send(http, HttpMethod.Get, $"https://api.github.com/repos/{repo}/{path}", secret, null, cancel);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.NotFound) return error("AccessUnconfirmed");
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return error("RateLimited");
            if (!response.IsSuccessStatusCode) return unavailable;
            using var body = await ReadJson(response, cancel);
            var item = body.RootElement;
            if (new[] { McpJson.Text(item, "title"), McpJson.Text(item, "body") }.Any(text => text is not null && OpenCodeModelProbe.Sensitive(text, secret)))
                return error("ContentHidden");
            return project(item);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested && exception is (IOException or HttpRequestException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)) { return unavailable; }
    }

    /// <summary>Excludes PRs and strips the broker marker from the human-facing issue body.</summary>
    private static IssueObservation ProjectIssue(JsonElement issue, int number, string url)
    {
        if (issue.ValueKind != JsonValueKind.Object || issue.TryGetProperty("pull_request", out _)
            || !string.Equals(McpJson.Text(issue, "html_url"), url, StringComparison.OrdinalIgnoreCase)
            || McpJson.Text(issue, "state") is not ("open" or "closed") || McpJson.Text(issue, "title") is not { } title) return new("Unavailable");
        var text = McpJson.Text(issue, "body") ?? "";
        if (text.StartsWith("<!-- devprism:", StringComparison.Ordinal) && text.IndexOf('\n') is >= 0 and var end) text = text[(end + 1)..];
        return new("ReadSucceeded", new(number, title[..Math.Min(title.Length, 350)], McpJson.Text(issue, "state")!,
            text[..Math.Min(text.Length, 6000)], text.Length > 6000, DateTimeOffset.UtcNow));
    }

    internal sealed record IssueObservation(string Status, IssueDetails? Issue = null);
    internal sealed record IssueDetails(int Number, string Title, string State, string Description, bool Truncated, DateTimeOffset ObservedAt);
    internal sealed record PullObservation(string Status, PullDetails? Pull = null);
    internal sealed record PullDetails(int Number, string Title, string State, string Head, string Base, DateTimeOffset ObservedAt);
}
