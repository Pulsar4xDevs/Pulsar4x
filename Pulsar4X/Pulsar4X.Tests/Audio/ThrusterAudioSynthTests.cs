using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Audio;

namespace Pulsar4X.Tests.Audio;

/// <summary>The procedural main-thruster sound (<see cref="ThrusterSynth"/>): bounded, deterministic, click-free fades, and
/// shaped by its <see cref="ThrusterSoundProfile"/>. No audio device: the samples are rendered into arrays.</summary>
[TestFixture]
public class ThrusterAudioSynthTests
{
    const int Rate = AudioMixer.SampleRate;

    static float[] Render(ThrusterSynth synth, double seconds)
    {
        var buffer = new float[(int)(seconds * Rate)];
        // In SDL-sized pieces, as the device asks.
        for (int i = 0; i < buffer.Length; i += 1024)
            synth.MixInto(buffer.AsSpan(i, Math.Min(1024, buffer.Length - i)), Rate);
        return buffer;
    }

    static float[] Playing(ThrusterSoundProfile profile, double throttle = 1, double seconds = 2, uint seed = 1)
    {
        var synth = new ThrusterSynth(profile, seed);
        synth.SetTarget(throttle, 1);
        Render(synth, 0.6); // past the fade-in and throttle glide
        return Render(synth, seconds);
    }

    static double Rms(float[] s) => Math.Sqrt(s.Average(x => (double)x * x));

    // Mean size of one sample's step: higher for a brighter sound.
    static double Brightness(float[] s)
    {
        double sum = 0;
        for (int i = 1; i < s.Length; i++)
            sum += Math.Abs(s[i] - s[i - 1]);
        return sum / (s.Length - 1) / Rms(s);
    }

    static int ZeroCrossings(float[] s)
    {
        int n = 0;
        for (int i = 1; i < s.Length; i++)
            if (s[i - 1] < 0 != s[i] < 0)
                n++;
        return n;
    }

    [Test]
    public void Default_IsBounded_Finite_AndAudible()
    {
        var s = Playing(ThrusterSoundProfile.Default);
        Assert.That(s.All(float.IsFinite), Is.True);
        Assert.That(s.Max(Math.Abs), Is.LessThanOrEqualTo(1f));
        Assert.That(Rms(s), Is.GreaterThan(0.05), "a burn at full throttle is heard");
    }

    [Test]
    public void ExtremeAndNaNProfiles_StayBoundedAndFinite()
    {
        var wild = new ThrusterSoundProfile
        {
            RumbleHz = 1e9, RumbleLevel = 50, HissLevel = double.NaN, HissCutoffHz = double.PositiveInfinity, ToneHz = 1e6,
            ToneLevel = 9, PitchByThrottle = -3, GainByThrottle = 7, Flicker = 4, FlickerHz = 0, Crackle = 1, Gain = 100,
        };
        foreach (double throttle in new[] { 0.0, 0.3, 1.0 })
        {
            var s = Playing(wild, throttle, seconds: 1);
            Assert.That(s.All(float.IsFinite), Is.True, $"throttle {throttle}");
            Assert.That(s.Max(Math.Abs), Is.LessThanOrEqualTo(1f), $"throttle {throttle}");
        }
    }

    [Test]
    public void SameSeed_SameSamples_OtherSeed_Differs()
    {
        var a = Playing(ThrusterSoundProfile.Default, seed: 42, seconds: 0.5);
        var b = Playing(ThrusterSoundProfile.Default, seed: 42, seconds: 0.5);
        var c = Playing(ThrusterSoundProfile.Default, seed: 43, seconds: 0.5);
        Assert.That(b, Is.EqualTo(a));
        Assert.That(c, Is.Not.EqualTo(a));
    }

    [Test]
    public void NoTarget_IsSilent_AndInactive()
    {
        var synth = new ThrusterSynth(ThrusterSoundProfile.Default);
        Assert.That(synth.IsActive, Is.False);
        var s = Render(synth, 0.1);
        Assert.That(s.All(x => x == 0), Is.True);
    }

    [Test]
    public void BurnStartAndStop_FadeSmoothly_ThenGoQuiet()
    {
        var synth = new ThrusterSynth(ThrusterSoundProfile.Default);
        synth.SetTarget(1, 1);
        Assert.That(synth.IsActive, Is.True, "active as soon as a burn is asked for");

        // Fade in: the loudness rises a little per 5 ms piece, never at once.
        double last = 0;
        for (int i = 0; i < 100; i++)
        {
            Render(synth, 0.005);
            double g = synth.CurrentGain;
            Assert.That(g, Is.GreaterThanOrEqualTo(last));
            Assert.That(g - last, Is.LessThan(0.1), "no jump in loudness");
            last = g;
        }
        Assert.That(last, Is.GreaterThan(0.99));

        // Fade out, the same way down, then nothing (within 0.6 s).
        synth.SetTarget(1, 0);
        for (int i = 0; i < 120; i++)
        {
            Render(synth, 0.005);
            double g = synth.CurrentGain;
            Assert.That(g, Is.LessThanOrEqualTo(last));
            Assert.That(last - g, Is.LessThan(0.1), "no jump in loudness");
            last = g;
        }
        Assert.That(synth.IsActive, Is.False, "quiet after the fade");
        Assert.That(Render(synth, 0.05).All(x => x == 0), Is.True);
    }

