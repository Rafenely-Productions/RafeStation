using System.Collections.Concurrent;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Sessions;
using RafeStation.Core.Abstractions;

namespace RafeStation.Host.Services;

/// <summary>
/// Represents an immutable entry in the state transition history of a tracked session.
/// </summary>
/// <param name="State">Session execution state recorded at the transition point.</param>
/// <param name="TimestampUtc">UTC timestamp when the state was recorded.</param>
/// <param name="LastError">Optional error summary associated with the state snapshot.</param>
public sealed record SessionStateHistoryEntry(
    AgentSessionState State,
    DateTimeOffset TimestampUtc,
    string? LastError = null);

/// <summary>
/// Thread-safe in-memory implementation of <see cref="ISessionStore"/> for tracking active sessions,
/// session state history, and pending tool permission requests.
/// </summary>
public sealed class InMemorySessionStore : ISessionStore
{
    private readonly ConcurrentDictionary<string, AgentSessionDto> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, PermissionRequestDto>> _pendingPermissions =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentQueue<SessionStateHistoryEntry>> _stateHistory =
        new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<AgentSessionDto?> GetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Task.FromResult<AgentSessionDto?>(null);
        }

        _sessions.TryGetValue(sessionId, out var session);
        return Task.FromResult(session);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentSessionDto>> ListSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<AgentSessionDto> snapshot = _sessions.Values
            .OrderByDescending(static s => s.UpdatedAtUtc)
            .ThenBy(static s => s.SessionId, StringComparer.Ordinal)
            .ToArray();

        return Task.FromResult(snapshot);
    }

    /// <inheritdoc />
    public Task SaveSessionAsync(
        AgentSessionDto session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(session.SessionId))
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(session));
        }

        var hadPrevious = _sessions.TryGetValue(session.SessionId, out var previous);
        _sessions[session.SessionId] = session;

        if (!hadPrevious ||
            previous is null ||
            previous.State != session.State ||
            !string.Equals(previous.LastError, session.LastError, StringComparison.Ordinal))
        {
            var history = _stateHistory.GetOrAdd(
                session.SessionId,
                static _ => new ConcurrentQueue<SessionStateHistoryEntry>());

            history.Enqueue(new SessionStateHistoryEntry(
                session.State,
                session.UpdatedAtUtc,
                session.LastError));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> RemoveSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Task.FromResult(false);
        }

        _pendingPermissions.TryRemove(sessionId, out _);
        _stateHistory.TryRemove(sessionId, out _);
        return Task.FromResult(_sessions.TryRemove(sessionId, out _));
    }

    /// <inheritdoc />
    public Task<PermissionRequestDto?> GetPendingPermissionAsync(
        string sessionId,
        string requestId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(requestId))
        {
            return Task.FromResult<PermissionRequestDto?>(null);
        }

        if (_pendingPermissions.TryGetValue(sessionId, out var sessionPermissions) &&
            sessionPermissions.TryGetValue(requestId, out var permission))
        {
            return Task.FromResult<PermissionRequestDto?>(permission);
        }

        return Task.FromResult<PermissionRequestDto?>(null);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PermissionRequestDto>> GetPendingPermissionsAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(sessionId) ||
            !_pendingPermissions.TryGetValue(sessionId, out var sessionPermissions))
        {
            return Task.FromResult<IReadOnlyList<PermissionRequestDto>>(Array.Empty<PermissionRequestDto>());
        }

        IReadOnlyList<PermissionRequestDto> snapshot = sessionPermissions.Values
            .OrderBy(static p => p.RequestedAtUtc)
            .ThenBy(static p => p.RequestId, StringComparer.Ordinal)
            .ToArray();

        return Task.FromResult(snapshot);
    }

    /// <inheritdoc />
    public Task AddPendingPermissionAsync(
        PermissionRequestDto permissionRequest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissionRequest);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(permissionRequest.SessionId))
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(permissionRequest));
        }

        if (string.IsNullOrWhiteSpace(permissionRequest.RequestId))
        {
            throw new ArgumentException("RequestId cannot be empty.", nameof(permissionRequest));
        }

        var sessionPermissions = _pendingPermissions.GetOrAdd(
            permissionRequest.SessionId,
            static _ => new ConcurrentDictionary<string, PermissionRequestDto>(StringComparer.Ordinal));

        sessionPermissions[permissionRequest.RequestId] = permissionRequest;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> RemovePendingPermissionAsync(
        string sessionId,
        string requestId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(sessionId) ||
            string.IsNullOrWhiteSpace(requestId) ||
            !_pendingPermissions.TryGetValue(sessionId, out var sessionPermissions))
        {
            return Task.FromResult(false);
        }

        return Task.FromResult(sessionPermissions.TryRemove(requestId, out _));
    }

    /// <summary>
    /// Retrieves the chronological state transition history recorded for a session.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to inspect.</param>
    /// <returns>An ordered read-only list of recorded state transitions.</returns>
    public IReadOnlyList<SessionStateHistoryEntry> GetStateHistory(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) ||
            !_stateHistory.TryGetValue(sessionId, out var history))
        {
            return Array.Empty<SessionStateHistoryEntry>();
        }

        return history.ToArray();
    }
}
