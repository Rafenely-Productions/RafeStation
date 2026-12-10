namespace RafeStation.Contracts.Events;

/// <summary>
/// Categorizes streaming events emitted by an AI agent runtime during a session.
/// </summary>
public enum AgentEventKind
{
    /// <summary>
    /// Incremental assistant text output chunk.
    /// </summary>
    TextDelta = 0,

    /// <summary>
    /// Incremental reasoning or thought output chunk.
    /// </summary>
    ThoughtDelta = 1,

    /// <summary>
    /// Notification describing a tool invocation requested or performed by the agent.
    /// </summary>
    ToolCall = 2,

    /// <summary>
    /// Terminal standard output or standard error emitted during tool execution.
    /// </summary>
    TerminalOutput = 3,

    /// <summary>
    /// Notification that user approval is required before executing a sensitive action.
    /// </summary>
    PermissionRequired = 4,

    /// <summary>
    /// Marker indicating the current agent turn has finished.
    /// </summary>
    TurnCompleted = 5,

    /// <summary>
    /// Error event emitted by the runtime or underlying agent process.
    /// </summary>
    Error = 6
}
