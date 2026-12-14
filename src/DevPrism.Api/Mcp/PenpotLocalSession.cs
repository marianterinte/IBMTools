// Local Penpot credentials are shared by projects on this PC, never stored in the workspace database.
namespace DevPrism.Api.Mcp;

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

internal sealed class PenpotLocalSession
{
    private static readonly byte[] Entropy = "DevPrismAi/PenpotLocal/Pat/v1"u8.ToArray();
    private readonly string? path;
    private Snapshot snapshot = new(null, false, Guid.NewGuid(), "NotConnected", null);

    public PenpotLocalSession()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(localData)) return;
        path = Path.Combine(localData, "DevPrismAi", "penpot-local-pat.dpapi");
        snapshot = Load(path);
    }

    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal bool CanEdit => path is not null;
    internal string? Token => Volatile.Read(ref snapshot).Token;

    internal Status Describe()
    {
        var value = Volatile.Read(ref snapshot);
        return new(value.Token is not null, CanEdit, value.Unreadable, value.State == "Connected",
            value.State, value.CheckedAt, value.Version);
    }

    /// <summary>Replaces the existing credential only after its replacement has been verified and saved.</summary>
    internal void SaveVerified(string token, DateTimeOffset now)
    {
        if (!OperatingSystem.IsWindows() || path is null) throw new InvalidOperationException();
        var plaintext = Encoding.UTF8.GetBytes(token);
        try
        {
            var encrypted = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, encrypted);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        Volatile.Write(ref snapshot, new(token, false, Guid.NewGuid(), "Connected", now));
    }

    // Mutations are serialized by Gate. Keep the verification state separate from the persisted credential.
    internal void SetCheck(string state, DateTimeOffset now) =>
        Volatile.Write(ref snapshot, snapshot with { State = state, CheckedAt = now });

    internal void Disconnect()
    {
        if (path is null) throw new InvalidOperationException();
        if (snapshot.Token is not null || snapshot.Unreadable) File.Delete(path);
        Volatile.Write(ref snapshot, new(null, false, Guid.NewGuid(), "NotConnected", null));
    }

    [SupportedOSPlatform("windows")]
    private static Snapshot Load(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length is 0 or > 8192) return Unreadable();
            var encrypted = new byte[stream.Length];
            stream.ReadExactly(encrypted);
            var plaintext = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var value = Encoding.UTF8.GetString(plaintext);
                return PenpotLocal.ValidToken(value) ? new(value, false, Guid.NewGuid(), "NotChecked", null) : Unreadable();
            }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { return new(null, false, Guid.NewGuid(), "NotConnected", null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { return Unreadable(); }
    }

    private static Snapshot Unreadable() => new(null, true, Guid.NewGuid(), "StorageUnreadable", null);
    private sealed record Snapshot(string? Token, bool Unreadable, Guid Version, string State, DateTimeOffset? CheckedAt);
    internal sealed record Status(bool Configured, bool CanEdit, bool Unreadable, bool Connected, string State,
        DateTimeOffset? CheckedAt, Guid Version);
}
