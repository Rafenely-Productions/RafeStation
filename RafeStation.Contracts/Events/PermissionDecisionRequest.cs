namespace RafeStation.Contracts.Events;

/// <summary>
/// Represents a user decision approving or denying a pending permission request.
/// </summary>
/// <param name="SessionId">Identifier of the session with the pending request.</param>
/// <param name="RequestId">Identifier of the permission request being resolved.</param>
/// <param name="Approved"><see langword="true"/> to allow execution; <see langword="false"/> to deny.</param>
/// <param name="RememberForSession"><see langword="true"/> to remember this decision for the remainder of the session.</param>
public sealed record PermissionDecisionRequest(
    string SessionId,
    string RequestId,
    bool Approved,
    bool RememberForSession = false);
