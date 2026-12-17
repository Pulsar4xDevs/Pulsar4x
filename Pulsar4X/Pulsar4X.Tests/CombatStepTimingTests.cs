using System;
using System.Diagnostics;
using NUnit.Framework;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests;

/// <summary>
/// The Sol Flashpoint fight at Ceres over one 1 h step, as the time control's "1 Hours" step runs it: the step ends, with no
/// fault, in well under the old one-hour test's ten minutes, and the system's own clock moves second by second all through
/// it, so the client can show the step's progress while the date waits for the end of the step (combatstall-1217: about a
/// minute in a Debug build, nearly all of it damage resolution in the first eight minutes of the fight).
/// </summary>
[TestFixture]
[NonParallelizable]
public class CombatStepTimingTests
{
    [Test, Timeout(240_000)]
    public void OneHourStep_OfTheFlashpointFight_EndsInMinutes_AndTheSystemClockKeepsMoving()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        var start = game.TimePulse.GameGlobalDateTime;

        var clock = Stopwatch.StartNew();
        int ticks = 0;
        TimeSpan lastTick = TimeSpan.Zero, longestWait = TimeSpan.Zero;
        DateChangedEventHandler onTick = _ =>
        {
            ticks++;
            var now = clock.Elapsed;
            if (now - lastTick > longestWait)
                longestWait = now - lastTick;
            lastTick = now;
        };
        created.System.ManagerSubpulses.SystemDateChangedEvent += onTick;
        game.TimePulse.TimeStep(start.AddHours(1));
        clock.Stop();
        created.System.ManagerSubpulses.SystemDateChangedEvent -= onTick;
        TestContext.Out.WriteLine($"1 h step {clock.Elapsed.TotalSeconds:F1} s; {ticks} system clock moves, longest wait {longestWait.TotalSeconds:F2} s");

        Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);
        Assert.That(game.TimePulse.GameGlobalDateTime, Is.EqualTo(start.AddHours(1)));
        // Combat runs its passes every second, so the system clock moves at least once a game minute (far more in fact).
        Assert.That(ticks, Is.GreaterThanOrEqualTo(60));
        Assert.That(longestWait.TotalSeconds, Is.LessThan(10), "the system clock never stands still for long");
        Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(180));
    }
}
