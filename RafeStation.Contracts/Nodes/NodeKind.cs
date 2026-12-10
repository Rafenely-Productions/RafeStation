namespace RafeStation.Contracts.Nodes;

/// <summary>
/// Identifies the platform and role of a managed RafeStation node.
/// </summary>
public enum NodeKind
{
    /// <summary>
    /// Always-on Linux hub node (e.g., Ubuntu 24/7 server).
    /// </summary>
    LinuxHub = 0,

    /// <summary>
    /// macOS workstation or laptop node.
    /// </summary>
    MacNode = 1,

    /// <summary>
    /// Windows workstation or server node.
    /// </summary>
    WindowsNode = 2,

    /// <summary>
    /// Raspberry Pi edge or companion node.
    /// </summary>
    RaspberryPi = 3
}
