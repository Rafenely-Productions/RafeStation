using RafeStation.Contracts.Nodes;
using RafeStation.Core.Common;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Port for registering, tracking heartbeats, and querying managed RafeStation nodes.
/// </summary>
public interface INodeRegistry
{
    /// <summary>
    /// Registers a new node or updates an existing node's metadata.
    /// </summary>
    /// <param name="node">Descriptor of the node to register.</param>
    /// <param name="cancellationToken">Token used to cancel the registration.</param>
    /// <returns>A result containing the stored node descriptor on success.</returns>
    Task<Result<NodeInfoDto>> RegisterAsync(
        NodeInfoDto node,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Unregisters a node from the registry.
    /// </summary>
    /// <param name="nodeId">Unique identifier of the node to remove.</param>
    /// <param name="cancellationToken">Token used to cancel the unregistration.</param>
    /// <returns>A result indicating whether the node was unregistered.</returns>
    Task<Result> UnregisterAsync(
        string nodeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a heartbeat for a registered node and updates its operational status and timestamp.
    /// </summary>
    /// <param name="nodeId">Unique identifier of the reporting node.</param>
    /// <param name="status">Current operational status reported by the node.</param>
    /// <param name="timestampUtc">UTC timestamp of the heartbeat.</param>
    /// <param name="cancellationToken">Token used to cancel the update.</param>
    /// <returns>A result containing the updated node descriptor on success.</returns>
    Task<Result<NodeInfoDto>> RecordHeartbeatAsync(
        string nodeId,
        NodeStatus status,
        DateTimeOffset timestampUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves information about a specific registered node.
    /// </summary>
    /// <param name="nodeId">Unique identifier of the node.</param>
    /// <param name="cancellationToken">Token used to cancel the lookup.</param>
    /// <returns>The matching <see cref="NodeInfoDto"/>, or <see langword="null"/> if not registered.</returns>
    Task<NodeInfoDto?> GetNodeAsync(
        string nodeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists registered nodes, optionally filtered by operational status.
    /// </summary>
    /// <param name="statusFilter">Optional status filter; pass <see langword="null"/> to return all nodes.</param>
    /// <param name="cancellationToken">Token used to cancel the query.</param>
    /// <returns>A read-only collection of matching nodes.</returns>
    Task<IReadOnlyList<NodeInfoDto>> ListNodesAsync(
        NodeStatus? statusFilter = null,
        CancellationToken cancellationToken = default);
}
