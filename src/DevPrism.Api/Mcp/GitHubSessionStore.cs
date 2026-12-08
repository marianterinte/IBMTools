// Spec: 12_SECURITY_AND_OPERATIONS. Current-user protection for the verified read-only board session.
namespace DevPrism.Api.Mcp;

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed class GitHubSessionStore(string localData)
{
    private static readonly byte[] Entropy = "DevPrism/GitHubProjects/ReadOnlyGrant/v1"u8.ToArray();
    private readonly string? path = OperatingSystem.IsWindows() && Path.IsPathFullyQualified(localData)
        ? Path.Combine(localData, "DevPrismAi", "github-projects-session.dpapi") : null;

    public GitHubSessionStore() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) { }

    /// <summary>Restores the grant only for the current OAuth app and before its expiry.</summary>
    internal McpSessionState.AccessToken? Load(LocalOAuthCredentials.Pair? app, DateTimeOffset now)
    {
        if (!OperatingSystem.IsWindows() || path is null || app is null) return null;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > 16_384) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            var plain = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var saved = JsonSerializer.Deserialize<Grant>(plain);
                return saved is { Value.Length: > 0 and <= 4096 } && saved.ExpiresAt > now && saved.App == AppIdentity(app)
                    && !saved.Value.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch))
                    ? new(saved.Value, saved.ExpiresAt, saved.CanWriteProjects) : null;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { return null; }
    }

    /// <summary>Writes atomically after the provider verifies the read-only grant.</summary>
    internal void Save(LocalOAuthCredentials.Pair app, McpSessionState.AccessToken token)
    {
        if (OperatingSystem.IsWindows() && path is not null) SaveWindows(path, app, token);
    }

    [SupportedOSPlatform("windows")]
    private static void SaveWindows(string path, LocalOAuthCredentials.Pair app, McpSessionState.AccessToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Grant(AppIdentity(app), token.Value, token.ExpiresAt, token.CanWriteProjects));
        try
        {
            var encrypted = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, encrypted);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal void Clear()
    {
        if (path is not null && Directory.Exists(Path.GetDirectoryName(path))) File.Delete(path);
    }

    private static string AppIdentity(LocalOAuthCredentials.Pair app)
    {
        var bytes = Encoding.UTF8.GetBytes(app.ClientId + "\0" + app.Secret);
        try { return Convert.ToHexString(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private sealed record Grant(string App, string Value, DateTimeOffset ExpiresAt, bool CanWriteProjects = false);
}
