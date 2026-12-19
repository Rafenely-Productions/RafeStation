namespace RafeStation.Core.Services;

/// <summary>
/// Lightweight routing configuration for <see cref="SmartRafenIAService"/> with no external dependencies.
/// </summary>
/// <param name="CloudCooldownDuration">Duration to skip the cloud provider in <c>Auto</c> mode after a failure.</param>
public sealed record RafenIARoutingOptions(TimeSpan CloudCooldownDuration)
{
    /// <summary>
    /// Default cloud cooldown duration applied after a provider failure (60 seconds).
    /// </summary>
    public static readonly TimeSpan DefaultCloudCooldown = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Initializes a new instance of <see cref="RafenIARoutingOptions"/> with default values.
    /// </summary>
    public RafenIARoutingOptions()
        : this(DefaultCloudCooldown)
    {
    }
}
