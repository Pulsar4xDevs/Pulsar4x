using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client.Audio;

namespace Pulsar4X.Tests.Audio;

/// <summary>
/// Map animation sounds 1222: the procedural voices for drop pods (<see cref="DropPodSynth"/>), launches (<see cref="LaunchSynth"/>),
/// cargo planes (<see cref="CargoPlaneSynth"/>) and shuttles (<see cref="ShuttleSynth"/>), headless: bounded, finite, quiet until
/// asked, fading cleanly to idle, and sounding different in each phase.
/// </summary>
[TestFixture]
public class AnimationSynthTests
{
    const int Rate = AudioMixer.SampleRate;

    public static IEnumerable<TestCaseData> Voices()
    {
        yield return new TestCaseData((Func<AnimationSynth>)(() => Pod(1, 0, 0))).SetName("DropPod_Plasma");
        yield return new TestCaseData((Func<AnimationSynth>)(() => Pod(0, 1, 0))).SetName("DropPod_Chute");
        yield return new TestCaseData((Func<AnimationSynth>)(() => Pod(0, 0, 1))).SetName("DropPod_Retro");
        yield return new TestCaseData((Func<AnimationSynth>)(() => Launch(1, 1))).SetName("Launch_InAir");
        yield return new TestCaseData((Func<AnimationSynth>)(() => Launch(1, 0))).SetName("Launch_Vacuum");
        yield return new TestCaseData((Func<AnimationSynth>)(() => Planes(3))).SetName("CargoPlanes");
        yield return new TestCaseData((Func<AnimationSynth>)(() => Shuttles(4))).SetName("Shuttles");
    }

    static DropPodSynth Pod(double heat, double chute, double retro)
    {
        var s = new DropPodSynth();
        s.SetState(heat, chute, retro);
        return s;
    }

    static LaunchSynth Launch(double thrust, double air)
    {
        var s = new LaunchSynth();
        s.SetState(thrust, air);
        return s;
    }

    static CargoPlaneSynth Planes(double planes)
    {
        var s = new CargoPlaneSynth();
        s.SetPlanes(planes);
        return s;
    }

    static ShuttleSynth Shuttles(double shuttles)
    {
        var s = new ShuttleSynth();
        s.SetShuttles(shuttles);
        return s;
    }

    static float[] Render(IAudioVoice voice, double seconds)
    {
        var buffer = new float[(int)(seconds * Rate)];
        // In device-sized pieces, as SDL asks.
        for (int at = 0; at < buffer.Length; at += 1024)
            voice.MixInto(buffer.AsSpan(at, Math.Min(1024, buffer.Length - at)), Rate);
        return buffer;
    }

    static float[] Playing(AnimationSynth voice, double seconds = 2)
    {
        voice.SetGain(1);
        Render(voice, 0.5); // past the glides
        return Render(voice, seconds);
    }

    static double Rms(float[] x) => Math.Sqrt(x.Average(v => (double)v * v));

    static double Rms(float[] x, int from, int count) => Math.Sqrt(x.Skip(from).Take(count).Average(v => (double)v * v));

    /// <summary>Zero crossings a second: a rough brightness (higher is brighter).</summary>
    static double CrossingsPerSecond(float[] x)
    {
        int n = 0;
        for (int i = 1; i < x.Length; i++)
            if (x[i - 1] < 0 != x[i] < 0)
                n++;
        return n * (double)Rate / x.Length;
    }

    /// <summary>Peak over RMS: high for pops and bursts.</summary>
    static double Crest(float[] x) => x.Max(v => Math.Abs(v)) / Rms(x);

    /// <summary>
    /// How impulsive the sound is: the kurtosis of its sample-to-sample change, which pops and crackle push far above the 3 of a
    /// smooth noise (the low rumble barely moves sample to sample, so it does not hide them).
    /// </summary>
    static double Impulsiveness(float[] x)
    {
        var d = new double[x.Length - 1];
        for (int i = 1; i < x.Length; i++)
            d[i - 1] = x[i] - x[i - 1];
        double mean = d.Average();
        double m2 = d.Average(v => (v - mean) * (v - mean));
        double m4 = d.Average(v => Math.Pow(v - mean, 4));
        return m4 / (m2 * m2);
    }

