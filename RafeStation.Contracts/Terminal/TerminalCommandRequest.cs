namespace RafeStation.Contracts.Terminal;

/// <summary>
/// Request payload to execute a shell command on a managed node.
/// </summary>
/// <param name="NodeId">Identifier of the target node.</param>
/// <param name="Command">Shell command text to execute.</param>
/// <param name="WorkingDirectory">Optional working directory on the target node.</param>
/// <param name="TimeoutSeconds">Maximum execution time in seconds before cancellation.</param>
public sealed record TerminalCommandRequest(
    string NodeId,
    string Command,
    string? WorkingDirectory = null,
    int TimeoutSeconds = 60);
