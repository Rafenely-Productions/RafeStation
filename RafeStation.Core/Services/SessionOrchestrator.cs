using RafeStation.Contracts.Events;
using RafeStation.Contracts.Sessions;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;

namespace RafeStation.Core.Services;

/// <summary>
/// Coordinates agent session creation, prompt submission, permission state validation,
/// and turn cancellation across provider-specific <see cref="IAgentRuntime"/> implementations.
/// </summary>
public sealed class SessionOrchestrator
{
    private readonly IReadOnlyDictionary<AgentProvider, IAgentRuntime> _runtimes;
    private readonly ISessionStore _sessionStore;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SessionOrchestrator"/> class.
    /// </summary>
    /// <param name="runtimes">Registered agent runtimes keyed by <see cref="IAgentRuntime.Provider"/>.</param>
    /// <param name="sessionStore">Store used to persist session state and pending permission requests.</param>
    /// <param name="timeProvider">Optional clock abstraction used for UTC state timestamps.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="runtimes"/> or <paramref name="sessionStore"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when duplicate runtimes are registered for the same <see cref="AgentProvider"/>.</exception>
    public SessionOrchestrator(
        IEnumerable<IAgentRuntime> runtimes,
        ISessionStore sessionStore,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(runtimes);
        ArgumentNullException.ThrowIfNull(sessionStore);

        var runtimeMap = new Dictionary<AgentProvider, IAgentRuntime>();
        foreach (var runtime in runtimes)
        {
            if (runtime is null)
            {
                throw new ArgumentException("Agent runtimes collection cannot contain null entries.", nameof(runtimes));
            }

            if (!runtimeMap.TryAdd(runtime.Provider, runtime))
            {
                throw new ArgumentException(
                    $"Duplicate agent runtime registered for provider '{runtime.Provider}'.",
                    nameof(runtimes));
            }
        }

        _runtimes = runtimeMap;
        _sessionStore = sessionStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Creates and persists a new agent session using the runtime registered for the requested provider.
    /// </summary>
    /// <param name="request">Session creation parameters.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result containing the created <see cref="AgentSessionDto"/> on success.</returns>
    public async Task<Result<AgentSessionDto>> CreateSessionAsync(
        CreateSessionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.NodeId))
        {
            return Result<AgentSessionDto>.Failure("NodeId is required to create a session.");
        }

        if (string.IsNullOrWhiteSpace(request.WorkingDirectory))
        {
            return Result<AgentSessionDto>.Failure("WorkingDirectory is required to create a session.");
        }

        if (!_runtimes.TryGetValue(request.Provider, out var runtime))
        {
            return Result<AgentSessionDto>.Failure(
                $"No agent runtime is registered for provider '{request.Provider}'.");
        }

        var startResult = await runtime.StartSessionAsync(request, cancellationToken);
        if (startResult.IsFailure)
        {
            return Result<AgentSessionDto>.Failure(startResult.Error);
        }

