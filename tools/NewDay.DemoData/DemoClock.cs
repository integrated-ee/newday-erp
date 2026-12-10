namespace NewDay.DemoData;

/// <summary>
/// The demo clock (docs/specs/demo-data.md 2.3): a <see cref="TimeProvider"/> whose time is set per plan in an
/// <see cref="AsyncLocal{T}"/>. When no value is set, <see cref="GetUtcNow"/> throws, so no kernel read can fall back to
/// the wall clock (DD26).
/// </summary>
public sealed class DemoClock : TimeProvider
{
    private readonly AsyncLocal<DateTimeOffset?> _now = new();
    private long _lastTicks = -1;

    /// <summary>Sets the time for the current async flow until the returned scope is disposed.</summary>
    /// <param name="instant">The instant.</param>
    public IDisposable Set(DateTimeOffset instant)
    {
        var outer = _now.Value;
        _now.Value = instant.ToUniversalTime();
        Interlocked.Exchange(ref _lastTicks, instant.UtcTicks);
        return new Scope(this, outer);
    }

    /// <summary>The instant set for the current async flow.</summary>
    /// <exception cref="InvalidOperationException">No instant is set in this flow.</exception>
    public override DateTimeOffset GetUtcNow() =>
        _now.Value ?? throw new InvalidOperationException("The demo clock has no time set in this flow; every kernel call runs inside a plan's instant.");

    /// <summary>The instant set for the current async flow, or null.</summary>
    internal DateTimeOffset? Current => _now.Value;

    /// <summary>The last instant set in any flow, or null when none was ever set.</summary>
    internal DateTimeOffset? Last => Interlocked.Read(ref _lastTicks) is var t and >= 0 ? new DateTimeOffset(t, TimeSpan.Zero) : null;

    private sealed class Scope(DemoClock clock, DateTimeOffset? outer) : IDisposable
    {
        public void Dispose() => clock._now.Value = outer;
    }
}

/// <summary>
/// The memory target kernel's clock: the demo clock's instant of the current flow, else the last demo instant set in any
/// flow (a read after the run, such as replaying the log), else it throws. It never returns wall-clock time.
/// </summary>
internal sealed class KernelClock(DemoClock clock) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => clock.Current ?? clock.Last ?? clock.GetUtcNow();
}