    [Test]
    public void FirstSamplesOfABurn_AreNearSilent()
    {
        var synth = new ThrusterSynth(ThrusterSoundProfile.Default);
        synth.SetTarget(1, 1);
        var s = Render(synth, 0.001); // 48 samples
        Assert.That(s.Max(Math.Abs), Is.LessThan(0.02), "the burn fades in instead of clicking on");
    }

    [Test]
    public void HigherHissCutoff_SoundsBrighter()
    {
        var dull = Playing(new ThrusterSoundProfile { RumbleLevel = 0, HissLevel = 1, HissCutoffHz = 300, Flicker = 0 });
        var bright = Playing(new ThrusterSoundProfile { RumbleLevel = 0, HissLevel = 1, HissCutoffHz = 8000, Flicker = 0 });
        Assert.That(Brightness(bright), Is.GreaterThan(2 * Brightness(dull)));
    }

    [Test]
    public void RumbleHz_SetsHowDeepTheRumbleIs()
    {
        var deep = Playing(new ThrusterSoundProfile { RumbleHz = 25, RumbleLevel = 1, HissLevel = 0, Flicker = 0 });
        var higher = Playing(new ThrusterSoundProfile { RumbleHz = 120, RumbleLevel = 1, HissLevel = 0, Flicker = 0 });
        Assert.That(ZeroCrossings(higher), Is.GreaterThan(2 * ZeroCrossings(deep)));
    }

    [Test]
    public void Tone_IsAtToneHz_AndDropsWithThrottle()
    {
        var tone = new ThrusterSoundProfile { RumbleLevel = 0, HissLevel = 0, ToneHz = 180, ToneLevel = 1, Flicker = 0, PitchByThrottle = 0.5 };
        // A sine crosses zero twice a cycle: about 2 × 180 a second at full throttle.
        Assert.That(ZeroCrossings(Playing(tone, seconds: 1)), Is.EqualTo(360).Within(4));
        // At half throttle the pitch is 1 − 0.5·0.5 = 0.75 of full.
        Assert.That(ZeroCrossings(Playing(tone, throttle: 0.5, seconds: 1)), Is.EqualTo(270).Within(4));
    }

    [Test]
    public void Gain_AndLowThrottle_AreQuieter()
    {
        var full = Rms(Playing(ThrusterSoundProfile.Default with { Flicker = 0 }));
        var halfGain = Rms(Playing(ThrusterSoundProfile.Default with { Flicker = 0, Gain = 0.5 }));
        var lowThrottle = Rms(Playing(ThrusterSoundProfile.Default with { Flicker = 0, GainByThrottle = 0.8 }, throttle: 0.1));
        Assert.That(halfGain, Is.LessThan(0.75 * full));
        Assert.That(lowThrottle, Is.LessThan(0.5 * full));
    }

    [Test]
    public void Flicker_MakesTheLoudnessWaver()
    {
        static double Waver(float[] s)
        {
            // RMS over 20 ms windows; the spread of those is the waver.
            var windows = Enumerable.Range(0, s.Length / 960).Select(w => Rms(s.Skip(w * 960).Take(960).ToArray())).ToArray();
            double mean = windows.Average();
            return Math.Sqrt(windows.Average(x => (x - mean) * (x - mean))) / mean;
        }
        var steady = Playing(ThrusterSoundProfile.Default with { Flicker = 0 }, seconds: 3);
        var flickery = Playing(ThrusterSoundProfile.Default with { Flicker = 0.9, FlickerHz = 4 }, seconds: 3);
        Assert.That(Waver(flickery), Is.GreaterThan(1.5 * Waver(steady)));
    }

    [Test]
    public void Crackle_AddsSharpPops_DefaultHasNone()
    {
        static double PeakToRms(float[] s) => s.Max(Math.Abs) / Rms(s);
        var smooth = Playing(ThrusterSoundProfile.Default with { Flicker = 0 });
        var crackly = Playing(ThrusterSoundProfile.Default with { Flicker = 0, Crackle = 1, RumbleLevel = 0.2, HissLevel = 0.1 });
        Assert.That(ThrusterSoundProfile.Default.Crackle, Is.EqualTo(0));
        Assert.That(PeakToRms(crackly), Is.GreaterThan(PeakToRms(smooth)));
    }
}
