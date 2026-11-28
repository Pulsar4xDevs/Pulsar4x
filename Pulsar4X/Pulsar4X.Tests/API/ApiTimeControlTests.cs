using System;
using NUnit.Framework;
using Pulsar4X.Api;

namespace Pulsar4X.Tests
{
    /// <summary>The time-control write surface (the clock itself pushes TimeChanged deltas).</summary>
    [TestFixture]
    public class ApiTimeControlTests : ApiTestBase
    {
        [Test]
        public void StepOnce_advances_the_clock()
        {
            var session = Connect();
            var before = _game.TimePulse.GameGlobalDateTime;
            var step = TimeSpan.FromDays(1);

            _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.StepOnce, StepLength: step));

            Assert.That(_game.TimePulse.GameGlobalDateTime, Is.EqualTo(before + step));
        }

        [Test]
        public void SetTickFrequency_changes_the_real_time_tick_interval()
        {
            var session = Connect();
            var frequency = TimeSpan.FromMilliseconds(250);

            _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.SetTickFrequency, TickFrequency: frequency));

            Assert.That(_game.TimePulse.TickFrequency, Is.EqualTo(frequency));
        }

        [Test]
        public void SetTickFrequency_is_clamped_to_the_supported_range()
        {
            var session = Connect();

            // PeriodicTimer rejects intervals below 1ms; the engine clamps rather than crashing.
            _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.SetTickFrequency, TickFrequency: TimeSpan.Zero));

            Assert.That(_game.TimePulse.TickFrequency, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(1)));
        }

        [Test]
        public void TickLength_and_frequency_can_be_changed_while_the_clock_is_running()
        {
            // The UI used to disable these controls while running because System.Timers.Timer
            // could overlap Elapsed handlers if Interval changed mid-tick. PeriodicTimer cannot.
            _game.Settings.EnforceSingleThread = false;
            var session = Connect();
            var length = TimeSpan.FromHours(2);
            var frequency = TimeSpan.FromMilliseconds(50);

            _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.SetTickFrequency, TickFrequency: TimeSpan.FromMilliseconds(200)));
            _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.Start));
            try
            {
                Assert.That(_game.TimePulse.IsRunning, Is.True, "clock should be running before the change");

                _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: length));
                _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.SetTickFrequency, TickFrequency: frequency));

                Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(length));
                Assert.That(_game.TimePulse.TickFrequency, Is.EqualTo(frequency));
                Assert.That(_game.TimePulse.IsRunning, Is.True, "changing step or speed must not stop the clock");
                Assert.That(_game.TimePulse.LastFault, Is.Null);
            }
            finally
            {
                _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.Pause));
                for (int i = 0; i < 100 && _game.TimePulse.IsRunning; i++)
                    System.Threading.Thread.Sleep(20);
            }
        }
    }
}
