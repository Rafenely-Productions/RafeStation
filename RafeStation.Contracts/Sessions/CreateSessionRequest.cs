namespace RafeStation.Contracts.Sessions;

/// <summary>
/// Request payload to start a new AI agent session on a target node.
/// </summary>
/// <param name="NodeId">Identifier of the node that will host the session.</param>
/// <param name="Provider">Agent runtime provider to launch.</param>
/// <param name="WorkingDirectory">Workspace directory path on the target node.</param>
/// <param name="Title">Optional human-readable title for the session.</param>
/// <param name="InitialPrompt">Optional prompt to execute immediately upon session creation.</param>
/// <param name="CustomCommand">Optional executable or command string when using <see cref="AgentProvider.CustomCli"/>.</param>
public sealed record CreateSessionRequest(
    string NodeId,
    AgentProvider Provider,
    string WorkingDirectory,
    string? Title = null,
    string? InitialPrompt = null,
    string? CustomCommand = null);
