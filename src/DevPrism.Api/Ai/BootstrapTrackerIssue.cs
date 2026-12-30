namespace DevPrism.Api.Ai;

using System.Text.Json;
using DevPrism.Api.Mcp;

internal sealed partial class DotNetReactBootstrap
{
    /// <summary>Uses the existing GitHub issue broker and marker, without publishing code or writing the board.</summary>
    internal async Task<GitHubProjectsRemote.DotNetIssue> EnsureTrackerIssue(Guid projectId, string repository, Guid featureId,
        OpenCodeModelProbe.PlanningProposal proposal, string? repositoryCredential, string boardCredential, bool issueAttempted,
        Func<bool, CancellationToken, Task> recordAttempt, Func<CancellationToken, Task<bool>> stillAuthorized, CancellationToken ct)
    {
        try
        {
            var secret = repositoryCredential ?? await ReadDemoRepositoryCredential(projectId, repository, ct);
            if (string.IsNullOrWhiteSpace(secret)) return new("IssueAuthRequired");
            if (proposal.Description.Contains("<!--", StringComparison.Ordinal)
                || new[] { proposal.Title, FeatureIssueBody(proposal, featureId, null, null, includeAssumptions: true) }
                    .Any(text => OpenCodeModelProbe.Sensitive(text, secret) || OpenCodeModelProbe.Sensitive(text, boardCredential)))
                return new("SensitiveInput");
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DevPrism/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var result = await EnsureFeatureIssue(http, repository, null, secret, proposal, featureId, null, null, ct,
                includeAssumptions: true, reconcileOnly: issueAttempted, recordAttempt: recordAttempt,
                stillAuthorized: () => stillAuthorized(ct));
            return new(result.Status, result.Url);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (IOException or HttpRequestException or JsonException
            or InvalidOperationException or System.ComponentModel.Win32Exception))
        { return new("IssueUnconfirmed"); }
    }
}
