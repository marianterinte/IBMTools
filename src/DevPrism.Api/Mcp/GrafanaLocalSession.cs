// ADR-36, INV-09. Per-workstation credential for the fixed local Grafana service.
namespace DevPrism.Api.Mcp;

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

/// <summary>Persists a verified token using Windows DPAPI and exposes only redacted status.</summary>
internal sealed class GrafanaLocalSession
{
    private static readonly byte[] Entropy = "DevPrismAi/Grafana/ServiceAccount/v1"u8.ToArray();
    private readonly string? path;
    private Snapshot snapshot = new(null, "NotConnected", null);

    public GrafanaLocalSession() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) { }

    /// <summary>Loads the token without restoring a stale connection result.</summary>
    internal GrafanaLocalSession(string localData)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(localData)) return;
        path = Path.Combine(localData, "DevPrismAi", "grafana-local-token.dpapi");
        snapshot = Load(path);
    }

    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal bool CanEdit => path is not null;
    internal string? Token => Volatile.Read(ref snapshot).Token;

    internal Status Describe()
    {
        var current = Volatile.Read(ref snapshot);
        return new(current.Token is not null, CanEdit, current.State, current.CheckedAt);
    }

    /// <summary>Replaces the previous token only after verification and successful protected storage.</summary>
    internal void Save(string token, DateTimeOffset now)
    {
        if (!OperatingSystem.IsWindows() || path is null) throw new InvalidOperationException();
        var plaintext = Encoding.UTF8.GetBytes(token);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            File.Delete(temp);
        }
        Volatile.Write(ref snapshot, new(token, "Connected", now));
    }

    /// <summary>Records a new observation without replacing the credential. Call under Gate.</summary>
    internal void SetCheck(string state, DateTimeOffset now) => Volatile.Write(ref snapshot, snapshot with { State = state, CheckedAt = now });

    /// <summary>Removes the workstation copy; revocation is managed in Grafana.</summary>
    internal void Disconnect()
    {
        if (path is null) throw new InvalidOperationException();
        if (snapshot.Token is not null || snapshot.State == "StorageUnreadable") File.Delete(path);
        Volatile.Write(ref snapshot, new(null, "NotConnected", null));
    }

    [SupportedOSPlatform("windows")]
    private static Snapshot Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is 0 or > 8192) return new(null, "StorageUnreadable", null);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            var plain = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var token = Encoding.UTF8.GetString(plain);
                return GrafanaLocal.ValidToken(token) ? new(token, "NotChecked", null) : new(null, "StorageUnreadable", null);
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return new(null, "NotConnected", null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException) { return new(null, "StorageUnreadable", null); }
    }

    private sealed record Snapshot(string? Token, string State, DateTimeOffset? CheckedAt);
    internal sealed record Status(bool Configured, bool CanEdit, string State, DateTimeOffset? CheckedAt);
}
