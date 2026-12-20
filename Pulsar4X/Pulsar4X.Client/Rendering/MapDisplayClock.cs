using System;
using System.Diagnostics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The game time the map is drawn at, interpolated between the simulation's clock pushes. The galaxy clock the client
    /// holds (<see cref="TimeState.GameDateTime"/>) only moves when the server pushes it, once per tick (at "1 Seconds" about once
    /// a real second), so everything drawn from it (orbit positions and so the camera pinned to a ship, planet spin and its
    /// clouds, shuttle and drop pod animation) stepped once per tick while the map drew 40+ frames a second.
    /// <para>Between pushes the drawn time runs on from the last pushed time by the wall time since that push, scaled by the
    /// simulation's rate (tick length over tick frequency), never more than one tick ahead, so a late tick holds rather than
    /// overshooting. The drawn time never goes back: a tick that arrives early moves it on, one that arrives late catches up
    /// to it. While paused it holds where it is (at most one tick past the paused time), and a step or a jump while paused
    /// (loading a save) shows the pushed time. One instance is shared by the map (<see cref="Shared"/>); the wall time can be
    /// passed in for tests.</para>
    /// </summary>
    public sealed class MapDisplayClock
    {
        /// <summary>The map's clock.</summary>
        public static MapDisplayClock Shared { get; } = new();

        static readonly Stopwatch Wall = Stopwatch.StartNew();

        readonly object _lock = new();
        bool _seen;
        DateTime _pushed;
        bool _wasRunning;
        double _wallAtPush;
        double _aheadS;       // seconds of game time the drawn time was past _pushed when it was pushed (or paused)
        double _wallAtAhead;  // wall time _aheadS was taken
        DateTime _drawn;

        /// <summary>The drawn game time for the clock <paramref name="time"/> now.</summary>
        public DateTime Now(TimeState time) => Now(time, Wall.Elapsed.TotalSeconds);

        /// <summary>The drawn game time for the clock <paramref name="time"/> at wall time <paramref name="wallS"/> seconds.</summary>
        public DateTime Now(TimeState time, double wallS)
        {
            lock (_lock)
            {
                DateTime pushed = time.GameDateTime;
                double tickS = time.TickLength.TotalSeconds;
                double freqS = time.TickFrequency.TotalSeconds;
                double rate = tickS > 0 && freqS > 0 ? tickS / freqS : 0;

                if (!_seen)
                {
                    _seen = true;
                    _pushed = pushed;
                    _wasRunning = time.IsRunning;
                    _wallAtPush = _wallAtAhead = wallS;
                    _aheadS = 0;
                    return _drawn = pushed;
                }

                double drawnAheadOfPush = (_drawn - pushed).TotalSeconds;
                if (pushed != _pushed)
                {
                    // A new pushed time. Running on, the drawn time carries on from where it is if it is ahead of the new time
                    // (the tick came late) and never goes back; behind it (the tick came early), it moves on to the new time.
                    // Paused, or a jump back (a load), it shows the pushed time.
                    bool carry = time.IsRunning && pushed > _pushed && drawnAheadOfPush > 0 && drawnAheadOfPush <= Math.Max(tickS, 0);
                    _aheadS = carry ? drawnAheadOfPush : 0;
                    _wallAtAhead = wallS;
                    _pushed = pushed;
                    _wallAtPush = wallS;
                    if (!carry)
                        _drawn = pushed;
                }
                else if (!time.IsRunning && _wasRunning)
                {
                    // Just paused: hold where the drawn time is, at most one tick past the paused time.
                    _aheadS = Math.Clamp(drawnAheadOfPush, 0, Math.Max(tickS, 0));
                    _wallAtAhead = wallS;
                }
                else if (time.IsRunning && !_wasRunning)
                {
                    // Just started again: carry on from the held time.
                    _aheadS = Math.Clamp(drawnAheadOfPush, 0, Math.Max(tickS, 0));
                    _wallAtAhead = wallS;
                    _wallAtPush = wallS;
                }
                _wasRunning = time.IsRunning;

                if (!time.IsRunning)
                    return _drawn = pushed + TimeSpan.FromSeconds(_aheadS);

                double ahead = _aheadS + Math.Max(0, wallS - _wallAtAhead) * rate;
                if (tickS > 0)
                    ahead = Math.Min(ahead, tickS);
                var drawn = pushed + TimeSpan.FromSeconds(Math.Max(0, ahead));
                if (drawn > _drawn || pushed > _drawn)
                    _drawn = drawn;
                return _drawn;
            }
        }
    }
}
