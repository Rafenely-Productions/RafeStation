namespace RafeStation.Contracts.RafenIA;

/// <summary>
/// Represents a message or streaming delta produced during a RafenIA assistant conversation.
/// </summary>
/// <param name="Role">Participant role (for example, <c>user</c>, <c>assistant</c>, or <c>system</c>).</param>
/// <param name="Content">Message text or incremental response chunk.</param>
/// <param name="EngineUsed">Identifier of the AI inference engine selected to fulfill the query.</param>
/// <param name="TimestampUtc">UTC timestamp when the message was produced.</param>
public sealed record RafenIAMessageDto(
    string Role,
    string Content,
    string EngineUsed,
    DateTimeOffset TimestampUtc);
