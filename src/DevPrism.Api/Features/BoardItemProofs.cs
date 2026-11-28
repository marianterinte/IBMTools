// Spec: 06_CONNECTORS_AND_SYNC and 12_SECURITY_AND_OPERATIONS. Binds local link requests to a recent server-observed card.
namespace DevPrism.Api.Features;

using System.Security.Cryptography;
using System.Text.Json;
using DevPrism.Api.Mcp;
using Microsoft.AspNetCore.DataProtection;

/// <summary>Issues short-lived proofs for readable board items, with no provider token or project content in logs.</summary>
internal sealed class BoardItemProofs(TimeProvider clock)
{
    private readonly IDataProtector protector = new EphemeralDataProtectionProvider().CreateProtector("DevPrism.BoardCard.v1");

    /// <summary>Provides verified identity and an immutable title snapshot, not write permission or stored status.</summary>
    internal string Issue(Guid projectId, Guid selectionId, Guid version, GitHubProjectsRemote.Card card, DateTimeOffset observedAt) =>
        protector.Protect(JsonSerializer.Serialize(new Claim(projectId, selectionId, version, card.Id, card.Title, card.Url, observedAt)));

    /// <summary>Rejects untrusted, expired, cross-project and previous-process observations.</summary>
    internal Claim? Read(Guid projectId, string? proof)
    {
        if (proof is not { Length: > 0 and <= 8192 }) return null;
        try
        {
            var now = clock.GetUtcNow();
            var claim = JsonSerializer.Deserialize<Claim>(protector.Unprotect(proof));
            return claim?.ProjectId == projectId && claim.ObservedAt >= now.AddMinutes(-15) && claim.ObservedAt <= now ? claim : null;
        }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException) { return null; }
    }

    internal sealed record Claim(Guid ProjectId, Guid SelectionId, Guid Version, string ItemId, string Title, string? SourceUrl, DateTimeOffset ObservedAt);
}
