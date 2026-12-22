using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client.Audio;

namespace Pulsar4X.Tests.Audio;

/// <summary>
/// Map animation sounds 1222: when the map's animations are heard (<see cref="AnimationAudioGate"/>), how many voices they get, which
/// one-shots fire (<see cref="OneShotTracker"/>), and the voice bus in the mixer (<see cref="AnimationVoiceBus"/>): bounded with every
/// voice roaring, silent and idle when muted or the gate shuts, so the device can pause.
/// </summary>
[TestFixture]
public class AnimationAudioGateTests
{
    const double W = 1600, H = 900;
    static readonly AnimationAudioInputs Open = new(true, 1, 1, true, 1, W, H);

    static MapSoundEmitter Pod(long id, double x = W / 2, double y = H / 2, double sizePx = 1000, double heat = 1)
        => new(MapSoundKind.DropPod, id, x, y, sizePx) { Heat = heat };

    static MapSoundEmitter Launch(long id, double x = W / 2, double y = H / 2, double thrust = 1, double air = 1)
        => new(MapSoundKind.Launch, id, x, y, 1000) { Thrust = thrust, Air = air };

    static AnimationAudioPlan Plan(AnimationAudioInputs inputs, params MapSoundEmitter[] emitters)
    {
        var plan = new AnimationAudioPlan();
        AnimationAudioGate.Plan(inputs, emitters, plan);
        return plan;
    }

    // ---- the gate ----

    [TestCase(false, 1f, 1f, true, 1.0, TestName = "Muted")]
    [TestCase(true, 0f, 1f, true, 1.0, TestName = "MasterZero")]
    [TestCase(true, 1f, 0f, true, 1.0, TestName = "EffectsZero")]
    [TestCase(true, 1f, 1f, false, 1.0, TestName = "Paused")]
    [TestCase(true, 1f, 1f, true, 61.0, TestName = "TooFast")]
    [TestCase(true, 1f, 1f, true, double.PositiveInfinity, TestName = "NoClock")]
    public void ShutGate_NothingHeard(bool enabled, float master, float effects, bool running, double rate)
    {
        var inputs = new AnimationAudioInputs(enabled, master, effects, running, rate, W, H);
        Assert.That(AnimationAudioGate.Open(inputs), Is.False);
        var plan = Plan(inputs, Pod(1), Launch(2), new MapSoundEmitter(MapSoundKind.CargoPlanes, 3, W / 2, H / 2, 1000) { Count = 3 });
        Assert.That(plan.Any, Is.False);
    }

    [Test]
    public void OpenGate_AtTheWarpLimit_Heard()
    {
        Assert.That(AnimationAudioGate.Open(Open with { GameSecondsPerRealSecond = 60 }), Is.True);
        Assert.That(Plan(Open, Pod(1)).Any, Is.True);
    }

    [Test]
    public void NoAnimations_NothingHeard()
    {
        Assert.That(Plan(Open).Any, Is.False);
    }

    [Test]
    public void ZoomFade_SilentZoomedOut_FullClose_SmoothBetween()
    {
        foreach (var kind in new[] { MapSoundKind.DropPod, MapSoundKind.Shuttles })
        {
            double silent = kind == MapSoundKind.Shuttles ? AnimationAudioGate.ShipSilentAtPx : AnimationAudioGate.PlanetSilentAtPx;
            double full = kind == MapSoundKind.Shuttles ? AnimationAudioGate.ShipFullAtPx : AnimationAudioGate.PlanetFullAtPx;
            Assert.That(AnimationAudioGate.ZoomFade(kind, silent), Is.EqualTo(0));
            Assert.That(AnimationAudioGate.ZoomFade(kind, full), Is.EqualTo(1));
            Assert.That(AnimationAudioGate.ZoomFade(kind, double.NaN), Is.EqualTo(0));
            double last = 0;
            for (double px = silent; px <= full; px *= 1.05)
            {
                double f = AnimationAudioGate.ZoomFade(kind, px);
                Assert.That(f, Is.GreaterThanOrEqualTo(last));
                last = f;
            }
        }
        Assert.That(Plan(Open, Pod(1, sizePx: 25)).Any, Is.False, "a planet 25 px across: zoomed out, silent");
    }

    [Test]
    public void ScreenWeight_MiddleLoudest_OffScreenSilent()
    {
        Assert.That(AnimationAudioGate.ScreenWeight(W / 2, H / 2, W, H), Is.EqualTo(1));
        Assert.That(AnimationAudioGate.ScreenWeight(0, 0, W, H), Is.EqualTo(0.55).Within(1e-9));
        Assert.That(AnimationAudioGate.ScreenWeight(-0.2 * W, H / 2, W, H), Is.EqualTo(0));
        Assert.That(AnimationAudioGate.ScreenWeight(W * 1.05, H / 2, W, H), Is.InRange(0.01, 0.55), "fading in at the edge");
        Assert.That(AnimationAudioGate.ScreenWeight(double.NaN, 0, W, H), Is.EqualTo(0));
    }

