// ADR-42. Verifies and provisions one top-level folder in the connected local Grafana organization.
namespace DevPrism.Api.Mcp;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DevPrism.Api.Projects;

internal static partial class GrafanaFolderProvisioning
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 128 * 1024 };

    internal sealed record FolderAccess(string Status, long? Organization = null);

    /// <summary>Separates Grafana availability, token authorization and permission to create top-level folders.</summary>
    internal static async Task<FolderAccess> CheckAccess(string token, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var (status, organization) = await Send(HttpMethod.Get, "/api/org", token, null, deadline.Token);
            if (status != HttpStatusCode.OK) return new(AccessFailure(status));
            if (!McpJson.Property(organization, "id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || number <= 0)
                return new("Unavailable");
            var (permissionStatus, permissions) = await Send(HttpMethod.Get, "/api/access-control/user/permissions", token, null, deadline.Token);
            if (permissionStatus != HttpStatusCode.OK) return new(AccessFailure(permissionStatus));
            if (permissions.ValueKind != JsonValueKind.Object) return new("Unavailable");
            return McpJson.Property(permissions, "folders:create", out var scopes) && scopes.ValueKind == JsonValueKind.Array
                && scopes.EnumerateArray().Any(scope => scope.ValueKind == JsonValueKind.String && scope.GetString() is "" or "folders:*" or "folders:uid:general" or "*")
                ? new("Ready", number) : new("PermissionRequired");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("Unavailable"); }
    }

    internal static async Task<long?> EditableOrganization(string token, CancellationToken ct) =>
        (await CheckAccess(token, ct)).Organization;

    private static string AccessFailure(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "TokenRejected",
        HttpStatusCode.Forbidden => "PermissionRequired",
        _ => "Unavailable",
    };

    internal static async Task<bool> Create(string uid, string title, string token, CancellationToken ct)
    {
        var (status, _) = await Send(HttpMethod.Post, "/api/folders", token, new { uid, title }, ct);
        return status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests;
    }

    internal static async Task<bool> Verify(string uid, string title, string token, CancellationToken ct)
    {
        var (status, folder) = await Send(HttpMethod.Get, "/api/folders/" + uid, token, null, ct);
        return status == HttpStatusCode.OK && McpJson.Text(folder, "uid") == uid && McpJson.Text(folder, "title") == title;
    }

    internal static string FolderUrl(string uid, long organization) => $"{MonitoringDemo.Grafana}/dashboards/f/{uid}?orgId={organization}";

    private static async Task<(HttpStatusCode Status, JsonElement Data)> Send(HttpMethod method, string route,
        string token, object? body, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(method, MonitoringDemo.Grafana + route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode || method != HttpMethod.Get) return (response.StatusCode, default);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return (response.StatusCode, json.RootElement.Clone());
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (OperationCanceledException or HttpRequestException or JsonException))
        { return (0, default); }
    }
}
