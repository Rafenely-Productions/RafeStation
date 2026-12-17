using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.Nodes;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Host.Services;

/// <summary>
/// Thread-safe in-memory implementation of <see cref="INodeRegistry"/> that automatically
/// registers the local host node on startup and supports node heartbeats and status updates.
/// </summary>
public sealed class InMemoryNodeRegistry : INodeRegistry
{
    private static readonly IReadOnlyList<string> DefaultHostCapabilities =
    [
        "signalr",
        "terminal",
        "rafenia-ollama",
        "agent-antigravity"
    ];

    private readonly ConcurrentDictionary<string, NodeInfoDto> _nodes = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryNodeRegistry"/> class and registers the local host node.
    /// </summary>
    /// <param name="options">Host configuration describing the local node.</param>
    /// <param name="timeProvider">Optional clock abstraction used for UTC timestamps.</param>
    public InMemoryNodeRegistry(
        IOptions<HostOptions> options,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _timeProvider = timeProvider ?? TimeProvider.System;
        var hostOptions = options.Value;

        LocalNodeId = hostOptions.GetEffectiveNodeId();
        var localNode = new NodeInfoDto(
            Id: LocalNodeId,
            Name: hostOptions.GetEffectiveNodeName(),
            Kind: hostOptions.NodeKind,
            HostAddress: hostOptions.GetEffectiveHostAddress(),
            Status: NodeStatus.Online,
            LastSeenUtc: _timeProvider.GetUtcNow(),
            Capabilities: DefaultHostCapabilities);

        _nodes[localNode.Id] = localNode;
    }

    /// <summary>
    /// Gets the identifier of the local host node automatically registered at startup.
    /// </summary>
    public string LocalNodeId { get; }

    /// <inheritdoc />
    public Task<Result<NodeInfoDto>> RegisterAsync(
        NodeInfoDto node,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(node.Id))
        {
            return Task.FromResult(Result<NodeInfoDto>.Failure("Node Id is required."));
        }

        if (string.IsNullOrWhiteSpace(node.Name))
        {
            return Task.FromResult(Result<NodeInfoDto>.Failure("Node Name is required."));
        }

        var normalizedNode = node with
        {
            Id = node.Id.Trim(),
            Name = node.Name.Trim(),
            Capabilities = node.Capabilities ?? Array.Empty<string>()
        };

        _nodes[normalizedNode.Id] = normalizedNode;
        return Task.FromResult(Result<NodeInfoDto>.Success(normalizedNode));
    }

    /// <inheritdoc />
    public Task<Result> UnregisterAsync(
        string nodeId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(nodeId))
        {
            return Task.FromResult(Result.Failure("Node Id is required."));
        }

        return _nodes.TryRemove(nodeId.Trim(), out _)
            ? Task.FromResult(Result.Success())
            : Task.FromResult(Result.Failure($"Node '{nodeId}' was not found."));
    }

    /// <inheritdoc />
    public Task<Result<NodeInfoDto>> RecordHeartbeatAsync(
        string nodeId,
        NodeStatus status,
        DateTimeOffset timestampUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(nodeId))
        {
            return Task.FromResult(Result<NodeInfoDto>.Failure("Node Id is required."));
        }

        var key = nodeId.Trim();
        while (_nodes.TryGetValue(key, out var existing))
        {
            var updated = existing with
            {
                Status = status,
                LastSeenUtc = timestampUtc
            };

            if (_nodes.TryUpdate(key, updated, existing))
            {
                return Task.FromResult(Result<NodeInfoDto>.Success(updated));
            }
        }

        return Task.FromResult(Result<NodeInfoDto>.Failure($"Node '{nodeId}' was not found."));
    }

    /// <inheritdoc />
    public Task<NodeInfoDto?> GetNodeAsync(
        string nodeId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(nodeId))
        {
            return Task.FromResult<NodeInfoDto?>(null);
        }

        _nodes.TryGetValue(nodeId.Trim(), out var node);
        return Task.FromResult(node);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<NodeInfoDto>> ListNodesAsync(
        NodeStatus? statusFilter = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IEnumerable<NodeInfoDto> query = _nodes.Values;
        if (statusFilter.HasValue)
        {
            query = query.Where(n => n.Status == statusFilter.Value);
        }

        IReadOnlyList<NodeInfoDto> snapshot = query
            .OrderBy(static n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static n => n.Id, StringComparer.Ordinal)
            .ToArray();

        return Task.FromResult(snapshot);
    }
}
