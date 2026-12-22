using System;
using NUnit.Framework;
using Pulsar4X.Movement;
using Phase = Pulsar4X.Movement.SoiTransferAction.Phase;

namespace Pulsar4X.Tests;

/// <summary>Transfer order bar and step label. Pure helpers, no game.</summary>
[TestFixture]
public class TransferOrderProgressTests
{
    static readonly DateTime Planned = new(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly DateTime Depart = Planned.AddDays(10);
    static readonly DateTime Arrive = Depart.AddDays(100);
    static DateTime End => SoiTransferAction.PlannedEnd(Depart, Arrive);

    static double? Progress(DateTime now, DateTime captureBurnEnd = default)
        => SoiTransferAction.ProgressFor(true, false, false, Planned, now, End, captureBurnEnd);

    [Test]
    public void PlannedEnd_IsArrivalPlusAllowance()
    {
        // 2% of a 100-day trip is 2 days, the cap.
        Assert.That(End, Is.EqualTo(Arrive.AddDays(2)));
        // A short trip still gets ten minutes.
        Assert.That(SoiTransferAction.PlannedEnd(Depart, Depart.AddHours(1)), Is.EqualTo(Depart.AddHours(1).AddMinutes(10)));
        Assert.That(SoiTransferAction.PlannedEnd(Depart, default), Is.EqualTo(default(DateTime)));
    }

    [Test]
    public void Progress_RunsFromTheWaitToTheCaptureBurn()
    {
        double total = (End - Planned).TotalSeconds;
        Assert.That(Progress(Planned), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(Progress(Depart), Is.EqualTo((Depart - Planned).TotalSeconds / total).Within(1e-9));
        Assert.That(Progress(Depart.AddDays(50)), Is.EqualTo((Depart.AddDays(50) - Planned).TotalSeconds / total).Within(1e-9));
        Assert.That(Progress(Arrive), Is.LessThan(1.0));
    }

    [Test]
    public void Progress_ClampsBeforeStartAndNeverReachesOneUnfinished()
    {
        Assert.That(Progress(Planned.AddDays(-5)), Is.EqualTo(0.0));
        double? late = Progress(End.AddDays(30));
        Assert.That(late, Is.LessThan(1.0));
        Assert.That(late, Is.GreaterThan(0.999));
        Assert.That(Progress(End.AddDays(31)), Is.GreaterThan(late));
    }

    [Test]
    public void Progress_RunningCaptureBurn_EndsAtTheBurnEnd()
    {
        DateTime burnStart = Arrive.AddHours(3);
        DateTime burnEnd = burnStart.AddMinutes(20);
        double expected = (burnStart - Planned).TotalSeconds / (burnEnd - Planned).TotalSeconds;
        Assert.That(Progress(burnStart, burnEnd), Is.EqualTo(expected).Within(1e-9));
        Assert.That(Progress(burnStart, burnEnd), Is.GreaterThan(Progress(burnStart)));
        Assert.That(Progress(burnEnd.AddMinutes(5), burnEnd), Is.LessThan(1.0));
    }

    [Test]
    public void Progress_UnplannedFailedAndFinished()
    {
        Assert.That(SoiTransferAction.ProgressFor(false, false, false, default, Depart, default, default), Is.Null);
        Assert.That(SoiTransferAction.ProgressFor(true, false, false, default, Depart, End, default), Is.Null);
        Assert.That(SoiTransferAction.ProgressFor(true, false, false, Planned, Depart, Planned, default), Is.Null);
        Assert.That(SoiTransferAction.ProgressFor(true, true, true, Planned, Depart, End, default), Is.Null);
        Assert.That(SoiTransferAction.ProgressFor(true, true, false, Planned, Depart, End, default), Is.EqualTo(1.0));
        Assert.That(SoiTransferAction.ProgressFor(false, true, false, default, Depart, default, default), Is.EqualTo(1.0));
    }

    [Test]
    public void NewOrder_HasNoBarAndNoStep()
    {
        var order = new SoiTransferAction();
        Assert.That(order.TryGetProgress(Depart), Is.Null);
        Assert.That(order.SubstepText, Is.EqualTo(""));
    }

    [TestCase("Depart", false, "Awaiting window")]
    [TestCase("Depart", true, "Injection burn")]
    [TestCase("Escape", false, "Leaving SOI")]
    [TestCase("Coast", false, "Coasting")]
    [TestCase("Cruise", false, "Cruise")]
    [TestCase("Correct", true, "Midcourse burn")]
    [TestCase("Approach", false, "Approach")]
    [TestCase("Capture", false, "Nearing capture")]
    [TestCase("Capture", true, "Capture burn")]
    public void StepLabel_PerPhase(string phaseName, bool burning, string expected)
    {
        var phase = Enum.Parse<Phase>(phaseName);
        string label = SoiTransferAction.SubstepLabel(phase, true, false, false, burning);
        Assert.That(label, Is.EqualTo(expected));
        Assert.That(label.Length, Is.LessThanOrEqualTo(16), "must fit under the name in a narrow column");
    }

    [Test]
    public void StepLabel_UnplannedFinishedFailed()
    {
        Assert.That(SoiTransferAction.SubstepLabel(Phase.Depart, false, false, false, false), Is.EqualTo(""));
        Assert.That(SoiTransferAction.SubstepLabel(Phase.Capture, true, true, false, false), Is.EqualTo("Arrived"));
        Assert.That(SoiTransferAction.SubstepLabel(Phase.Capture, true, true, true, false), Is.EqualTo("Failed"));
    }
}
