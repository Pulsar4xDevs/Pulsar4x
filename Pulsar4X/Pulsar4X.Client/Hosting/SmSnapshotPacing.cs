using System;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// When the console may ask for the next SM snapshot. One request at a time, never inside the interval, and the server's
/// <c>RetryAfterMs</c> is honoured exactly when it throttles. The server allows one snapshot per 2 s while the clock runs
/// (Observe), so the interval is never shorter than that. Pure: pass the time in.
/// </summary>
public sealed class SmSnapshotPacing
{
    /// <summary>The server's default <c>SmSnapshotMinInterval</c>: the fastest the console refreshes.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);

    private TimeSpan _interval = MinInterval;
    private DateTime _intervalNotBefore = DateTime.MinValue;
    private DateTime _retryNotBefore = DateTime.MinValue;
    private bool _inFlight;

    /// <summary>The timer interval for an Observe session; never below <see cref="MinInterval"/>.</summary>
    public TimeSpan Interval
    {
        get => _interval;
        set => _interval = value < MinInterval ? MinInterval : value;
    }

    public bool InFlight => _inFlight;

    /// <summary>The earliest time the next automatic refresh may start (the later of the interval and the server's retry wait).</summary>
    public DateTime NotBeforeUtc => _intervalNotBefore > _retryNotBefore ? _intervalNotBefore : _retryNotBefore;

    /// <summary>Whether a timer refresh may start now (nothing in flight and the wait is over).</summary>
    public bool IsDue(DateTime nowUtc) => !_inFlight && nowUtc >= NotBeforeUtc;

    /// <summary>Claims the single request slot. False while another request is in flight, or while the server's last
    /// <c>RetryAfterMs</c> has not passed. With <paramref name="honourInterval"/> false (a hand refresh, or the refresh after an edit,
    /// while the clock is held) the timer interval does not apply.</summary>
    public bool TryBegin(DateTime nowUtc, bool honourInterval = true)
    {
        if (_inFlight) return false;
        if (nowUtc < _retryNotBefore) return false;
        if (honourInterval && nowUtc < _intervalNotBefore) return false;
        _inFlight = true;
        return true;
    }

    /// <summary>Releases the slot. Success: the next timer refresh is one interval away. A throttled reply sets it exactly
    /// <paramref name="retryAfterMs"/> away. Any other failure waits one interval too, so a broken server is not hammered.</summary>
    public void Complete(DateTime nowUtc, bool success, int? retryAfterMs = null)
    {
        _inFlight = false;
        _intervalNotBefore = nowUtc + _interval;
        _retryNotBefore = retryAfterMs is { } ms and > 0 && !success ? nowUtc.AddMilliseconds(ms) : DateTime.MinValue;
        // A throttled reply asks for exactly ms; the interval must not push it later than that (unless the interval is longer).
        if (_retryNotBefore != DateTime.MinValue && _retryNotBefore < _intervalNotBefore) _intervalNotBefore = _retryNotBefore;
    }

    public void Reset()
    {
        _inFlight = false;
        _intervalNotBefore = DateTime.MinValue;
        _retryNotBefore = DateTime.MinValue;
        _interval = MinInterval;
    }
}