    [Test]
    public void BehindThePlanet_OrNotDrawn_Silent()
    {
        Assert.That(AnimationAudioGate.Loudness(Pod(1) with { Hidden = true }, Open), Is.EqualTo(0));
        Assert.That(AnimationAudioGate.Loudness(Pod(1) with { Visibility = 0 }, Open), Is.EqualTo(0));
        Assert.That(AnimationAudioGate.Loudness(Pod(1) with { Visibility = 0.5 }, Open), Is.EqualTo(0.5).Within(1e-9));
    }

    [Test]
    public void QuietPhases_TakeNoVoice()
    {
        Assert.That(Plan(Open, Pod(1, heat: 0)).Any, Is.False, "a pod coasting in vacuum");
        Assert.That(Plan(Open, Launch(1, thrust: 0)).Any, Is.False, "a launch coasting after cutoff");
    }

    // ---- polyphony ----

    [Test]
    public void ManyPods_LoudestTakeTheSlots_TheRestThicken_WithHeadroom()
    {
        // Ten pods, further and further from the middle of the screen: quieter and quieter.
        var pods = Enumerable.Range(1, 10).Select(i => Pod(i, W / 2 + i * 60, H / 2)).ToArray();
        var plan = Plan(Open, pods);
        var heard = plan.Pods.Where(p => p.Gain > 0).Select(p => p.Id).OrderBy(id => id).ToList();
        Assert.That(heard, Is.EqualTo(new long[] { 1, 2, 3 }), "the three loudest");
        Assert.That(plan.PodCrowd, Is.GreaterThan(0.9), "seven more thicken them");
        Assert.That(plan.Pods.All(p => p.Gain <= AnimationAudioGate.PodLevel * (1 + 0.35) * AnimationAudioGate.Headroom(3) + 1e-9));
        var lone = Plan(Open, Pod(1));
        Assert.That(lone.Pods.Max(p => p.Gain), Is.GreaterThan(plan.Pods.Max(p => p.Gain)), "one pod alone has the most headroom");
    }

    [Test]
    public void AnEmitter_KeepsItsSlot_WhenALouderOneJoins()
    {
        var plan = new AnimationAudioPlan();
        AnimationAudioGate.Plan(Open, new[] { Pod(7, W / 2 + 300, H / 2) }, plan);
        int slot = Array.FindIndex(plan.Pods, p => p.Id == 7);
        AnimationAudioGate.Plan(Open, new[] { Pod(9), Pod(7, W / 2 + 300, H / 2) }, plan);
        Assert.That(Array.FindIndex(plan.Pods, p => p.Id == 7), Is.EqualTo(slot));
        Assert.That(plan.Pods.Count(p => p.Id == 9 && p.Gain > 0), Is.EqualTo(1));
    }

    [Test]
    public void PlanesAndShuttles_AreSummedIntoOneVoiceEach()
    {
        var plan = Plan(Open,
            new MapSoundEmitter(MapSoundKind.CargoPlanes, 1, W / 2, H / 2, 1000) { Count = 2 },
            new MapSoundEmitter(MapSoundKind.CargoPlanes, 2, W / 2, H / 2, 1000) { Count = 3 },
            new MapSoundEmitter(MapSoundKind.Shuttles, 3, W / 2, H / 2, 200) { Count = 4 });
        Assert.That(plan.Planes, Is.EqualTo(5).Within(1e-9));
        Assert.That(plan.PlanesGain, Is.EqualTo(AnimationAudioGate.PlanesLevel).Within(1e-9));
        Assert.That(plan.Shuttles, Is.EqualTo(4).Within(1e-9));
        Assert.That(plan.ShuttlesGain, Is.EqualTo(AnimationAudioGate.ShuttlesLevel).Within(1e-9));
    }

    // ---- one-shots ----

    [Test]
    public void Touchdown_FiresOnce_AsThePodLands()
    {
        var tracker = new OneShotTracker();
        var fired = new List<MapSoundEmitter>();
        tracker.Update(new[] { Pod(1) with { Landed = true } }, fired);
        Assert.That(fired, Is.Empty, "already down when first seen (zoomed in late): quiet");
        tracker.Update(new[] { Pod(2) }, fired);
        tracker.Update(new[] { Pod(2) with { Landed = true } }, fired);
        Assert.That(fired.Select(e => e.Id), Is.EqualTo(new long[] { 2 }));
        tracker.Update(new[] { Pod(2) with { Landed = true } }, fired);
        Assert.That(fired.Count, Is.EqualTo(1), "once");
    }

