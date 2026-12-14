// Spec: 05_DATA_MODEL and 09_CHAT_AND_ACTIONS. Local chat history, independent of model providers.
namespace DevPrism.Infrastructure.Persistence;

/// <summary>A durable conversation in one project. Activity and turn count change only after a turn is recorded.</summary>
public sealed class ProjectChatSessionRecord
{
    /// <summary>Null identifies a legacy transcript; only a project manager may access it.</summary>
    public Guid? WorkspaceUserId { get; init; }
    public Guid Id { get; init; }
    public Guid ProjectId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int TurnCount { get; set; }
}

/// <summary>One immutable user message and its bounded local reply, keyed for safe retries.</summary>
public sealed class ProjectChatTurnRecord
{
    public Guid ProjectId { get; init; }
    public Guid SessionId { get; init; }
    public Guid Id { get; init; }
    public int Position { get; init; }
    public required string Intent { get; init; }
    public required string Text { get; init; }
    public required string ReplyJson { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}
