using System;
using System.Collections.Generic;
using System.Reflection;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Phase = Pulsar4X.Movement.SoiTransferAction.Phase;

namespace Pulsar4X.Tests;

/// <summary>The slim bar for one transfer step, under the step label. Pure helpers, no game.</summary>
[TestFixture]
public class OrderSubstepProgressTests
{
    static readonly DateTime Planned = new(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly DateTime Depart = Planned.AddDays(10);
    static readonly DateTime Exit = Depart.AddDays(4);
    static readonly DateTime Correct = Exit.AddDays(50);
    static readonly DateTime Arrive = Correct.AddDays(50);
    static readonly DateTime EscapeDeadline = Depart.AddDays(6);
    static readonly DateTime Deadline = Arrive.AddDays(100);

    static (DateTime start, DateTime end) Window(
        Phase phase, bool burning, DateTime stepStart = default,
        DateTime burnEnd = default, DateTime wake = default, DateTime exit = default, DateTime arrive = default)
        => SoiTransferAction.SubstepWindow(
            phase, burning, stepStart, Planned, Depart,
            exit == default ? Exit : exit, EscapeDeadline, Correct,
            arrive == default ? Arrive : arrive, Deadline, burnEnd, wake);

    static double? Progress(DateTime start, DateTime now, DateTime end, double? burn = null)
        => SoiTransferAction.SubstepProgressFor(true, false, false, start, now, end, burn);

    static DateTime Mid(DateTime a, DateTime b) => a + (b - a) / 2;

    static void AssertRuns(DateTime start, DateTime end)
    {
        Assert.That(end, Is.GreaterThan(start));
        Assert.That(Progress(start, start, end), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(Progress(start, Mid(start, end), end), Is.EqualTo(0.5).Within(1e-9));
        Assert.That(Progress(start, end, end), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(Progress(start, start.AddDays(-3), end), Is.EqualTo(0.0));
        Assert.That(Progress(start, end.AddDays(3), end), Is.EqualTo(1.0));
    }

    [Test]
    public void AwaitingWindow_RunsFromThePlanToTheDeparture()
    {
        var (start, end) = Window(Phase.Depart, false, stepStart: Planned.AddDays(1));
        Assert.That(start, Is.EqualTo(Planned), "the wait starts at the plan, as the order bar does");
        Assert.That(end, Is.EqualTo(Depart));
        AssertRuns(start, end);
    }

    [Test]
    public void InjectionBurn_RunsFromTheBurnStartToTheExpectedBurnEnd()
    {
        DateTime burnStart = Depart.AddSeconds(3);
        DateTime burnEnd = burnStart.AddMinutes(20);
        var (start, end) = Window(Phase.Depart, true, burnStart, burnEnd);
        Assert.That((start, end), Is.EqualTo((burnStart, burnEnd)));
        AssertRuns(start, end);
        // Before the step start is recorded, the planned departure stands in.
        Assert.That(Window(Phase.Depart, true, burnEnd: burnEnd).start, Is.EqualTo(Depart));
    }

    [Test]
    public void LeavingSoi_RunsToThePlannedExit_OrTheEscapeDeadline()
    {
        DateTime began = Depart.AddMinutes(30);
        var (start, end) = Window(Phase.Escape, false, began);
        Assert.That((start, end), Is.EqualTo((began, Exit)));
        AssertRuns(start, end);
        Assert.That(SoiTransferAction.SubstepWindow(
                Phase.Escape, false, default, Planned, Depart, default, EscapeDeadline,
                Correct, Arrive, Deadline, default, default),
            Is.EqualTo((Depart, EscapeDeadline)));
    }

    [Test]
    public void Coasting_RunsToTheArrival_OrTheDeadline()
    {
        DateTime began = Depart.AddMinutes(30);
        var (start, end) = Window(Phase.Coast, false, began);
        Assert.That((start, end), Is.EqualTo((began, Arrive)));
        AssertRuns(start, end);
        Assert.That(SoiTransferAction.SubstepWindow(
                Phase.Coast, false, default, Planned, Depart, default, default,
                default, default, Deadline, default, default),
            Is.EqualTo((Depart, Deadline)));
    }

    [Test]
    public void Cruise_RunsFromTheSoiExitToTheMidcourseTime()
    {
        DateTime began = Exit.AddHours(5);
        var (start, end) = Window(Phase.Cruise, false, began);
        Assert.That((start, end), Is.EqualTo((began, Correct)));
        AssertRuns(start, end);
        Assert.That(Window(Phase.Cruise, false).start, Is.EqualTo(Exit));
    }

    [Test]
    public void MidcourseBurn_RunsToTheExpectedBurnEnd()
    {
        DateTime burnEnd = Correct.AddMinutes(3);
        var (start, end) = Window(Phase.Correct, true, Correct, burnEnd);
        Assert.That((start, end), Is.EqualTo((Correct, burnEnd)));
        AssertRuns(start, end);
    }

    [Test]
    public void Approach_RunsFromTheCorrectionToTheSoiEntry()
    {
        DateTime began = Correct.AddMinutes(3);
        var (start, end) = Window(Phase.Approach, false, began);
        Assert.That((start, end), Is.EqualTo((began, Arrive)));
        AssertRuns(start, end);
    }

    [Test]
    public void NearingCapture_RunsFromTheSoiEntryToTheNextWake()
    {
        DateTime entered = Arrive.AddHours(-2);
        DateTime periapsis = Arrive.AddHours(30);
        var (start, end) = Window(Phase.Capture, false, entered, wake: periapsis);
        Assert.That((start, end), Is.EqualTo((entered, periapsis)));
        AssertRuns(start, end);
    }

    [Test]
    public void CaptureBurn_RunsToTheExpectedBurnEnd()
    {
        DateTime burnStart = Arrive.AddHours(30);
        DateTime burnEnd = burnStart.AddMinutes(15);
        var (start, end) = Window(Phase.Capture, true, burnStart, burnEnd);
        Assert.That((start, end), Is.EqualTo((burnStart, burnEnd)));
        AssertRuns(start, end);
    }

    [Test]
    public void Burn_FuelShareWinsOverTime()
    {
        DateTime start = Depart;
        DateTime end = Depart.AddMinutes(20);
        Assert.That(Progress(start, start, end, 0.25), Is.EqualTo(0.25).Within(1e-12));
        Assert.That(Progress(start, end.AddHours(1), end, 0.0), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(Progress(start, start, end, 1.0), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(Progress(start, start, end, 1.4), Is.EqualTo(1.0));
        Assert.That(Progress(start, start, end, -0.2), Is.EqualTo(0.0));
        Assert.That(Progress(start, start, end, double.NaN), Is.EqualTo(0.0));
        // Fuel not yet measured: elapsed time toward the expected end.
        Assert.That(Progress(start, Mid(start, end), end, null), Is.EqualTo(0.5).Within(1e-9));
    }

    [Test]
    public void ZeroLengthOrInvertedStep_IsZeroBeforeAndOneAfter()
    {
        Assert.That(Progress(Depart, Depart.AddSeconds(-1), Depart), Is.EqualTo(0.0));
        Assert.That(Progress(Depart, Depart, Depart), Is.EqualTo(1.0));
        Assert.That(Progress(Depart, Depart.AddSeconds(1), Depart), Is.EqualTo(1.0));
        Assert.That(Progress(Depart, Depart.AddDays(-2), Depart.AddDays(-1)), Is.EqualTo(0.0));
        Assert.That(Progress(Depart, Depart, Depart.AddDays(-1)), Is.EqualTo(1.0));
    }

    [Test]
    public void UnknownTimes_UnplannedFailedAndFinished()
    {
        Assert.That(Progress(default, Depart, Arrive), Is.Null);
        Assert.That(Progress(Depart, Depart, default), Is.Null);
        Assert.That(Window(Phase.Capture, false, Arrive).end, Is.EqualTo(default(DateTime)), "no wake yet");
        Assert.That(SoiTransferAction.SubstepProgressFor(false, false, false, Depart, Depart, Arrive, null), Is.Null);
        Assert.That(SoiTransferAction.SubstepProgressFor(true, false, true, Depart, Depart, Arrive, 0.5), Is.Null);
        Assert.That(SoiTransferAction.SubstepProgressFor(true, true, true, Depart, Depart, Arrive, null), Is.Null);
        Assert.That(SoiTransferAction.SubstepProgressFor(true, true, false, default, Depart, default, null), Is.EqualTo(1.0));
    }

    [Test]
    public void NewOrder_HasNoStepBar()
    {
        Assert.That(new SoiTransferAction().TryGetSubstepProgress(Depart), Is.Null);
    }
}

/// <summary>The step bar travels through the order snapshot.</summary>
[TestFixture]
public class OrderSubstepProgressProjectionTests : ApiTestBase
{
    static void Set(SoiTransferAction action, string field, object value)
        => typeof(SoiTransferAction).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(action, value);

    [Test]
    public void PlannedTransfer_AwaitingWindow_ProjectsPhaseProgress()
    {
        var session = Connect();
        var ship = Entity.Create(session.FactionId);
        _game.Systems[0].AddEntity(ship, new List<BaseDataBlob>
        {
            new PositionDB { AbsolutePosition = new Vector3(1.5e11, 0, 0) },
            MassVolumeDB.NewFromMassAndRadius_m(10000, 10),
            new NameDB("Step Ship", session.FactionId, "Step Ship"),
            new ActionQueueDB(),
        });

        DateTime now = ship.StarSysDateTime;
        var planned = new SoiTransferAction();
        Set(planned, "_planned", true);
        Set(planned, "_plannedAt", now.AddDays(-1));
        Set(planned, "_departAt", now.AddDays(1));
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        queue.ActionList.Add(planned);
        queue.ActionList.Add(new SoiTransferAction());

        var orders = _projector.ProjectEntity(ship, session.FactionId).GetView<OrdersView>()!.Orders;
        Assert.That(orders, Has.Count.EqualTo(2));
        Assert.That(orders[0].PhaseText, Is.EqualTo("Awaiting window"));
        Assert.That(orders[0].PhaseProgress, Is.EqualTo(0.5).Within(1e-9));
        Assert.That(orders[1].PhaseText, Is.EqualTo(""));
        Assert.That(orders[1].PhaseProgress, Is.Null, "an unplanned transfer has no step bar");
    }
}