    /// <summary>The share of the sound's RMS left under <paramref name="hz"/> (two one-pole low-passes): near 1 for a low sound.</summary>
    static double LowShare(float[] x, double hz)
    {
        double a = 1 - Math.Exp(-2 * Math.PI * hz / Rate), l1 = 0, l2 = 0, low = 0;
        foreach (var v in x)
        {
            l1 += a * (v - l1);
            l2 += a * (l1 - l2);
            low += l2 * l2;
        }
        return Math.Sqrt(low / x.Length) / Rms(x);
    }

    [TestCaseSource(nameof(Voices))]
    public void Quiet_UntilAsked_RendersNothing(Func<AnimationSynth> make)
    {
        var voice = make();
        Assert.That(voice.IsActive, Is.False);
        Assert.That(Render(voice, 0.1).All(x => x == 0), Is.True);
    }

    [TestCaseSource(nameof(Voices))]
    public void Playing_IsAudible_Finite_AndWithinFullScale(Func<AnimationSynth> make)
    {
        var voice = make();
        var x = Playing(voice);
        Assert.That(voice.IsActive, Is.True);
        Assert.That(x.All(float.IsFinite), Is.True);
        Assert.That(x.All(v => v >= -1 && v <= 1), Is.True);
        Assert.That(Rms(x), Is.GreaterThan(0.01), "audible");
    }

    [TestCaseSource(nameof(Voices))]
    public void GainZero_FadesOutInAboutHalfASecond_ThenGoesIdle(Func<AnimationSynth> make)
    {
        var voice = make();
        Playing(voice, 0.2);
        voice.SetGain(0);
        var fade = Render(voice, 0.3);
        Assert.That(Rms(fade, 0, 480), Is.GreaterThan(Rms(fade, fade.Length - 480, 480)), "fading, not cut");
        Assert.That(voice.IsActive, Is.True, "still fading at 0.3 s");
        Render(voice, 0.4);
        Assert.That(voice.IsActive, Is.False, "idle by 0.7 s: the device may pause");
        Assert.That(Render(voice, 0.1).All(v => v == 0), Is.True, "nothing synthesized once idle");
    }

    [TestCaseSource(nameof(Voices))]
    public void SameSeed_SameSound(Func<AnimationSynth> make)
    {
        Assert.That(Playing(make(), 0.2), Is.EqualTo(Playing(make(), 0.2)));
    }

    [Test]
    public void NaNTargets_AreSilence_NotNaN()
    {
        var pod = new DropPodSynth();
        pod.SetState(double.NaN, double.PositiveInfinity, double.NaN);
        pod.SetGain(double.NaN);
        Assert.That(pod.IsActive, Is.False);
        var launch = new LaunchSynth();
        launch.SetState(double.NaN, double.NaN);
        launch.SetGain(1);
        Assert.That(Render(launch, 0.2).All(float.IsFinite), Is.True);
        var planes = new CargoPlaneSynth();
        planes.SetPlanes(double.NaN);
        planes.SetGain(1);
        Assert.That(Render(planes, 0.2).All(v => v == 0), Is.True, "no planes: nothing");
    }

    // ---- drop pod: each phase its own sound ----

    [Test]
    public void DropPod_PeakHeating_IsCracklyAndBrighterThanEarlyHeating()
    {
        var peak = Playing(Pod(1, 0, 0));
        var early = Playing(Pod(0.3, 0, 0));
        Assert.That(Rms(peak), Is.GreaterThan(1.5 * Rms(early)), "louder at peak heating");
        Assert.That(CrossingsPerSecond(peak), Is.GreaterThan(CrossingsPerSecond(early)), "brighter at peak heating");
        Assert.That(Impulsiveness(peak), Is.GreaterThan(1.25 * Impulsiveness(Playing(Pod(0, 0, 1)))), "ionized crackle pops out of the rush");
    }

