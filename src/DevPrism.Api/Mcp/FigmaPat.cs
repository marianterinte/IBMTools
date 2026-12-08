// Spec: 06_CONNECTORS_AND_SYNC and 12_SECURITY_AND_OPERATIONS. Protected local credentials for the Figma REST preview.
namespace DevPrism.Api.Mcp;

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

/// <summary>Stores one REST token per Windows user, independently of the Remote MCP OAuth credentials.</summary>
internal sealed class FigmaPat
{
    private static readonly byte[] Entropy = "DevPrismAi/Figma/RestPat/v1"u8.ToArray();
    private readonly string? path;
    private Snapshot snapshot = new(null, false);
    private DateTimeOffset? retryAfter;

    public FigmaPat() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) { }

    /// <summary>Loads protected state from the current user's local application data directory.</summary>
    internal FigmaPat(string localData)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(localData)) return;
        path = Path.Combine(localData, "DevPrismAi", "figma-rest-pat.dpapi");
        snapshot = Load(path);
    }

    internal SemaphoreSlim Operation { get; } = new(1, 1);
    internal bool CanEdit => path is not null;
    internal string? Token => Volatile.Read(ref snapshot).Token;

    /// <summary>Honors rate-limit hints across this token's saved sources. Access while holding Operation.</summary>
    internal DateTimeOffset? RetryAfter { get => retryAfter; set => retryAfter = value; }

    /// <summary>Returns storage status without including any part of the token or treating it as verified.</summary>
    internal Status Describe()
    {
        var current = Volatile.Read(ref snapshot);
        return new(current.Token is not null, CanEdit, current.Unreadable, current.Version);
    }

    /// <summary>Accepts a printable ASCII header value without whitespace.</summary>
    internal static bool Valid(string? token) => token is { Length: >= 16 and <= 512 }
        && token.All(ch => ch is >= '!' and <= '~') && !token.Contains(',');

    /// <summary>Atomically replaces the protected token file; publish the new state only after the write succeeds.</summary>
    internal void Save(string token)
    {
        if (!OperatingSystem.IsWindows() || path is null) throw new InvalidOperationException();
        var plaintext = Encoding.UTF8.GetBytes(token);
        try
        {
            var encrypted = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, encrypted);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        // Re-saving credentials cannot reset the provider's quota for this account.
        Volatile.Write(ref snapshot, new(token, false));
    }

    /// <summary>Removes only Prism's local copy. The Figma account grant is managed separately.</summary>
    internal void Remove()
    {
        if (path is null) throw new InvalidOperationException();
        if (Volatile.Read(ref snapshot) is not { Token: null, Unreadable: false }) File.Delete(path);
        Volatile.Write(ref snapshot, new(null, false));
    }

    /// <summary>Loads a bounded DPAPI file and distinguishes absent storage from unreadable storage.</summary>
    [SupportedOSPlatform("windows")]
    private static Snapshot Load(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length is 0 or > 8192) return new(null, true);
            var encrypted = new byte[stream.Length];
            stream.ReadExactly(encrypted);
            var plaintext = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var value = Encoding.UTF8.GetString(plaintext);
                return Valid(value) ? new(value, false) : new(null, true);
            }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return new(null, false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException) { return new(null, true); }
    }

    /// <summary>Immutable server-side credential snapshot. Never serialized.</summary>
    private sealed class Snapshot(string? token, bool unreadable)
    {
        internal string? Token { get; } = token;
        internal bool Unreadable { get; } = unreadable;
        internal Guid Version { get; } = Guid.NewGuid();
    }

    /// <summary>Redacted workstation status returned by the local settings endpoints.</summary>
    internal sealed record Status(bool Configured, bool CanEdit, bool Unreadable, Guid Version);
}
