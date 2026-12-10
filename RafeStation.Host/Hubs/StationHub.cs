using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Nodes;
using RafeStation.Contracts.RafenIA;
using RafeStation.Contracts.Sessions;
using RafeStation.Contracts.Terminal;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Services;

namespace RafeStation.Host.Hubs;

/// <summary>
/// Real-time ASP.NET Core SignalR hub exposing node discovery, agent session orchestration,
/// streaming remote terminal execution, and streaming RafenIA queries at <c>/hubs/station</c>.
/// </summary>
public sealed class StationHub : Hub
{
    private readonly INodeRegistry _nodeRegistry;
    private readonly SessionOrchestrator _sessionOrchestrator;
    private readonly ITerminalRunner _terminalRunner;
    private readonly IRafenIAService _rafenIAService;

    /// <summary>
    /// Initializes a new instance of the <see cref="StationHub"/> class.
    /// </summary>
    /// <param name="nodeRegistry">Registry of managed RafeStation nodes.</param>
    /// <param name="sessionOrchestrator">Core orchestrator managing agent sessions and permissions.</param>
    /// <param name="terminalRunner">Runner for streaming remote terminal commands.</param>
    /// <param name="rafenIAService">Streaming assistant service for RafenIA queries.</param>
    public StationHub(
        INodeRegistry nodeRegistry,
        SessionOrchestrator sessionOrchestrator,
        ITerminalRunner terminalRunner,
        IRafenIAService rafenIAService)
    {
        ArgumentNullException.ThrowIfNull(nodeRegistry);
        ArgumentNullException.ThrowIfNull(sessionOrchestrator);
        ArgumentNullException.ThrowIfNull(terminalRunner);
        ArgumentNullException.ThrowIfNull(rafenIAService);

        _nodeRegistry = nodeRegistry;
        _sessionOrchestrator = sessionOrchestrator;
        _terminalRunner = terminalRunner;
        _rafenIAService = rafenIAService;
    }

    /// <summary>
    /// Lists all registered RafeStation nodes.
    /// </summary>
    /// <returns>A read-only collection of registered nodes.</returns>
    public Task<IReadOnlyList<NodeInfoDto>> GetNodes() =>
        _nodeRegistry.ListNodesAsync(cancellationToken: Context.ConnectionAborted);

    /// <summary>
    /// Lists all tracked AI agent sessions.
    /// </summary>
    /// <returns>A read-only collection of agent sessions.</returns>
    public Task<IReadOnlyList<AgentSessionDto>> GetSessions() =>
        _sessionOrchestrator.ListSessionsAsync(Context.ConnectionAborted);

    /// <summary>
    /// Creates and starts a new AI agent session.
    /// </summary>
    /// <param name="request">Session creation parameters.</param>
    /// <returns>The created <see cref="AgentSessionDto"/> snapshot.</returns>
    /// <exception cref="HubException">Thrown when session creation fails validation or runtime startup.</exception>
    public async Task<AgentSessionDto> CreateSession(CreateSessionRequest request)
    {
        var result = await _sessionOrchestrator.CreateSessionAsync(request, Context.ConnectionAborted);
        if (result.IsFailure)
        {
            throw new HubException(result.Error);
        }

        return result.Value;
    }

    /// <summary>
    /// Submits a user prompt to an active idle agent session.
    /// </summary>
    /// <param name="request">Prompt payload and target session identifier.</param>
    /// <exception cref="HubException">Thrown when prompt dispatch fails.</exception>
    public async Task SendPrompt(SendPromptRequest request)
    {
        var result = await _sessionOrchestrator.SendPromptAsync(request, Context.ConnectionAborted);
        if (result.IsFailure)
        {
            throw new HubException(result.Error);
        }
    }

    /// <summary>
    /// Resolves a pending permission request for an agent session.
    /// </summary>
    /// <param name="decision">Approval or denial decision.</param>
    /// <exception cref="HubException">Thrown when the permission cannot be resolved.</exception>
    public async Task ResolvePermission(PermissionDecisionRequest decision)
    {
        var result = await _sessionOrchestrator.ResolvePermissionAsync(decision, Context.ConnectionAborted);
        if (result.IsFailure)
        {
            throw new HubException(result.Error);
        }
    }

    /// <summary>
    /// Cancels the currently active turn in the specified agent session.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to cancel.</param>
    /// <exception cref="HubException">Thrown when cancellation fails.</exception>
    public async Task CancelTurn(string sessionId)
    {
        var result = await _sessionOrchestrator.CancelTurnAsync(sessionId, Context.ConnectionAborted);
        if (result.IsFailure)
        {
            throw new HubException(result.Error);
        }
    }

    /// <summary>
    /// Streams ordered runtime events produced by a tracked agent session.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to observe.</param>
    /// <param name="cancellationToken">Token triggered when the client cancels or disconnects the stream.</param>
    /// <returns>An asynchronous stream of <see cref="AgentEventDto"/> items.</returns>
    /// <exception cref="HubException">Thrown when the session cannot be found or observed.</exception>
    public async IAsyncEnumerable<AgentEventDto> StreamSessionEvents(
        string sessionId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var streamResult = await _sessionOrchestrator.ReadEventsAsync(sessionId, cancellationToken);
        if (streamResult.IsFailure)
        {
            throw new HubException(streamResult.Error);
        }

        await foreach (var agentEvent in streamResult.Value.WithCancellation(cancellationToken))
        {
            yield return agentEvent;
        }
    }

    /// <summary>
    /// Executes a shell command on the host and streams standard output, standard error, and exit status.
    /// </summary>
    /// <param name="request">Terminal command specification.</param>
    /// <param name="cancellationToken">Token triggered when the client cancels or disconnects the stream.</param>
    /// <returns>An asynchronous stream of <see cref="TerminalOutputChunk"/> items.</returns>
    public IAsyncEnumerable<TerminalOutputChunk> ExecuteTerminalCommand(
        TerminalCommandRequest request,
        CancellationToken cancellationToken) =>
        _terminalRunner.ExecuteAsync(request, cancellationToken);

    /// <summary>
    /// Cancels an in-flight terminal execution by its execution identifier.
    /// </summary>
    /// <param name="executionId">Unique identifier of the running execution.</param>
    /// <exception cref="HubException">Thrown when the execution is not found or cannot be cancelled.</exception>
    public async Task CancelTerminalCommand(string executionId)
    {
        var result = await _terminalRunner.CancelAsync(executionId, Context.ConnectionAborted);
        if (result.IsFailure)
        {
            throw new HubException(result.Error);
        }
    }

    /// <summary>
    /// Streams response chunks from the RafenIA assistant for the given query.
    /// </summary>
    /// <param name="request">Query prompt, optional preferred engine, and context flags.</param>
    /// <param name="cancellationToken">Token triggered when the client cancels or disconnects the stream.</param>
    /// <returns>An asynchronous stream of <see cref="RafenIAMessageDto"/> items.</returns>
    public IAsyncEnumerable<RafenIAMessageDto> QueryRafenIA(
        RafenIAQueryRequest request,
        CancellationToken cancellationToken) =>
        _rafenIAService.QueryStreamAsync(request, cancellationToken);

    /// <summary>
    /// Retrieves the list of inference engines currently available for RafenIA queries.
    /// </summary>
    /// <returns>A read-only list of available engine identifiers.</returns>
    public Task<IReadOnlyList<string>> GetRafenIAEngines() =>
        _rafenIAService.GetAvailableEnginesAsync(Context.ConnectionAborted);
}
