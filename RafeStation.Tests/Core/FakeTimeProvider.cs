namespace RafeStation.Tests.Core;

/// <summary>
/// Minimal thread-safe <see cref="TimeProvider"/> test double for deterministic cooldown testing.
/// </summary>
internal sealed class FakeTimeProvider : TimeProvider
{
    private readonly Lock _syncRoot = new();
    private DateTimeOffset _utcNow;

    public FakeTimeProvider(DateTimeOffset? initialUtcNow = null)
    {
        _utcNow = initialUtcNow ?? new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_syncRoot)
        {
            return _utcNow;
        }
    }

    public void Advance(TimeSpan delta)
    {
        lock (_syncRoot)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }

    public void SetUtcNow(DateTimeOffset utcNow)
    {
        lock (_syncRoot)
        {
            _utcNow = utcNow;
        }
    }
}
