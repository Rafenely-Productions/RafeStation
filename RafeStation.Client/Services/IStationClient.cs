using RafeStation.Contracts.Events;
using RafeStation.Contracts.Nodes;
using RafeStation.Contracts.RafenIA;
using RafeStation.Contracts.Sessions;
using RafeStation.Contracts.Terminal;
using RafeStation.Core.Common;

namespace RafeStation.Client.Services;

/// <summary>
/// Client abstraction for communicating with the RafeStation Host <c>/hubs/station</c> SignalR hub
/// and probing its <c>/health</c> HTTP endpoint.
/// </summary>
public interface IStationClient : IAsyncDisposable
{
    /// <summary>
    /// Gets the current SignalR connection state.
    /// </summary>
    StationConnectionState State { get; }

    /// <summary>
    /// Gets the currently configured host base URL, if present.
    /// </summary>
    string? HostUrl { get; }

    /// <summary>
    /// Gets the most recent connection or transport error message, if any.
    /// </summary>
    string? LastError { get; }

    /// <summary>
    /// Occurs whenever <see cref="State"/> transitions to a new value.
    /// </summary>
    event Action<StationConnectionState>? ConnectionStateChanged;

    /// <summary>
    /// Connects or reconnects to the currently configured RafeStation Host hub.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the connection attempt.</param>
    Task ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Disconnects the active SignalR hub connection, if any.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the disconnect operation.</param>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Probes the <c>/health</c> endpoint of the specified or configured host URL.
    /// </summary>
    /// <param name="hostUrl">Optional host URL override to probe before saving settings.</param>
    /// <param name="cancellationToken">Token used to cancel the HTTP probe.</param>
    /// <returns>A <see cref="Result{T}"/> containing the parsed <see cref="StationHealthStatus"/> on success.</returns>
    Task<Result<StationHealthStatus>> CheckHealthAsync(
        string? hostUrl = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all managed nodes registered on the host.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the hub call.</param>
    /// <returns>A read-only list of managed nodes.</returns>
    Task<IReadOnlyList<NodeInfoDto>> GetNodesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all tracked AI agent sessions on the host.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the hub call.</param>
    /// <returns>A read-only list of tracked sessions.</returns>
    Task<IReadOnlyList<AgentSessionDto>> GetSessionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates and starts a new AI agent session on the host.
    /// </summary>
    /// <param name="request">Session creation parameters.</param>
    /// <param name="cancellationToken">Token used to cancel the hub call.</param>
    /// <returns>The created <see cref="AgentSessionDto"/> snapshot.</returns>
    Task<AgentSessionDto> CreateSessionAsync(
        CreateSessionRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Submits a user prompt to an active agent session.
    /// </summary>
    /// <param name="request">Prompt payload and target session identifier.</param>
    /// <param name="cancellationToken">Token used to cancel the hub call.</param>
    Task SendPromptAsync(
        SendPromptRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves a pending permission request for an agent session.
    /// </summary>
    /// <param name="decision">Approval or denial decision payload.</param>
    /// <param name="cancellationToken">Token used to cancel the hub call.</param>
    Task ResolvePermissionAsync(
        PermissionDecisionRequest decision,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels the currently active turn in the specified agent session.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to cancel.</param>
    /// <param name="cancellationToken">Token used to cancel the hub call.</param>
    Task CancelTurnAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams ordered runtime events produced by a tracked agent session.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to observe.</param>
    /// <param name="cancellationToken">Token used to cancel the stream.</param>
    /// <returns>An asynchronous stream of <see cref="AgentEventDto"/> items.</returns>
    IAsyncEnumerable<AgentEventDto> StreamSessionEventsAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a remote terminal command and streams incremental stdout, stderr, and exit code chunks.
    /// </summary>
    /// <param name="request">Terminal command specification.</param>
    /// <param name="cancellationToken">Token used to cancel command streaming.</param>
    /// <returns>An asynchronous stream of <see cref="TerminalOutputChunk"/> items.</returns>
    IAsyncEnumerable<TerminalOutputChunk> ExecuteTerminalCommandAsync(
        TerminalCommandRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Requests server-side cancellation of an in-flight terminal execution.
    /// </summary>
    /// <param name="executionId">Unique identifier of the running command execution.</param>
    /// <param name="cancellationToken">Token used to cancel the hub call.</param>
    Task CancelTerminalCommandAsync(
        string executionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams assistant response chunks from RafenIA for the specified query.
    /// </summary>
    /// <param name="request">Query prompt, optional preferred engine, and context flags.</param>
    /// <param name="cancellationToken">Token used to cancel streaming.</param>
    /// <returns>An asynchronous stream of <see cref="RafenIAMessageDto"/> items.</returns>
    IAsyncEnumerable<RafenIAMessageDto> QueryRafenIAAsync(
        RafenIAQueryRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the list of inference engines currently available in RafenIA.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the hub call.</param>
    /// <returns>A read-only list of available engine identifiers.</returns>
    Task<IReadOnlyList<string>> GetRafenIAEnginesAsync(CancellationToken cancellationToken = default);
}
