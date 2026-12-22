using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Audio;

namespace Pulsar4X.Tests.Audio;

/// <summary>The <see cref="AudioMixer"/> with a thruster voice, no device: volumes and mute, bounded output, and when the
/// device may pause (<see cref="AudioMixer.AnyActive"/>).</summary>
[TestFixture]
public class ThrusterAudioMixerTests
{
    static (AudioMixer mixer, ThrusterSynth synth) Burning()
    {
        var mixer = new AudioMixer();
        var synth = new ThrusterSynth(ThrusterSoundProfile.Default);
        mixer.Add(synth);
        synth.SetTarget(1, 1);
        return (mixer, synth);
    }

    static float[] Mix(AudioMixer mixer, int samples = 4800)
    {
        var buffer = new float[samples];
        mixer.Mix(buffer);
        return buffer;
    }

    [Test]
    public void NoVoicePlaying_DeviceMayPause()
    {
        var mixer = new AudioMixer();
        mixer.Add(new ThrusterSynth(ThrusterSoundProfile.Default));
        mixer.SetVolumes(true, 1, 1, 1);
        Assert.That(mixer.AnyActive, Is.False);
    }

    [TestCase(false, 1f, 1f, TestName = "Muted")]
    [TestCase(true, 0f, 1f, TestName = "MasterVolumeZero")]
    [TestCase(true, 1f, 0f, TestName = "EffectsVolumeZero")]
    public void SilentBus_DoesNotKeepTheDeviceRunning_OrMix(bool enabled, float master, float effects)
    {
        var (mixer, _) = Burning();
        mixer.SetVolumes(enabled, master, effects, 1);
        Assert.That(mixer.AnyActive, Is.False);
        Assert.That(Mix(mixer).All(x => x == 0), Is.True);
    }

    [Test]
    public void Audible_Runs_IsBounded_AndScalesWithVolume()
    {
        var (loud, _) = Burning();
        loud.SetVolumes(true, 1, 1, 1);
        Assert.That(loud.AnyActive, Is.True);
        Mix(loud, 48000); // past the ramps
        var l = Mix(loud, 48000);

        var (quiet, _) = Burning();
        quiet.SetVolumes(true, 0.5f, 0.5f, 1);
        Mix(quiet, 48000);
        var q = Mix(quiet, 48000);

        Assert.That(l.All(x => float.IsFinite(x) && Math.Abs(x) <= 1), Is.True);
        // Same seed, so the quiet mix is the loud one × 0.25.
        Assert.That(q.Max(Math.Abs), Is.EqualTo(0.25 * l.Max(Math.Abs)).Within(1e-4));
    }

    [Test]
    public void VolumeChange_Ramps_NoStep()
    {
        var (mixer, _) = Burning();
        mixer.SetVolumes(true, 1, 1, 1);
        Mix(mixer, 48000);
        mixer.SetVolumes(false, 1, 1, 1); // mute mid-burn
        var s = Mix(mixer, 4800);
        Assert.That(Math.Abs(s[^1]), Is.LessThan(1e-3), "ends silent");
        // The first 1 ms is still near full: the cut is ramped, not stepped.
        Assert.That(s.Take(48).Max(Math.Abs), Is.GreaterThan(0.01));
    }

    [Test]
    public void BusVolume_IsMasterTimesBus_ZeroWhenOff()
    {
        var mixer = new AudioMixer();
        mixer.SetVolumes(true, 0.5f, 0.8f, 0.4f);
        Assert.That(mixer.BusVolume(AudioBus.Effects), Is.EqualTo(0.4f).Within(1e-6));
        Assert.That(mixer.BusVolume(AudioBus.Music), Is.EqualTo(0.2f).Within(1e-6));
        mixer.SetVolumes(false, 0.5f, 0.8f, 0.4f);
        Assert.That(mixer.BusVolume(AudioBus.Effects), Is.EqualTo(0));
        mixer.SetVolumes(true, 3f, float.NaN, -1f);
        Assert.That(mixer.BusVolume(AudioBus.Effects), Is.EqualTo(0));
        Assert.That(mixer.BusVolume(AudioBus.Music), Is.EqualTo(0));
    }
}
