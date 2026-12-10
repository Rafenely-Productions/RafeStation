namespace RafeStation.Contracts.Sessions;

/// <summary>
/// Represents the lifecycle execution state of an AI agent session.
/// </summary>
public enum AgentSessionState
{
    /// <summary>
    /// Session is active and ready to receive a new prompt.
    /// </summary>
    Idle = 0,

    /// <summary>
    /// Session is actively processing a prompt or executing tools.
    /// </summary>
    Running = 1,

    /// <summary>
    /// Session is paused awaiting a user decision on a pending permission request.
    /// </summary>
    WaitingPermission = 2,

    /// <summary>
    /// Session has terminated normally and no longer accepts turns.
    /// </summary>
    Completed = 3,

    /// <summary>
    /// Session encountered an unrecoverable error.
    /// </summary>
    Faulted = 4
}