    [Test]
    public void DropPod_ChuteHiss_IsBrighter_RetroBurn_IsDeeper_ThanThePlasma()
    {
        double plasma = CrossingsPerSecond(Playing(Pod(1, 0, 0)));
        double chute = CrossingsPerSecond(Playing(Pod(0, 1, 0)));
        double retro = CrossingsPerSecond(Playing(Pod(0, 0, 1)));
        Assert.That(chute, Is.GreaterThan(plasma), $"chute {chute:F0}/s vs plasma {plasma:F0}/s");
        Assert.That(retro, Is.LessThan(plasma), $"retro {retro:F0}/s vs plasma {plasma:F0}/s");
    }

    [Test]
    public void DropPod_ChuteFlutters()
    {
        var x = Playing(Pod(0, 1, 0));
        // RMS in 10 ms windows: the canopy's flutter moves it a lot more than a steady hiss would.
        var windows = Enumerable.Range(0, x.Length / 480).Select(w => Rms(x, w * 480, 480)).ToList();
        double mean = windows.Average();
        double spread = Math.Sqrt(windows.Average(v => (v - mean) * (v - mean)));
        Assert.That(spread / mean, Is.GreaterThan(0.2));
    }

    [Test]
    public void DropPod_TouchdownThump_IsLowShortAndPlaysWithoutTheRest()
    {
        var pod = new DropPodSynth();
        pod.Trigger(1);
        Assert.That(pod.IsActive, Is.True, "a one-shot keeps the device running");
        var x = Render(pod, 1.1);
        Assert.That(x.All(v => float.IsFinite(v) && v >= -1 && v <= 1), Is.True);
        Assert.That(Rms(x, 0, 4800), Is.GreaterThan(0.1), "a thump");
        Assert.That(Rms(x, 0, 4800), Is.GreaterThan(20 * Rms(x, 43200, 4800)), "short: decayed by the end");
        Assert.That(LowShare(x.Take(9600).ToArray(), 200), Is.GreaterThan(0.7), "low");
        Assert.That(pod.IsActive, Is.False, "done after a second");
    }

    // ---- launch ----

    [Test]
    public void Launch_ThinsOutAsItClimbsIntoVacuum()
    {
        var pad = Playing(Launch(1, 1));
        var vacuum = Playing(Launch(1, 0));
        Assert.That(Rms(pad), Is.GreaterThan(1.8 * Rms(vacuum)), "the roar fades with the air");
        Assert.That(Impulsiveness(pad), Is.GreaterThan(1.25 * Impulsiveness(vacuum)), "crackle only in air");
    }

    [Test]
    public void Launch_EnginesCut_IsSilent_ButIgnitionBooms()
    {
        Assert.That(Rms(Playing(Launch(0, 1))), Is.EqualTo(0), "coasting: nothing");
        var launch = new LaunchSynth();
        launch.Trigger(1);
        var x = Render(launch, 1.7);
        Assert.That(Rms(x, 0, 9600), Is.GreaterThan(0.15), "a punchy boom");
        Assert.That(LowShare(x.Take(24000).ToArray(), 150), Is.GreaterThan(0.7), "deep");
        Assert.That(launch.IsActive, Is.False);
    }

    // ---- planes and shuttles ----

    [Test]
    public void CargoPlanes_MorePlanes_Louder_LevellingOff()
    {
        double one = Rms(Playing(Planes(1))), three = Rms(Playing(Planes(3))), six = Rms(Playing(Planes(6)));
        Assert.That(three, Is.GreaterThan(1.2 * one));
        Assert.That(six, Is.LessThan(1.3 * three), "levels off");
        Assert.That(CargoPlaneSynth.CountLevel(0), Is.EqualTo(0));
        Assert.That(CargoPlaneSynth.CountLevel(100), Is.LessThanOrEqualTo(1));
    }

    [Test]
    public void Shuttles_PurrInBursts_MoreOftenWithMoreShuttles()
    {
        var x = Playing(Shuttles(4));
        Assert.That(Crest(x), Is.GreaterThan(3), "RCS bursts stand out of the hum");
        Assert.That(ShuttleSynth.BurstsPerSecond(1), Is.LessThan(ShuttleSynth.BurstsPerSecond(4)));
        Assert.That(ShuttleSynth.BurstsPerSecond(100), Is.EqualTo(ShuttleSynth.MaxBurstsPerSecond));
        Assert.That(ShuttleSynth.BurstsPerSecond(0), Is.EqualTo(0));
    }
}
