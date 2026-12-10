using RafeStation.Contracts.Events;
using RafeStation.Contracts.Sessions;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Port for persisting and querying active agent sessions and their pending permission requests.
/// </summary>
public interface ISessionStore
{
    /// <summary>
    /// Retrieves a session by its unique identifier.
    /// </summary>
    /// <param name="sessionId">Unique identifier of the session.</param>
    /// <param name="cancellationToken">Token used to cancel the lookup.</param>
    /// <returns>The matching <see cref="AgentSessionDto"/>, or <see langword="null"/> if not found.</returns>
    Task<AgentSessionDto?> GetSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists all tracked agent sessions.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the query.</param>
    /// <returns>A read-only collection of tracked sessions.</returns>
    Task<IReadOnlyList<AgentSessionDto>> ListSessionsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts or updates a session snapshot in the store.
    /// </summary>
    /// <param name="session">Session snapshot to persist.</param>
    /// <param name="cancellationToken">Token used to cancel the write operation.</param>
    Task SaveSessionAsync(
        AgentSessionDto session,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a session from the store.
    /// </summary>
    /// <param name="sessionId">Identifier of the session to remove.</param>
    /// <param name="cancellationToken">Token used to cancel the removal.</param>
    /// <returns><see langword="true"/> if the session existed and was removed; otherwise <see langword="false"/>.</returns>
    Task<bool> RemoveSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a specific pending permission request for a session.
    /// </summary>
    /// <param name="sessionId">Identifier of the owning session.</param>
    /// <param name="requestId">Identifier of the pending permission request.</param>
    /// <param name="cancellationToken">Token used to cancel the lookup.</param>
    /// <returns>The matching <see cref="PermissionRequestDto"/>, or <see langword="null"/> if not found.</returns>
    Task<PermissionRequestDto?> GetPendingPermissionAsync(
        string sessionId,
        string requestId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists all pending permission requests currently open for a session.
    /// </summary>
    /// <param name="sessionId">Identifier of the owning session.</param>
    /// <param name="cancellationToken">Token used to cancel the query.</param>
    /// <returns>A read-only list of pending permission requests for the session.</returns>
    Task<IReadOnlyList<PermissionRequestDto>> GetPendingPermissionsAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a new pending permission request for a session.
    /// </summary>
    /// <param name="permissionRequest">Pending permission request to store.</param>
    /// <param name="cancellationToken">Token used to cancel the write operation.</param>
    Task AddPendingPermissionAsync(
        PermissionRequestDto permissionRequest,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a resolved or cancelled pending permission request from a session.
    /// </summary>
    /// <param name="sessionId">Identifier of the owning session.</param>
    /// <param name="requestId">Identifier of the permission request to remove.</param>
    /// <param name="cancellationToken">Token used to cancel the removal.</param>
    /// <returns><see langword="true"/> if the permission request existed and was removed; otherwise <see langword="false"/>.</returns>
    Task<bool> RemovePendingPermissionAsync(
        string sessionId,
        string requestId,
        CancellationToken cancellationToken = default);
}
