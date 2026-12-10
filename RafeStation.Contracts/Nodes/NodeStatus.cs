namespace RafeStation.Contracts.Nodes;

/// <summary>
/// Represents the operational connectivity and workload status of a managed node.
/// </summary>
public enum NodeStatus
{
    /// <summary>
    /// Node is connected and ready to accept workloads.
    /// </summary>
    Online = 0,

    /// <summary>
    /// Node is unreachable or disconnected.
    /// </summary>
    Offline = 1,

    /// <summary>
    /// Node is connected and currently executing active workloads.
    /// </summary>
    Busy = 2
}
