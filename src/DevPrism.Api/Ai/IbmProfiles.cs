// Spec: 09_CHAT_AND_ACTIONS and 12_SECURITY_AND_OPERATIONS. Independent local IBM profiles and redacted status.
namespace DevPrism.Api.Ai;

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TestState = OpenCodeModelProbe.TestState;

/// <summary>Stores only the two portal credential types, without treating either as IBM Cloud IAM.</summary>
internal sealed partial class IbmProfiles
{
    internal const string Ica = "ica";
    internal const string CodingAgents = "coding-agents";
    internal const string OpenCode = "opencode";
    private readonly Dictionary<string, Profile> profiles;

    public IbmProfiles() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) { }

    internal IbmProfiles(string localData)
    {
        profiles = new(StringComparer.Ordinal)
        {
            [Ica] = new(Ica, localData),
            [CodingAgents] = new(CodingAgents, localData),
        };
    }

    /// <summary>Resolves a profile by fixed identifier, never by client-provided file name.</summary>
    internal Profile? Find(string id) => profiles.GetValueOrDefault(id);

    /// <summary>Returns redacted snapshots that are independent of credential validity at IBM.</summary>
    internal Status[] Describe() => profiles.Values.Select(profile => profile.Describe()).ToArray();

    /// <summary>Manages one atomic, current-user DPAPI file with entropy bound to this profile ID.</summary>
    internal sealed class Profile
    {
        private const int MaxFileBytes = 8192;
        private readonly object gate = new();
        private readonly string id;
        private readonly string? path;
        private readonly byte[] entropy;
        private Snapshot snapshot = new(null, false);

        internal Profile(string id, string localData)
        {
            this.id = id;
            entropy = Encoding.UTF8.GetBytes($"DevPrismAi/IBM/{id}/v1");
            if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(localData)) return;
            path = Path.Combine(localData, "DevPrismAi", $"ibm-{id}.dpapi");
            snapshot = Load(path);
        }

        internal bool CanEdit => path is not null;

        /// <summary>Exposes editable metadata, not any part of the stored key.</summary>
        internal Status Describe()
        {
            var current = Volatile.Read(ref snapshot);
            return new(id, current.Value?.Client, current.Value?.ModelId, current.Value?.ApiKey is not null,
                CanEdit, current.Unreadable, TestAvailability(current).ToString());
        }

        /// <summary>Returns one immutable saved OpenCode snapshot for a test; credentials never enter a response DTO.</summary>
        internal TestState PrepareTest(out ProbeCredential? credential)
        {
            var current = Volatile.Read(ref snapshot);
            var status = TestAvailability(current);
            credential = status == TestState.Ready ? new(current.Value!.ModelId!, current.Value.ApiKey!) : null;
            return status;
        }

        /// <summary>Uses the unsaved key for discovery, or reads the saved OpenCode key without changing the profile.</summary>
        internal TestState PrepareCatalog(string? client, string? draftKey, out string? apiKey)
        {
            apiKey = null;
            if (id != CodingAgents || client != OpenCode) return TestState.ContractUnverified;
            var current = Volatile.Read(ref snapshot);
            if (draftKey is not null)
            {
                draftKey = draftKey.Trim();
                if (!ValidKey(draftKey)) return TestState.InvalidKey;
                if (current.Value is { ApiKey: { } previous } && current.Value.Client != OpenCode && previous == draftKey)
                    return TestState.ReplacementRequired;
                apiKey = draftKey;
                return TestState.Ready;
            }
            if (current.Unreadable) return TestState.StorageUnreadable;
            if (current.Value?.Client != OpenCode || current.Value.ApiKey is null) return TestState.KeyRequired;
            apiKey = current.Value.ApiKey;
            return TestState.Ready;
        }

        /// <summary>Only the OpenCode registration has evidence for this bearer-token text contract.</summary>
        private TestState TestAvailability(Snapshot current)
        {
            if (id != CodingAgents) return TestState.ContractUnverified;
            if (current.Unreadable) return TestState.StorageUnreadable;
            if (current.Value?.Client != OpenCode) return TestState.ContractUnverified;
            if (current.Value.ApiKey is null) return TestState.KeyRequired;
            return current.Value.ModelId is null ? TestState.ModelRequired : TestState.Ready;
        }

        /// <summary>Updates metadata and optionally replaces the key. A new client cannot inherit another client's key.</summary>
        internal string? Update(Edit input)
        {
            var model = input.ModelId?.Trim();
            if (model is "") model = null;
            if (id == Ica ? input.Client is not null : !ValidClient(input.Client)) return "ClientRequired";
            if (model is not null && !ValidModel(model)) return "InvalidModel";
            // Clipboard whitespace at the edges is not part of a credential. Never alter interior characters.
            var replacement = input.ApiKey?.Trim();
            if (replacement is not null && !ValidKey(replacement)) return "InvalidKey";

            lock (gate)
            {
                var current = snapshot.Value;
                if (snapshot.Unreadable && replacement is null) return "StorageUnreadable";
                if (current?.ApiKey is { } savedKey && current.Client != input.Client && (replacement is null || replacement == savedKey))
                    return "ReplacementRequired";
                var key = replacement ?? current?.ApiKey;
                if (model is not null && ((key is not null && model.Contains(key, StringComparison.Ordinal))
                    || (current?.ApiKey is { } previous && model.Contains(previous, StringComparison.Ordinal))))
                    return "InvalidModel";
                Save(new(input.Client, model, key));
                return null;
            }
        }

        /// <summary>Removes only the local copy of the key. IBM revocation is a separate portal action.</summary>
        internal void RemoveKey()
        {
            lock (gate)
            {
                if (snapshot.Value is { ApiKey: not null } saved) Save(new(saved.Client, saved.ModelId, null));
                else if (snapshot.Unreadable)
                {
                    File.Delete(path!);
                    Volatile.Write(ref snapshot, new(null, false));
                }
            }
        }

        /// <summary>Persists before publishing a replacement snapshot; never writes plaintext to disk.</summary>
        private void Save(Stored value)
        {
            if (!OperatingSystem.IsWindows() || path is null) throw new InvalidOperationException();
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(value);
            try
            {
                var ciphertext = ProtectedData.Protect(plaintext, entropy, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        file.Write(ciphertext);
                        file.Flush(flushToDisk: true);
                    }
                    File.Move(temporary, path, overwrite: true);
                }
                finally { File.Delete(temporary); }
                Volatile.Write(ref snapshot, new(value, false));
            }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }

        /// <summary>Bounds and validates stored data, distinguishing missing and damaged records.</summary>
        [SupportedOSPlatform("windows")]
        private Snapshot Load(string file)
        {
            try
            {
                using var input = File.OpenRead(file);
                if (input.Length is 0 or > MaxFileBytes) return new(null, true);
                var ciphertext = new byte[(int)input.Length];
                input.ReadExactly(ciphertext);
                var plaintext = ProtectedData.Unprotect(ciphertext, entropy, DataProtectionScope.CurrentUser);
                try
                {
                    if (JsonSerializer.Deserialize<Stored>(plaintext) is not { } value
                        || (id == Ica ? value.Client is not null : !ValidClient(value.Client))
                        || (value.ApiKey is { } key && !ValidKey(key))
                        || (value.ModelId is { } model && (!ValidModel(model)
                            || (value.ApiKey is not null && model.Contains(value.ApiKey, StringComparison.Ordinal)))))
                        return new(null, true);
                    return new(value, false);
                }
                finally { CryptographicOperations.ZeroMemory(plaintext); }
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return new(null, false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
            { return new(null, true); }
        }
    }

    /// <summary>Accepts only distinct client registrations shown by the Coding Agents portal.</summary>
    private static bool ValidClient(string? value) => value is "cline" or "opencode" or "codex" or "ica-edge" or "claude-code";

    /// <summary>Bounds a model label without accepting URLs or embedding transport settings.</summary>
    internal static bool ValidModel(string value) => value.Length <= 160 && !value.StartsWith("sk-", StringComparison.OrdinalIgnoreCase)
        && ModelPattern().IsMatch(value);

    /// <summary>Accepts bounded printable, non-space API key material without assuming a vendor prefix.</summary>
    private static bool ValidKey(string value) => value is { Length: >= 16 and <= 512 } && value.All(ch => ch is >= '!' and <= '~');

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._/@-]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ModelPattern();

    internal sealed record Status(string Id, string? Client, string? ModelId, bool KeyStored, bool CanEdit, bool Unreadable, string TestStatus);
    internal sealed class Edit
    {
        public string? Client { get; init; }
        public string? ModelId { get; init; }
        public string? ApiKey { get; init; }
    }
    internal sealed class ProbeCredential(string modelId, string apiKey)
    {
        internal string ModelId { get; } = modelId;
        internal string ApiKey { get; } = apiKey;
    }
    private sealed class Stored(string? client, string? modelId, string? apiKey)
    {
        public string? Client { get; } = client;
        public string? ModelId { get; } = modelId;
        public string? ApiKey { get; } = apiKey;
    }
    private sealed record Snapshot(Stored? Value, bool Unreadable);
}
