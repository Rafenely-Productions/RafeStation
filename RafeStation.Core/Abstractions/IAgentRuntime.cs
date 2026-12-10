using RafeStation.Contracts.Events;
using RafeStation.Contracts.Sessions;
using RafeStation.Core.Common;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Provider-agnostic contract for managing the lifecycle and event stream of an AI agent CLI runtime.
/// </summary>
public interface IAgentRuntime
{
    /// <summary>
    /// Gets the agent provider handled by this runtime implementation.
    /// </summary>
    AgentProvider Provider { get; }

    /// <summary>
    /// Starts a new agent session according to the specified request.
    /// </summary>
    /// <param name="request">Parameters describing the target node, workspace, and provider options.</param>
    /// <param name="cancellationToken">Token used to cancel the start operation.</param>
    /// <returns>A result containing the newly created session snapshot on success.</returns>
    Task<Result<AgentSessionDto>> StartSessionAsync(
        CreateSessionRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resumes an existing agent session by its identifier.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to resume.</param>
    /// <param name="cancellationToken">Token used to cancel the resume operation.</param>
    /// <returns>A result containing the resumed session snapshot on success.</returns>
    Task<Result<AgentSessionDto>> ResumeSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Submits a user prompt to an active session.
    /// </summary>
    /// <param name="request">Prompt payload and target session identifier.</param>
    /// <param name="cancellationToken">Token used to cancel prompt submission.</param>
    /// <returns>A result indicating whether the prompt was accepted by the runtime.</returns>
    Task<Result> SendPromptAsync(
        SendPromptRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delivers an approval or denial decision for a pending tool permission request.
    /// </summary>
    /// <param name="decision">Permission resolution decision.</param>
    /// <param name="cancellationToken">Token used to cancel the resolution operation.</param>
    /// <returns>A result indicating whether the runtime processed the decision.</returns>
    Task<Result> ResolvePermissionAsync(
        PermissionDecisionRequest decision,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels the currently executing turn for the specified session.
    /// </summary>
    /// <param name="sessionId">Identifier of the session whose active turn should be cancelled.</param>
    /// <param name="cancellationToken">Token used to cancel the cancellation request itself.</param>
    /// <returns>A result indicating whether the active turn was cancelled.</returns>
    Task<Result> CancelTurnAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams ordered runtime events produced by the specified session.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to observe.</param>
    /// <param name="cancellationToken">Token used to stop streaming events.</param>
    /// <returns>An asynchronous sequence of <see cref="AgentEventDto"/> items.</returns>
    IAsyncEnumerable<AgentEventDto> ReadEventsAsync(
        string sessionId,
        CancellationToken cancellationToken = default);
}
