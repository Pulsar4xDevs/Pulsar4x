using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// The round-dot slider (backlog item 28): mapping, clamping, int rounding and the ImGui-style
/// formats it must keep, plus a check that the client no longer draws the old block sliders.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class DotSliderMathTests
{
    [TestCase("Master Volume", "Master Volume")]
    [TestCase("Icon Size ##3", "Icon Size ")]
    [TestCase("Recruits###recruits-7", "Recruits")]
    [TestCase("###top", "")]
    [TestCase("##scalerPower", "")]
    public void VisibleLabel_DropsTheHiddenIdPart(string label, string expected)
    {
        Assert.That(DotSliderMath.VisibleLabel(label), Is.EqualTo(expected));
    }

    [Test]
    public void ValueAndPixel_MapBothWaysAcrossTheTrack()
    {
        Assert.That(DotSliderMath.ValueToPx(0, 0, 1, 100, 200), Is.EqualTo(100f));
        Assert.That(DotSliderMath.ValueToPx(0.5, 0, 1, 100, 200), Is.EqualTo(200f));
        Assert.That(DotSliderMath.ValueToPx(1, 0, 1, 100, 200), Is.EqualTo(300f));
        Assert.That(DotSliderMath.PxToValue(200, -10, 10, 100, 200), Is.EqualTo(0).Within(1e-9));
        Assert.That(DotSliderMath.PxToValue(250, 0, 2000, 100, 200), Is.EqualTo(1500).Within(1e-9));
    }

    [Test]
    public void OutOfRange_ValueSitsAtTheEnd_AndPointerPastTheEndIsClamped()
    {
        Assert.That(DotSliderMath.ValueToPx(5, 0, 1, 100, 200), Is.EqualTo(300f));
        Assert.That(DotSliderMath.ValueToPx(-5, 0, 1, 100, 200), Is.EqualTo(100f));
        Assert.That(DotSliderMath.PxToValue(-50, 1, 60, 100, 200), Is.EqualTo(1));
        Assert.That(DotSliderMath.PxToValue(999, 1, 60, 100, 200), Is.EqualTo(60));
    }

    [Test]
    public void ZeroWidthRange_DoesNotDivideByZero()
    {
        Assert.That(DotSliderMath.Ratio(3, 3, 3), Is.EqualTo(0));
        Assert.That(DotSliderMath.ValueToPx(3, 3, 3, 10, 50), Is.EqualTo(10f));
        Assert.That(DotSliderMath.PxToValue(40, 3, 3, 10, 50), Is.EqualTo(3));
    }

    [Test]
    public void ReversedRange_ClampsBetweenTheTwoEnds()
    {
        // DamageViewer's event slider can be 1..0 when there is a single event.
        Assert.That(DotSliderMath.ClampToRange(5, 1, 0), Is.EqualTo(1));
        Assert.That(DotSliderMath.RoundInt(-2, 1, 0), Is.EqualTo(0));
    }

    [TestCase(2.49, 0, 5, 2)]
    [TestCase(2.5, 0, 5, 3)]
    [TestCase(4.9, 0, 5, 5)]
    [TestCase(7.0, 0, 5, 5)]
    [TestCase(-1.0, 0, 5, 0)]
    [TestCase(-2.5, -10, 10, -2)]
    public void RoundInt_IsNearestWholeNumberInsideTheRange(double raw, int min, int max, int expected)
    {
        Assert.That(DotSliderMath.RoundInt(raw, min, max), Is.EqualTo(expected));
    }

    // ---- log track with step snapping (ship Battery Bank Mass: 25 to 5000 kg, step 25) ----

    [Test]
    public void LogTrack_EndsAreMinAndMax_AndTheMiddleIsTheGeometricMean()
    {
        Assert.That(DotSliderMath.LogPxToValue(100, 25, 5000, 100, 200), Is.EqualTo(25).Within(1e-9));
        Assert.That(DotSliderMath.LogPxToValue(300, 25, 5000, 100, 200), Is.EqualTo(5000).Within(1e-9));
        Assert.That(DotSliderMath.LogPxToValue(200, 25, 5000, 100, 200), Is.EqualTo(Math.Sqrt(25 * 5000)).Within(1e-9));
        Assert.That(DotSliderMath.LogPxToValue(-50, 25, 5000, 100, 200), Is.EqualTo(25).Within(1e-9));
        Assert.That(DotSliderMath.LogPxToValue(999, 25, 5000, 100, 200), Is.EqualTo(5000).Within(1e-9));

        Assert.That(DotSliderMath.LogValueToPx(25, 25, 5000, 100, 200), Is.EqualTo(100f));
        Assert.That(DotSliderMath.LogValueToPx(5000, 25, 5000, 100, 200), Is.EqualTo(300f).Within(1e-4));
        Assert.That(DotSliderMath.LogValueToPx(1, 25, 5000, 100, 200), Is.EqualTo(100f));
        Assert.That(DotSliderMath.LogValueToPx(9999, 25, 5000, 100, 200), Is.EqualTo(300f));
    }

    [Test]
    public void LogTrack_SnappedDragReachesBothEnds_RisesMonotonically_AndStaysOnTheStep()
    {
        Assert.That(DotSliderMath.SnapToStep(DotSliderMath.LogPxToValue(100, 25, 5000, 100, 200), 25, 25, 5000), Is.EqualTo(25));
        Assert.That(DotSliderMath.SnapToStep(DotSliderMath.LogPxToValue(300, 25, 5000, 100, 200), 25, 25, 5000), Is.EqualTo(5000));

        double last = double.MinValue;
        for (float x = 100; x <= 300; x += 0.25f)
        {
            double raw = DotSliderMath.LogPxToValue(x, 25, 5000, 100, 200);
            Assert.That(DotSliderMath.LogValueToPx(raw, 25, 5000, 100, 200), Is.EqualTo(x).Within(1e-3));
            double snapped = DotSliderMath.SnapToStep(raw, 25, 25, 5000);
            Assert.That(snapped, Is.GreaterThanOrEqualTo(last));
            Assert.That(snapped % 25, Is.EqualTo(0));
            Assert.That(snapped, Is.InRange(25, 5000));
            last = snapped;
        }
    }

    [TestCase(37.4, 25, 25, 5000, 25)]
    [TestCase(37.5, 25, 25, 5000, 50)]
    [TestCase(353.55, 25, 25, 5000, 350)]
    [TestCase(4990, 25, 25, 5000, 5000)]
    [TestCase(5100, 25, 25, 5000, 5000)]
    [TestCase(3, 25, 25, 5000, 25)]
    [TestCase(12.5, 0, 0, 100, 13)]
    [TestCase(12.4, 0, 0, 100, 12)]
    [TestCase(150, 0, 0, 100, 100)]
    [TestCase(33, 10, 25, 5000, 30)]
    public void SnapToStep_IsNearestMultipleOfTheStep_ThenClamped(double value, double step, double min, double max, double expected)
    {
        Assert.That(DotSliderMath.SnapToStep(value, step, min, max), Is.EqualTo(expected));
    }

    [TestCase(0, 100)]
    [TestCase(-10, 10)]
    public void LogTrack_FallsBackToLinear_WhenMinIsNotAboveZero(double min, double max)
    {
        for (float x = 90; x <= 310; x += 10)
            Assert.That(DotSliderMath.LogPxToValue(x, min, max, 100, 200), Is.EqualTo(DotSliderMath.PxToValue(x, min, max, 100, 200)));
        double mid = (min + max) / 2;
        Assert.That(DotSliderMath.LogRatio(mid, min, max), Is.EqualTo(0.5).Within(1e-12));
        Assert.That(DotSliderMath.LogValueToPx(mid, min, max, 100, 200), Is.EqualTo(DotSliderMath.ValueToPx(mid, min, max, 100, 200)));
    }

    [Test]
    public void LogTrack_ZeroWidthRange_DoesNotDivideByZero()
    {
        Assert.That(DotSliderMath.LogRatio(25, 25, 25), Is.EqualTo(0));
        Assert.That(DotSliderMath.LogPxToValue(200, 25, 25, 100, 200), Is.EqualTo(25));
        Assert.That(DotSliderMath.LogPxToValue(200, 25, 5000, 100, 0), Is.EqualTo(25));
    }

    // ---- decimal log track (Ideal Detection Wavelength 0.01 to 1e12 nm step 1; Tank Radius 0.5 to 62 m step 0.1) ----

    [Test]
    public void DecimalLogDrag_WithoutAStep_IsTheLogValue_AndTheDotStaysUnderThePointer()
    {
        // 0.01 .. 1e12 is 14 decades over 200 px.
        Assert.That(DotSliderMath.LogDragDouble(200, 0.01, 1e12, 0, 100, 200), Is.EqualTo(1e5).Within(1e-4));
        Assert.That(DotSliderMath.LogDragDouble(100 + 200 / 14f * 2, 0.01, 1e12, 0, 100, 200), Is.EqualTo(1).Within(1e-4));
        for (float x = 101; x < 300; x += 0.5f)
        {
            double v = DotSliderMath.LogDragDouble(x, 0.01, 1e12, 0, 100, 200);
            Assert.That(DotSliderMath.LogValueToPx(v, 0.01, 1e12, 100, 200), Is.EqualTo(x).Within(1e-3));
        }
    }

    // The time widget's "every x time" slider: 0.001 to 60 for seconds and longer units, 1 to 1000 ms.
    static readonly double[] SecondsLadder =
    {
        0.001, 0.002, 0.0025, 0.005, 0.01, 0.02, 0.025, 0.05, 0.1, 0.2, 0.25, 0.5,
        1, 2, 2.5, 5, 10, 20, 25, 50, 60,
    };
    static readonly double[] MillisecondLadder = { 1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000 };

    [Test]
    public void LadderDrag_EndsGiveMinAndMax_AndTheMiddleIsTheGeometricMean()
    {
        Assert.That(DotSliderMath.LadderDrag(100, 0.001, 60, false, 100, 80), Is.EqualTo(0.001));
        Assert.That(DotSliderMath.LadderDrag(-20, 0.001, 60, false, 100, 80), Is.EqualTo(0.001));
        Assert.That(DotSliderMath.LadderDrag(180, 0.001, 60, false, 100, 80), Is.EqualTo(60));
        Assert.That(DotSliderMath.LadderDrag(999, 0.001, 60, false, 100, 80), Is.EqualTo(60));
        Assert.That(DotSliderMath.LadderDrag(100, 1, 1000, true, 100, 80), Is.EqualTo(1));
        Assert.That(DotSliderMath.LadderDrag(180, 1, 1000, true, 100, 80), Is.EqualTo(1000));
        // The float min the time widget passes (0.001f is a little above 0.001) still comes back as itself.
        Assert.That((float)DotSliderMath.LadderDrag(100, 0.001f, 60f, false, 100, 80), Is.EqualTo(0.001f));

        // Unsnapped, the track middle is sqrt(min * max); snapped, it is the rung nearest to that.
        Assert.That(DotSliderMath.LogPxToValue(140, 0.001, 60, 100, 80), Is.EqualTo(Math.Sqrt(0.001 * 60)).Within(1e-12));
        Assert.That(DotSliderMath.LogPxToValue(140, 1, 1000, 100, 80), Is.EqualTo(Math.Sqrt(1000)).Within(1e-9));
        Assert.That(DotSliderMath.LadderDrag(140, 0.001, 60, false, 100, 80), Is.EqualTo(0.25)); // sqrt 0.06 = 0.245
        Assert.That(DotSliderMath.LadderDrag(140, 1, 1000, true, 100, 80), Is.EqualTo(25)); // sqrt 1000 = 31.6
    }

    [Test]
    public void LadderDrag_OnlyGivesLadderValues_RisesMonotonically_AndReachesEveryRung()
    {
        foreach (var (min, max, whole, ladder) in new[] { (0.001, 60.0, false, SecondsLadder), (1.0, 1000.0, true, MillisecondLadder) })
        {
            double last = double.MinValue;
            var seen = new System.Collections.Generic.HashSet<double>();
            for (int i = 0; i <= 1600; i++)
            {
                float x = 100 + i * 0.05f;
                double v = DotSliderMath.LadderDrag(x, min, max, whole, 100, 80);
                Assert.That(ladder, Does.Contain(v), "x " + x);
                Assert.That(v, Is.GreaterThanOrEqualTo(last), "x " + x);
                seen.Add(v);
                last = v;
            }
            Assert.That(seen, Is.EquivalentTo(ladder));
        }
    }

    [Test]
    public void SnapToLadder_LadderValuesSnapToThemselves_AndNearbyValuesSnapToTheCleanOne()
    {
        foreach (double v in SecondsLadder)
            Assert.That(DotSliderMath.SnapToLadder(v, 0.001, 60, false), Is.EqualTo(v));
        foreach (double v in MillisecondLadder)
            Assert.That(DotSliderMath.SnapToLadder(v, 1, 1000, true), Is.EqualTo(v));
        Assert.That(DotSliderMath.SnapToLadder(0.987, 0.001, 60, false), Is.EqualTo(1));
        Assert.That(DotSliderMath.SnapToLadder(1.034, 0.001, 60, false), Is.EqualTo(1));
        Assert.That(DotSliderMath.SnapToLadder(2.4, 1, 1000, true), Is.EqualTo(2)); // no 2.5 ms
        Assert.That(DotSliderMath.SnapToLadder(0.5, 1, 1000, true), Is.EqualTo(1));
        // Widened ends (the widget widens the range to hold a typed value) are rungs too.
        Assert.That(DotSliderMath.SnapToLadder(85, 0.001, 90, false), Is.EqualTo(90));
        Assert.That(DotSliderMath.SnapToLadder(0.00032, 0.0003, 60, false), Is.EqualTo(0.0003));
        Assert.That(DotSliderMath.LadderDrag(179.9f, 0.001, 90, false, 100, 80), Is.EqualTo(90));
        // No log range: only a clamp.
        Assert.That(DotSliderMath.SnapToLadder(0.987, 0, 60, false), Is.EqualTo(0.987));
    }

    [Test]
    public void LadderDrag_OneSecondHasAComfortablePixelSpan()
    {
        // On an 80 px track from 0.001 to 60 the stretch that gives 1.0 runs from sqrt 0.5 to
        // sqrt 2 (log10 2 = 0.301 of the 4.78 decades): 5.04 px. Every rung gets at least 3 px.
        int Span(double rung, float width)
        {
            int n = 0;
            for (int i = 0; i <= width * 100; i++)
                if (DotSliderMath.LadderDrag(100 + i * 0.01f, 0.001, 60, false, 100, width) == rung)
                    n++;
            return n;
        }
        Assert.That(Span(1, 80) * 0.01, Is.EqualTo(5.04).Within(0.05));
        foreach (double rung in SecondsLadder.Where(r => r > 0.001 && r < 50))
            Assert.That(Span(rung, 80) * 0.01, Is.GreaterThanOrEqualTo(3.0), "rung " + rung);
    }

    [Test]
    public void DecimalLogDrag_EndsGiveMinAndMaxExactly_EvenWhenNeitherIsOnTheStep()
    {
        // min 0.01 is not a multiple of step 1; max 61.97 is not a multiple of step 0.1.
        Assert.That(DotSliderMath.LogDragDouble(100, 0.01, 1e12, 1, 100, 200), Is.EqualTo(0.01));
        Assert.That(DotSliderMath.LogDragDouble(-50, 0.01, 1e12, 1, 100, 200), Is.EqualTo(0.01));
        Assert.That(DotSliderMath.LogDragDouble(300, 0.01, 1e12, 1, 100, 200), Is.EqualTo(1e12));
        Assert.That(DotSliderMath.LogDragDouble(100, 0.5, 61.97, 0.1, 100, 200), Is.EqualTo(0.5));
        Assert.That(DotSliderMath.LogDragDouble(300, 0.5, 61.97, 0.1, 100, 200), Is.EqualTo(61.97));
        Assert.That(DotSliderMath.LogDragDouble(999, 0.5, 61.97, 0.1, 100, 200), Is.EqualTo(61.97));
        // Just inside the right end, the last multiple of the step below max (or max by the clamp).
        Assert.That(DotSliderMath.LogDragDouble(299.99f, 0.5, 61.97, 0.1, 100, 200), Is.InRange(61.9, 61.97));
    }

    [Test]
    public void DecimalLogDrag_SnapsToMultiplesOfTheStep_StaysInRange_AndRisesMonotonically()
    {
        double last = double.MinValue;
        for (float x = 100; x <= 300; x += 0.25f)
        {
            double v = DotSliderMath.LogDragDouble(x, 0.01, 1e12, 1, 100, 200);
            Assert.That(v, Is.InRange(0.01, 1e12));
            Assert.That(v, Is.GreaterThanOrEqualTo(last));
            if (x > 100 && x < 300)
                Assert.That(v == 0.01 || v % 1 == 0, Is.True, "x " + x + " gave " + v);
            last = v;
        }

        last = double.MinValue;
        for (float x = 100; x <= 300; x += 0.25f)
        {
            double v = DotSliderMath.LogDragDouble(x, 0.5, 62, 0.1, 100, 200);
            Assert.That(v, Is.InRange(0.5, 62));
            Assert.That(v, Is.GreaterThanOrEqualTo(last));
            Assert.That(Math.Abs(v * 10 - Math.Round(v * 10)), Is.LessThan(1e-9), "x " + x + " gave " + v);
            last = v;
        }
    }

    [Test]
    public void DecimalLogDrag_BelowTheFirstStep_SnapsToMinOrTheStep()
    {
        // 0.01 .. 1e12 over 200 px: x 110 is about 0.05 (rounds to 0, clamped up to min),
        // x 140 about 6.3.
        Assert.That(DotSliderMath.LogDragDouble(110, 0.01, 1e12, 1, 100, 200), Is.EqualTo(0.01));
        Assert.That(DotSliderMath.LogDragDouble(140, 0.01, 1e12, 1, 100, 200), Is.EqualTo(6));
    }

    [TestCase(0, 100, 5)]
    [TestCase(-10, 10, 0.5)]
    [TestCase(0, 1, 0)]
    public void DecimalLogDrag_FallsBackToLinear_WhenMinIsNotAboveZero(double min, double max, double step)
    {
        for (float x = 90; x <= 310; x += 10)
        {
            double linear = DotSliderMath.PxToValue(x, min, max, 100, 200);
            double expected = step > 0 ? DotSliderMath.SnapToStep(linear, step, min, max) : linear;
            Assert.That(DotSliderMath.LogDragDouble(x, min, max, step, 100, 200), Is.EqualTo(expected).Within(1e-12), "x " + x);
        }
    }

    [Test]
    public void DecimalLogDrag_FallsBackToLinear_WhenMaxIsNotAboveMin_AndAZeroWidthTrackGivesMin()
    {
        Assert.That(DotSliderMath.LogDragDouble(200, 5, 5, 1, 100, 200), Is.EqualTo(5));
        Assert.That(DotSliderMath.LogDragDouble(200, 10, 1, 0, 100, 200), Is.EqualTo(5.5).Within(1e-12));
        Assert.That(DotSliderMath.LogDragDouble(200, 0.01, 1e12, 1, 100, 0), Is.EqualTo(0.01));
    }

    [TestCase(0.756, "%.2f", 0.76)]
    [TestCase(12.4, "%.0f px", 12.0)]
    [TestCase(1234.5678, "%.0f m/s", 1235.0)]
    [TestCase(12.3456, "%.3g", 12.3)]
    [TestCase(0.1234567, "%.3f", 0.123)]
    [TestCase(1.23456789, "%f", 1.234568)]
    public void RoundToFormat_KeepsWhatTheFormatShows(double raw, string format, double expected)
    {
        Assert.That(DotSliderMath.RoundToFormat(raw, format), Is.EqualTo(expected).Within(1e-9));
    }

    [TestCase("")]
    [TestCase("Spared No Expense")]
    [TestCase("42")]
    public void RoundToFormat_LeavesValueAlone_WhenFormatHasNoNumber(string format)
    {
        Assert.That(DotSliderMath.RoundToFormat(0.123456789, format), Is.EqualTo(0.123456789));
    }

    [TestCase(0.5, "%.2f", "0.50")]
    [TestCase(12, "%.0f px", "12 px")]
    [TestCase(1500, "%.0f m/s", "1500 m/s")]
    [TestCase(42, "%d", "42")]
    [TestCase(3, "", "")]
    [TestCase(3, "Spared No Expense", "Spared No Expense")]
    [TestCase(0.25, "%.0f%%", "0%")]
    [TestCase(1.5, "%.1f", "1.5")]
    [TestCase(1.5, "%f", "1.500000")]
    [TestCase(0.00123, "%.3g", "0.00123")]
    [TestCase(5, "%+d", "+5")]
    [TestCase(5, "%03d", "005")]
    public void Format_MatchesPrintfAsImGuiShowsIt(double value, string format, string expected)
    {
        Assert.That(DotSliderMath.Format(value, format), Is.EqualTo(expected));
    }

    [Test]
    public void EditText_IsTheNumberWithoutTheUnit()
    {
        Assert.That(DotSliderMath.EditText(12, "%.0f px", isInt: false), Is.EqualTo("12"));
        Assert.That(DotSliderMath.EditText(0.5, "%.2f", isInt: false), Is.EqualTo("0.50"));
        Assert.That(DotSliderMath.EditText(4, "Spared No Expense", isInt: true), Is.EqualTo("4"));
        Assert.That(DotSliderMath.EditText(0.125, "", isInt: false), Is.EqualTo("0.125"));
    }

    [TestCase("12", true, 12.0)]
    [TestCase(" -3.5 ", true, -3.5)]
    [TestCase("1e3", true, 1000.0)]
    [TestCase("", false, 0.0)]
    [TestCase("abc", false, 0.0)]
    [TestCase("NaN", false, 0.0)]
    [TestCase("Infinity", false, 0.0)]
    public void TryParseTyped_AcceptsPlainFigures(string text, bool ok, double expected)
    {
        Assert.That(DotSliderMath.TryParseTyped(text, out double value), Is.EqualTo(ok));
        Assert.That(value, Is.EqualTo(expected));
    }

    [Test]
    public void ApplyTyped_ClampsOnlyWithAlwaysClamp_AndRoundsForInts()
    {
        Assert.That(DotSliderMath.ApplyTyped(1.5, 0, 0.9, clamp: true, isInt: false), Is.EqualTo(0.9));
        Assert.That(DotSliderMath.ApplyTyped(1.5, 0, 0.9, clamp: false, isInt: false), Is.EqualTo(1.5));
        Assert.That(DotSliderMath.ApplyTyped(3.6, 0, 5, clamp: false, isInt: true), Is.EqualTo(4));
        Assert.That(DotSliderMath.ApplyTyped(1e12, 0, 5, clamp: false, isInt: true), Is.EqualTo(int.MaxValue));
    }

    [Test]
    public void Layout_LeavesARightSlotForTheValueText_AndInsetsByTheDotRadius()
    {
        var (left, right) = DotSliderMath.Layout(frameLeft: 10, frameWidth: 200, textWidth: 40, radius: 8, gap: 4);
        Assert.That(left, Is.EqualTo(18f));
        Assert.That(right, Is.EqualTo(10 + 200 - 44 - 8));

        var (noTextLeft, noTextRight) = DotSliderMath.Layout(10, 200, 0, 8, 4);
        Assert.That(noTextLeft, Is.EqualTo(18f));
        Assert.That(noTextRight, Is.EqualTo(202f));
    }

    [Test]
    public void Layout_TextSlotIsCappedAtHalf_AndTrackNeverInverts()
    {
        var (_, right) = DotSliderMath.Layout(0, 100, 500, 8, 4);
        Assert.That(right, Is.EqualTo(100 - 50 - 8));

        var (tinyLeft, tinyRight) = DotSliderMath.Layout(0, 10, 0, 8, 4);
        Assert.That(tinyRight, Is.GreaterThan(tinyLeft));
    }

    /// <summary>
    /// Every normal slider in the compiled client goes through DotSlider. The on/off Switch
    /// (a two-state toggle drawn on a SliderInt) is the one deliberate holdout.
    /// </summary>
    [Test]
    public void Client_NoLongerCallsImGuiBlockSliders()
    {
        string root = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", ".."));
        var dirs = new[] { "Pulsar4X.Client", "Pulsar4X.Client.Host" }
            .Select(d => Path.Combine(root, d))
            .Where(Directory.Exists)
            .ToList();
        if (dirs.Count == 0)
            Assert.Ignore("Client sources not found next to the test output.");

        var call = new Regex(@"ImGui\.Slider(Float|Int|Scalar|Double)\w*\(");
        var offenders = dirs
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                        && !f.Contains(Path.DirectorySeparatorChar + "Parked" + Path.DirectorySeparatorChar))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (file: f, line, n: i + 1)))
            .Where(x => call.IsMatch(x.line) && !x.line.TrimStart().StartsWith("//"))
            .Where(x => !(Path.GetFileName(x.file) == "Helpers.cs" && x.line.Contains("ImGui.SliderInt(label,ref intState, 0, 1")))
            .Select(x => $"{Path.GetFileName(x.file)}:{x.n}: {x.line.Trim()}")
            .ToList();

        Assert.That(offenders, Is.Empty);
    }
}
