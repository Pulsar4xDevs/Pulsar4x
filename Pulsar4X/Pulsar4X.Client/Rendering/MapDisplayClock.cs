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
        double _lastRate;
        double _lastTickS;
        DateTime _drawn;

        /// <summary>Clears carried-over interpolation state (e.g. when loading a save or starting a new game).</summary>
        public void Reset()
        {
            lock (_lock)
            {
                _seen = false;
                _pushed = default;
                _wasRunning = false;
                _wallAtPush = 0;
                _aheadS = 0;
                _wallAtAhead = 0;
                _lastRate = 0;
                _lastTickS = 0;
                _drawn = default;
            }
        }

        // The wall time this frame is drawn at (BeginFrame); NaN before the first frame.
        double _frameWallS = double.NaN;

        /// <summary>
        /// Starts a frame: every <see cref="Now(TimeState)"/> until the next call reads this one wall time, so the whole frame is
        /// drawn at one game time. Read live, each call was a few microseconds later than the last, and at minute or hour steps
        /// that is metres to kilometres of orbit: the camera pinned to a ship and the ship itself (each read through
        /// <see cref="SnapshotPosition"/>) disagreed by more than the screen when zoomed in, so the ship flickered off and on,
        /// and every position read missed <see cref="SnapshotPosition"/>'s memo and propagated its orbit again.
        /// </summary>
        public void BeginFrame()
        {
            lock (_lock)
                _frameWallS = Wall.Elapsed.TotalSeconds;
        }

        /// <summary>The drawn game time for the clock <paramref name="time"/> in this frame (now, before the first frame).</summary>
        public DateTime Now(TimeState time)
        {
            double wallS;
            lock (_lock)
                wallS = double.IsNaN(_frameWallS) ? Wall.Elapsed.TotalSeconds : _frameWallS;
            return Now(time, wallS);
        }

        /// <summary>The drawn game time for the clock <paramref name="time"/> at wall time <paramref name="wallS"/> seconds.</summary>
        public DateTime Now(TimeState time, double wallS)
        {
            lock (_lock)
            {
                DateTime pushed = time.GameDateTime;
                double tickS = time.TickLength.TotalSeconds;
                double freqS = time.TickFrequency.TotalSeconds;
                double rate = tickS > 0 && freqS > 0 ? tickS / freqS : 0;

                double maxAhead = Math.Max(tickS, 0);
                if (!_seen)
                {
                    _seen = true;
                    _pushed = pushed;
                    _wasRunning = time.IsRunning;
                    _wallAtPush = _wallAtAhead = wallS;
                    _aheadS = 0;
                    _lastRate = rate;
                    _lastTickS = tickS;
                    return _drawn = pushed;
                }

                double drawnAheadOfPush = (_drawn - pushed).TotalSeconds;
                if (pushed != _pushed)
                {
                    // A new pushed time. Running on, the drawn time carries on from where it is if it is ahead of the new time
                    // (the tick came late) and never goes back; behind it (the tick came early), it moves on to the new time.
                    // Paused, or a jump back (a load), it shows the pushed time.
                    bool carry = time.IsRunning && pushed > _pushed && drawnAheadOfPush > 0 && drawnAheadOfPush <= maxAhead;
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
                    _aheadS = Math.Clamp(drawnAheadOfPush, 0, maxAhead);
                    _wallAtAhead = wallS;
                }
                else if (time.IsRunning && !_wasRunning)
                {
                    // Just started again: carry on from the held time.
                    _aheadS = Math.Clamp(drawnAheadOfPush, 0, maxAhead);
                    _wallAtAhead = wallS;
                    _wallAtPush = wallS;
                }
                else if (rate != _lastRate || tickS != _lastTickS)
                {
                    // Tick length or frequency changed (e.g. time-step slider moved). Rebase from the current drawn time
                    // so raising the slider does not retroactively apply the new rate to past wall time, and lowering it
                    // clamps the drawn time within the new single-tick window instead of leaving it stuck hours ahead.
                    _aheadS = Math.Clamp(drawnAheadOfPush, 0, maxAhead);
                    _wallAtAhead = wallS;
                    _drawn = pushed + TimeSpan.FromSeconds(_aheadS);
                }
                _wasRunning = time.IsRunning;
                _lastRate = rate;
                _lastTickS = tickS;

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