    [Test]
    public void Ignition_FiresOnce_AsTheLaunchLights_AndGoneEmittersAreForgotten()
    {
        var tracker = new OneShotTracker();
        var fired = new List<MapSoundEmitter>();
        tracker.Update(new[] { Launch(5) with { Igniting = true } }, fired);
        tracker.Update(new[] { Launch(5) with { Igniting = true } }, fired);
        tracker.Update(new[] { Launch(5) }, fired);
        Assert.That(fired.Count, Is.EqualTo(1));
        tracker.Update(Array.Empty<MapSoundEmitter>(), fired);
        Assert.That(tracker.Remembered, Is.EqualTo(0));
    }

    // ---- the bus in the mixer ----

    static AnimationAudioPlan Everything()
    {
        var emitters = new List<MapSoundEmitter>();
        for (int i = 0; i < 8; i++)
            emitters.Add(Pod(i + 1, heat: 1) with { Chute = 1, Retro = 1 });
        for (int i = 0; i < 5; i++)
            emitters.Add(Launch(100 + i));
        emitters.Add(new MapSoundEmitter(MapSoundKind.CargoPlanes, 200, W / 2, H / 2, 1000) { Count = 12 });
        emitters.Add(new MapSoundEmitter(MapSoundKind.Shuttles, 300, W / 2, H / 2, 500) { Count = 8 });
        var plan = new AnimationAudioPlan();
        AnimationAudioGate.Plan(Open, emitters, plan);
        return plan;
    }

    static float[] Mix(AudioMixer mixer, double seconds)
    {
        var buffer = new float[(int)(seconds * AudioMixer.SampleRate)];
        for (int at = 0; at < buffer.Length; at += 1024)
            mixer.Mix(buffer.AsSpan(at, Math.Min(1024, buffer.Length - at)));
        return buffer;
    }

    [Test]
    public void BusyPlanet_EveryVoiceRoaring_StaysBounded_NoClipping()
    {
        var bus = new AnimationVoiceBus();
        var mixer = new AudioMixer();
        mixer.Add(bus);
        mixer.SetVolumes(true, 1, 1, 1);
        bus.Apply(Everything());
        foreach (var p in bus.Pods)
            p.Trigger(1);
        foreach (var l in bus.Launches)
            l.Trigger(1);
        Assert.That(mixer.AnyActive, Is.True);
        var x = Mix(mixer, 2);
        Assert.That(x.All(float.IsFinite), Is.True);
        // The bus's soft limiter keeps it under full scale itself (the mixer's hard clamp is never needed).
        Assert.That(x.Max(v => Math.Abs(v)), Is.LessThan(AnimationVoiceBus.Headroom + 0.3));
        Assert.That(Math.Sqrt(x.Average(v => (double)v * v)), Is.GreaterThan(0.05), "rich, not silent");
    }

    [Test]
    public void Muted_BusDoesNotRunTheDevice_OrMix()
    {
        var bus = new AnimationVoiceBus();
        var mixer = new AudioMixer();
        mixer.Add(bus);
        mixer.SetVolumes(false, 1, 1, 1);
        bus.Apply(Everything());
        Assert.That(mixer.AnyActive, Is.False);
        Assert.That(Mix(mixer, 0.1).All(v => v == 0), Is.True);
    }

    [Test]
    public void GateShuts_EveryVoiceFadesOut_AndTheDeviceMayPause()
    {
        var bus = new AnimationVoiceBus();
        var mixer = new AudioMixer();
        mixer.Add(bus);
        mixer.SetVolumes(true, 1, 1, 1);
        var plan = Everything();
        bus.Apply(plan);
        Mix(mixer, 0.5);
        // Paused: the plan goes silent (the gate shut).
        AnimationAudioGate.Plan(Open with { ClockRunning = false }, Array.Empty<MapSoundEmitter>(), plan);
        Assert.That(plan.Any, Is.False);
        bus.Apply(plan);
        Assert.That(mixer.AnyActive, Is.True, "fading");
        Mix(mixer, 0.7);
        Assert.That(bus.IsActive, Is.False);
        Assert.That(mixer.AnyActive, Is.False, "all quiet: AudioManager.Update pauses the device");
    }

    [Test]
    public void MapSoundScene_IgnoresReports_WhileNobodyListens()
    {
        var scene = new MapSoundScene();
        scene.Report(Pod(1));
        Assert.That(scene.Take(), Is.Empty);
        scene.Listening = true;
        scene.Report(Pod(1));
        scene.Report(Pod(2));
        Assert.That(scene.Take().Count, Is.EqualTo(2));
        Assert.That(scene.Take(), Is.Empty, "taken once");
    }
}
