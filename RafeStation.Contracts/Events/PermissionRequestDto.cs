namespace RafeStation.Contracts.Events;

/// <summary>
/// Represents a pending tool execution permission request raised by an agent session.
/// </summary>
/// <param name="RequestId">Unique identifier of the permission request.</param>
/// <param name="SessionId">Identifier of the session awaiting approval.</param>
/// <param name="ToolName">Name of the tool requesting elevated execution.</param>
/// <param name="Description">Human-readable explanation of the requested action.</param>
/// <param name="CommandOrPath">Command line or filesystem path targeted by the tool.</param>
/// <param name="RequestedAtUtc">UTC timestamp when permission was requested.</param>
public sealed record PermissionRequestDto(
    string RequestId,
    string SessionId,
    string ToolName,
    string Description,
    string CommandOrPath,
    DateTimeOffset RequestedAtUtc);
