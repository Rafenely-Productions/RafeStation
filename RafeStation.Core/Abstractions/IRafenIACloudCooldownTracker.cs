namespace RafeStation.Core.Abstractions;

/// <summary>
/// Thread-safe tracker managing temporary cooldown periods after failures in the RafenIA cloud provider.
/// </summary>
public interface IRafenIACloudCooldownTracker
{
    /// <summary>
    /// Determines whether the cloud provider is currently in a cooldown window.
    /// </summary>
    /// <returns><see langword="true"/> if cloud requests should be temporarily bypassed; otherwise <see langword="false"/>.</returns>
    bool IsInCooldown();

    /// <summary>
    /// Returns the remaining duration of the active cooldown window, or <see cref="TimeSpan.Zero"/> when inactive.
    /// </summary>
    /// <returns>The remaining cooldown <see cref="TimeSpan"/>.</returns>
    TimeSpan GetRemainingCooldown();

    /// <summary>
    /// Records a cloud provider failure and activates or extends cooldown for at least <paramref name="duration"/>.
    /// </summary>
    /// <param name="duration">Cooldown window duration to apply.</param>
    void RecordFailure(TimeSpan duration);

    /// <summary>
    /// Clears any active cloud cooldown state immediately.
    /// </summary>
    void Reset();
}
