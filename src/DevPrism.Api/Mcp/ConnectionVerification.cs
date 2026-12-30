// Documentation V2.0/03-conectivitate.md. Shared read-only verification timing.
namespace DevPrism.Api.Mcp;

/// <summary>Schedules read-only checks of saved credentials; a stored credential is not fresh evidence.</summary>
internal static class ConnectionVerification
{
    private static readonly TimeSpan HealthyInterval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan FreshnessLimit = TimeSpan.FromMinutes(2.5);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RateLimitInterval = TimeSpan.FromMinutes(3);

    /// <summary>Backs off after provider errors and waits for operator action after a rejected credential.</summary>
    internal static bool IsDue(string state, DateTimeOffset? checkedAt, DateTimeOffset now) => state switch
    {
        "SignInRequired" or "TokenRejected" => false,
        _ when checkedAt is null => true,
        "Connected" => now - checkedAt >= HealthyInterval,
        "RateLimited" => now - checkedAt >= RateLimitInterval,
        "AccessDenied" or "NotAccessible" or "McpAccessDenied" or "UnsupportedTools" or "ToolUnavailable"
            => now - checkedAt >= RateLimitInterval,
        _ => now - checkedAt >= RetryInterval,
    };

    /// <summary>Prevents an earlier success from being reported as current after the verification window.</summary>
    internal static string VisibleState(string state, DateTimeOffset? checkedAt, DateTimeOffset now) =>
        state == "Connected" && (checkedAt is null || now - checkedAt >= FreshnessLimit) ? "VerificationStale" : state;
}
