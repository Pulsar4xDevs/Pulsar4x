using System;
using NUnit.Framework;
using Pulsar4X.Client.Audio;

namespace Pulsar4X.Tests.Audio;

/// <summary>When the main-thruster sound plays (<see cref="ThrusterAudioGate"/>): only for a focused, burning ship, zoomed
/// in, with the clock running at no more than a game minute a second and the sound on. Anything else is silent, which
/// lets the device pause.</summary>
[TestFixture]
public class ThrusterAudioGateTests
{
    // Everything right: audio on, clock running at 1 s/s, a focused ship burning at 80% and big on screen.
    static readonly ThrusterAudioInputs Playing = new(
        AudioEnabled: true, MasterVolume: 1, EffectsVolume: 0.9f, ClockRunning: true, GameSecondsPerRealSecond: 1,
        HasFocusedShip: true, Burning: true, Throttle: 0.8, ShipSizePx: 200);

    [Test]
    public void AllConditionsMet_Plays_AtFullLoudness_AndThrottle()
    {
        var d = ThrusterAudioGate.Decide(Playing);
        Assert.That(d.Synthesize, Is.True);
        Assert.That(d.Gain, Is.EqualTo(1));
        Assert.That(d.Throttle, Is.EqualTo(0.8));
    }

    static readonly (string why, ThrusterAudioInputs inputs)[] SilentCases =
    {
        ("muted", Playing with { AudioEnabled = false }),
        ("master volume 0", Playing with { MasterVolume = 0 }),
        ("effects volume 0", Playing with { EffectsVolume = 0 }),
        ("volume NaN", Playing with { MasterVolume = float.NaN }),
        ("paused", Playing with { ClockRunning = false }),
        ("fast time-warp", Playing with { GameSecondsPerRealSecond = 61 }),
        ("an hour a second", Playing with { GameSecondsPerRealSecond = 3600 }),
        ("unknown clock rate", Playing with { GameSecondsPerRealSecond = double.NaN }),
        ("no focused ship", Playing with { HasFocusedShip = false }),
        ("not burning", Playing with { Burning = false }),
        ("throttle 0", Playing with { Throttle = 0 }),
        ("zoomed out", Playing with { ShipSizePx = 2 }),
        ("at the silent edge", Playing with { ShipSizePx = ThrusterAudioGate.SilentAtPx }),
        ("size NaN", Playing with { ShipSizePx = double.NaN }),
    };

    [TestCaseSource(nameof(SilentCases))]
    public void AnyConditionUnmet_IsSilent_NoSynthesis((string why, ThrusterAudioInputs inputs) c)
    {
        var d = ThrusterAudioGate.Decide(c.inputs);
        Assert.That(d, Is.EqualTo(ThrusterAudioDecision.Silent), c.why);
        Assert.That(d.Synthesize, Is.False, c.why);
        Assert.That(d.Gain, Is.EqualTo(0), c.why);
    }

    [Test]
    public void TimeWarp_UpToAGameMinuteASecond_Plays()
    {
        Assert.That(ThrusterAudioGate.Decide(Playing with { GameSecondsPerRealSecond = 60 }).Synthesize, Is.True);
        Assert.That(ThrusterAudioGate.Decide(Playing with { GameSecondsPerRealSecond = 0.1 }).Synthesize, Is.True);
    }

    [Test]
    public void ZoomFade_IsZeroFar_OneClose_AndSmoothlyMonotonicBetween()
    {
        Assert.That(ThrusterAudioGate.ZoomFade(0), Is.EqualTo(0));
        Assert.That(ThrusterAudioGate.ZoomFade(ThrusterAudioGate.SilentAtPx), Is.EqualTo(0));
        Assert.That(ThrusterAudioGate.ZoomFade(ThrusterAudioGate.FullAtPx), Is.EqualTo(1));
        Assert.That(ThrusterAudioGate.ZoomFade(1e9), Is.EqualTo(1));

        // Zoom in by 1% steps from well out to well in: the fade never falls and never jumps.
        double last = 0;
        for (double px = 1; px < 500; px *= 1.01)
        {
            double f = ThrusterAudioGate.ZoomFade(px);
            Assert.That(f, Is.InRange(0, 1));
            Assert.That(f, Is.GreaterThanOrEqualTo(last), $"at {px:F1} px");
            Assert.That(f - last, Is.LessThan(0.02), $"at {px:F1} px");
            last = f;
        }
    }

    [Test]
    public void PartlyZoomedIn_PlaysQuieter()
    {
        double mid = Math.Sqrt(ThrusterAudioGate.SilentAtPx * ThrusterAudioGate.FullAtPx);
        var d = ThrusterAudioGate.Decide(Playing with { ShipSizePx = mid });
        Assert.That(d.Synthesize, Is.True);
        Assert.That(d.Gain, Is.EqualTo(0.5).Within(1e-9), "half way on the log scale is half loud");
    }
}
