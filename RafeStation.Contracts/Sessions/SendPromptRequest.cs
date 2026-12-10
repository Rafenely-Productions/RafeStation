namespace RafeStation.Contracts.Sessions;

/// <summary>
/// Request payload to submit a user prompt to an active agent session.
/// </summary>
/// <param name="SessionId">Identifier of the target session.</param>
/// <param name="Prompt">Prompt text to send to the agent.</param>
/// <param name="ContextFiles">Optional list of workspace file paths attached as context.</param>
public sealed record SendPromptRequest(
    string SessionId,
    string Prompt,
    IReadOnlyList<string>? ContextFiles = null);
