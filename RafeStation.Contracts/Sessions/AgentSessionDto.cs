namespace RafeStation.Contracts.Sessions;

/// <summary>
/// Snapshot of an AI agent session managed by RafeStation.
/// </summary>
/// <param name="SessionId">Unique identifier of the session.</param>
/// <param name="NodeId">Identifier of the node hosting the session.</param>
/// <param name="Provider">Agent runtime provider executing the session.</param>
/// <param name="WorkingDirectory">Workspace directory path on the hosting node.</param>
/// <param name="State">Current execution state of the session.</param>
/// <param name="CreatedAtUtc">UTC timestamp when the session was created.</param>
/// <param name="UpdatedAtUtc">UTC timestamp of the most recent state transition.</param>
/// <param name="Title">Optional human-readable title for the session.</param>
/// <param name="ExternalSessionId">Optional underlying session identifier reported by the agent CLI.</param>
/// <param name="LastError">Optional error summary when the session is faulted.</param>
public sealed record AgentSessionDto(
    string SessionId,
    string NodeId,
    AgentProvider Provider,
    string WorkingDirectory,
    AgentSessionState State,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? Title = null,
    string? ExternalSessionId = null,
    string? LastError = null);
