namespace RafeStation.Client.Services;

/// <summary>
/// Represents the observable connection lifecycle state of <see cref="IStationClient"/>.
/// </summary>
public enum StationConnectionState
{
    /// <summary>
    /// Not connected to a RafeStation Host.
    /// </summary>
    Disconnected = 0,

    /// <summary>
    /// Establishing an initial SignalR connection to the RafeStation Host.
    /// </summary>
    Connecting = 1,

    /// <summary>
    /// Actively connected to the <c>/hubs/station</c> SignalR hub.
    /// </summary>
    Connected = 2,

    /// <summary>
    /// Automatically attempting to re-establish a dropped SignalR connection.
    /// </summary>
    Reconnecting = 3
}