        await _sessionStore.SaveSessionAsync(startResult.Value, cancellationToken);
        return Result<AgentSessionDto>.Success(startResult.Value);
    }

    /// <summary>
    /// Resumes a tracked session through its corresponding agent runtime.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to resume.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result containing the resumed <see cref="AgentSessionDto"/> on success.</returns>
    public async Task<Result<AgentSessionDto>> ResumeSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result<AgentSessionDto>.Failure("SessionId is required.");
        }

        var existingSession = await _sessionStore.GetSessionAsync(sessionId, cancellationToken);
        if (existingSession is null)
        {
            return Result<AgentSessionDto>.Failure($"Session '{sessionId}' was not found.");
        }

        if (!_runtimes.TryGetValue(existingSession.Provider, out var runtime))
        {
            return Result<AgentSessionDto>.Failure(
                $"No agent runtime is registered for provider '{existingSession.Provider}'.");
        }

        var resumeResult = await runtime.ResumeSessionAsync(sessionId, cancellationToken);
        if (resumeResult.IsFailure)
        {
            return Result<AgentSessionDto>.Failure(resumeResult.Error);
        }

        await _sessionStore.SaveSessionAsync(resumeResult.Value, cancellationToken);
        return Result<AgentSessionDto>.Success(resumeResult.Value);
    }

    /// <summary>
    /// Retrieves a tracked session by identifier.
    /// </summary>
    /// <param name="sessionId">Identifier of the session.</param>
    /// <param name="cancellationToken">Token used to cancel the lookup.</param>
    /// <returns>A result containing the session snapshot, or a failure if not found.</returns>
    public async Task<Result<AgentSessionDto>> GetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result<AgentSessionDto>.Failure("SessionId is required.");
        }

        var session = await _sessionStore.GetSessionAsync(sessionId, cancellationToken);
        return session is null
            ? Result<AgentSessionDto>.Failure($"Session '{sessionId}' was not found.")
            : Result<AgentSessionDto>.Success(session);
    }

    /// <summary>
    /// Lists all tracked agent sessions.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the query.</param>
    /// <returns>A read-only list of tracked sessions.</returns>
    public Task<IReadOnlyList<AgentSessionDto>> ListSessionsAsync(
        CancellationToken cancellationToken = default) =>
        _sessionStore.ListSessionsAsync(cancellationToken);

    /// <summary>
    /// Validates session state and dispatches a prompt to the appropriate agent runtime.
    /// </summary>
    /// <param name="request">Prompt submission request.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result indicating whether the prompt was submitted.</returns>
    public async Task<Result> SendPromptAsync(
        SendPromptRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.SessionId))
        {
            return Result.Failure("SessionId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return Result.Failure("Prompt cannot be empty.");
        }

        var session = await _sessionStore.GetSessionAsync(request.SessionId, cancellationToken);
        if (session is null)
        {
            return Result.Failure($"Session '{request.SessionId}' was not found.");
        }

        if (session.State != AgentSessionState.Idle)
        {
            return Result.Failure(
                $"Session '{session.SessionId}' cannot accept a prompt while in state '{session.State}'.");
        }

        if (!_runtimes.TryGetValue(session.Provider, out var runtime))
        {
            return Result.Failure(
                $"No agent runtime is registered for provider '{session.Provider}'.");
        }

        var sendResult = await runtime.SendPromptAsync(request, cancellationToken);
        if (sendResult.IsFailure)
        {
            return Result.Failure(sendResult.Error);
        }

        var updatedSession = session with
        {
            State = AgentSessionState.Running,
            UpdatedAtUtc = _timeProvider.GetUtcNow()
        };

        await _sessionStore.SaveSessionAsync(updatedSession, cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Records an incoming permission request for a session and transitions its state to
    /// <see cref="AgentSessionState.WaitingPermission"/>.
    /// </summary>
    /// <param name="permissionRequest">Pending permission request raised by an agent runtime.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result indicating whether the permission request was registered.</returns>
    public async Task<Result> RegisterPermissionRequestAsync(
        PermissionRequestDto permissionRequest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissionRequest);

        if (string.IsNullOrWhiteSpace(permissionRequest.SessionId))
        {
            return Result.Failure("SessionId is required.");
        }

        if (string.IsNullOrWhiteSpace(permissionRequest.RequestId))
        {
            return Result.Failure("RequestId is required.");
        }

        if (string.IsNullOrWhiteSpace(permissionRequest.ToolName))
        {
            return Result.Failure("ToolName is required.");
        }

        var session = await _sessionStore.GetSessionAsync(permissionRequest.SessionId, cancellationToken);
        if (session is null)
        {
            return Result.Failure($"Session '{permissionRequest.SessionId}' was not found.");
        }

        if (session.State is AgentSessionState.Completed or AgentSessionState.Faulted)
        {
            return Result.Failure(
                $"Cannot register a permission request for session '{session.SessionId}' in state '{session.State}'.");
        }

        await _sessionStore.AddPendingPermissionAsync(permissionRequest, cancellationToken);

        var updatedSession = session with
        {
            State = AgentSessionState.WaitingPermission,
            UpdatedAtUtc = _timeProvider.GetUtcNow()
        };

        await _sessionStore.SaveSessionAsync(updatedSession, cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Validates that the session is awaiting a matching pending permission request before forwarding
    /// the approval or denial decision to the runtime and updating session state.
    /// </summary>
    /// <param name="decision">User decision approving or denying the pending permission request.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result indicating whether the decision was validated and applied.</returns>
    public async Task<Result> ResolvePermissionAsync(
        PermissionDecisionRequest decision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (string.IsNullOrWhiteSpace(decision.SessionId))
        {
            return Result.Failure("SessionId is required.");
        }

        if (string.IsNullOrWhiteSpace(decision.RequestId))
        {
            return Result.Failure("RequestId is required.");
        }

        var session = await _sessionStore.GetSessionAsync(decision.SessionId, cancellationToken);
        if (session is null)
        {
            return Result.Failure($"Session '{decision.SessionId}' was not found.");
        }

        if (session.State != AgentSessionState.WaitingPermission)
        {
            return Result.Failure(
                $"Session '{session.SessionId}' is not waiting for permission (current state: '{session.State}').");
        }

        var pendingPermission = await _sessionStore.GetPendingPermissionAsync(
            decision.SessionId,
            decision.RequestId,
            cancellationToken);

        if (pendingPermission is null)
        {
            return Result.Failure(
                $"No pending permission request '{decision.RequestId}' was found for session '{decision.SessionId}'.");
        }

        if (!_runtimes.TryGetValue(session.Provider, out var runtime))
        {
            return Result.Failure(
                $"No agent runtime is registered for provider '{session.Provider}'.");
        }

        var resolveResult = await runtime.ResolvePermissionAsync(decision, cancellationToken);
        if (resolveResult.IsFailure)
        {
            return Result.Failure(resolveResult.Error);
        }

        await _sessionStore.RemovePendingPermissionAsync(
            decision.SessionId,
            decision.RequestId,
            cancellationToken);

        var remainingPermissions = await _sessionStore.GetPendingPermissionsAsync(
            decision.SessionId,
            cancellationToken);

        var nextState = remainingPermissions is { Count: > 0 }
            ? AgentSessionState.WaitingPermission
            : decision.Approved
                ? AgentSessionState.Running
                : AgentSessionState.Idle;

        var updatedSession = session with
        {
            State = nextState,
            UpdatedAtUtc = _timeProvider.GetUtcNow()
        };

        await _sessionStore.SaveSessionAsync(updatedSession, cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Cancels an active turn in the specified session, clears pending permissions, and transitions the session back to
    /// <see cref="AgentSessionState.Idle"/>.
    /// </summary>
    /// <param name="sessionId">Identifier of the session whose active turn should be cancelled.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result indicating whether the turn was cancelled.</returns>
    public async Task<Result> CancelTurnAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure("SessionId is required.");
        }

        var session = await _sessionStore.GetSessionAsync(sessionId, cancellationToken);
        if (session is null)
        {
            return Result.Failure($"Session '{sessionId}' was not found.");
        }

        if (session.State is not (AgentSessionState.Running or AgentSessionState.WaitingPermission))
        {
            return Result.Failure(
                $"Session '{session.SessionId}' does not have an active turn to cancel (current state: '{session.State}').");
        }

        if (!_runtimes.TryGetValue(session.Provider, out var runtime))
        {
            return Result.Failure(
                $"No agent runtime is registered for provider '{session.Provider}'.");
        }

        var cancelResult = await runtime.CancelTurnAsync(sessionId, cancellationToken);
        if (cancelResult.IsFailure)
        {
            return Result.Failure(cancelResult.Error);
        }

        var pendingPermissions = await _sessionStore.GetPendingPermissionsAsync(sessionId, cancellationToken);
        if (pendingPermissions is { Count: > 0 })
        {
            foreach (var pending in pendingPermissions)
            {
                await _sessionStore.RemovePendingPermissionAsync(sessionId, pending.RequestId, cancellationToken);
            }
        }

        var updatedSession = session with
        {
            State = AgentSessionState.Idle,
            UpdatedAtUtc = _timeProvider.GetUtcNow()
        };

        await _sessionStore.SaveSessionAsync(updatedSession, cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Resolves the runtime event stream for a tracked session.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to observe.</param>
    /// <param name="cancellationToken">Token used to cancel session lookup and event streaming.</param>
    /// <returns>A result containing the runtime's event stream on success.</returns>
    public async Task<Result<IAsyncEnumerable<AgentEventDto>>> ReadEventsAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result<IAsyncEnumerable<AgentEventDto>>.Failure("SessionId is required.");
        }

        var session = await _sessionStore.GetSessionAsync(sessionId, cancellationToken);
        if (session is null)
        {
            return Result<IAsyncEnumerable<AgentEventDto>>.Failure($"Session '{sessionId}' was not found.");
        }

        if (!_runtimes.TryGetValue(session.Provider, out var runtime))
        {
            return Result<IAsyncEnumerable<AgentEventDto>>.Failure(
                $"No agent runtime is registered for provider '{session.Provider}'.");
        }

        return Result<IAsyncEnumerable<AgentEventDto>>.Success(
            runtime.ReadEventsAsync(sessionId, cancellationToken));
    }
}
