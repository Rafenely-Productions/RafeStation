using RafeStation.Core.Abstractions;

namespace RafeStation.Core.Services;

/// <summary>
/// Thread-safe, <see cref="TimeProvider"/>-backed implementation of <see cref="IRafenIACloudCooldownTracker"/>.
/// Intended to be registered as a singleton so cooldown state persists across concurrent SignalR requests.
/// </summary>
public sealed class RafenIACloudCooldownTracker : IRafenIACloudCooldownTracker
{
    private readonly TimeProvider _timeProvider;
    private readonly Lock _syncRoot = new();

    private DateTimeOffset? _cooldownUntilUtc;

    /// <summary>
    /// Initializes a new instance of the <see cref="RafenIACloudCooldownTracker"/> class.
    /// </summary>
    /// <param name="timeProvider">Optional clock abstraction used to evaluate cooldown windows.</param>
    public RafenIACloudCooldownTracker(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool IsInCooldown() => GetRemainingCooldown() > TimeSpan.Zero;

    /// <inheritdoc />
    public TimeSpan GetRemainingCooldown()
    {
        lock (_syncRoot)
        {
            if (_cooldownUntilUtc is null)
            {
                return TimeSpan.Zero;
            }

            var remaining = _cooldownUntilUtc.Value - _timeProvider.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                _cooldownUntilUtc = null;
                return TimeSpan.Zero;
            }

            return remaining;
        }
    }

    /// <inheritdoc />
    public void RecordFailure(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        var candidateUntilUtc = _timeProvider.GetUtcNow() + duration;

        lock (_syncRoot)
        {
            if (_cooldownUntilUtc is null || candidateUntilUtc > _cooldownUntilUtc.Value)
            {
                _cooldownUntilUtc = candidateUntilUtc;
            }
        }
    }

    /// <inheritdoc />
    public void Reset()
    {
        lock (_syncRoot)
        {
            _cooldownUntilUtc = null;
        }
    }
}
