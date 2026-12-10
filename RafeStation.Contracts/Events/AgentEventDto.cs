namespace RafeStation.Contracts.Events;

/// <summary>
/// Represents an ordered streaming event produced by an agent session.
/// </summary>
/// <param name="SessionId">Identifier of the session that produced the event.</param>
/// <param name="Sequence">Monotonically increasing sequence number within the session.</param>
/// <param name="Kind">Classification of the event payload.</param>
/// <param name="Content">Event text or structured payload content.</param>
/// <param name="TimestampUtc">UTC timestamp when the event was generated.</param>
public sealed record AgentEventDto(
    string SessionId,
    long Sequence,
    AgentEventKind Kind,
    string Content,
    DateTimeOffset TimestampUtc);
