namespace RafeStation.Client.Services;

/// <summary>
/// Health probe snapshot returned by the RafeStation Host <c>/health</c> endpoint.
/// </summary>
/// <param name="Status">Health status string reported by the host (for example, <c>ok</c>).</param>
/// <param name="Service">Service name reported by the host.</param>
/// <param name="TimestampUtc">UTC timestamp when the host generated the health payload.</param>
/// <param name="NodeId">Optional identifier of the host's local node.</param>
/// <param name="NodeName">Optional display name of the host's local node.</param>
public sealed record StationHealthStatus(
    string Status,
    string Service,
    DateTimeOffset TimestampUtc,
    string? NodeId = null,
    string? NodeName = null);
