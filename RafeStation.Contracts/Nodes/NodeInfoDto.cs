namespace RafeStation.Contracts.Nodes;

/// <summary>
/// Describes a managed node registered in RafeStation.
/// </summary>
/// <param name="Id">Unique identifier of the node.</param>
/// <param name="Name">Human-readable display name of the node.</param>
/// <param name="Kind">Hardware or operating system classification of the node.</param>
/// <param name="HostAddress">Network address or hostname used to reach the node.</param>
/// <param name="Status">Current connectivity and availability status.</param>
/// <param name="LastSeenUtc">UTC timestamp of the latest recorded heartbeat or contact.</param>
/// <param name="Capabilities">List of capabilities or runtimes supported by the node.</param>
public sealed record NodeInfoDto(
    string Id,
    string Name,
    NodeKind Kind,
    string HostAddress,
    NodeStatus Status,
    DateTimeOffset LastSeenUtc,
    IReadOnlyList<string> Capabilities);
