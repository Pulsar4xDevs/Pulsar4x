using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The 3D view of the ground battle playback: how things fly, the camera, and pictures of the Ground Combat Test clash without a display.</summary>
[TestFixture]
[NonParallelizable]
public class GroundBattle3DTests
{
    const int Columns = 40, Rows = 30;

    static GroundMapView Map()
    {
        int cells = Columns * Rows;
        var heights = Enumerable.Range(0, cells).Select(i => 100 + 30 * MathF.Exp(-MathF.Pow((i % Columns - 20) / 4f, 2))).ToArray();
        return new GroundMapView(Columns, Rows, 50, heights, new float[cells], Enumerable.Repeat(SurfaceKind.Lowland, cells).ToArray(), new float[cells], new int[cells], new int[cells]);
    }

    static GroundGroupFrame At(double x, double y, double facing = 0, int fit = 3)
        => new(x, y, facing, true, true, false, fit, 0, 100, 0, "steady", "advances", Array.Empty<GroundCountView>(), Array.Empty<GroundCountView>()) { Motion = GroundMotion.Advancing };

    static GroundClashPlayer Player()
    {
        var groups = new[] { new GroundGroupView(1, "tanks", "", 0, GroundUnitKind.Armour, 3), new GroundGroupView(2, "rifles", "", 1, GroundUnitKind.Infantry, 10) };
        var frames = new[]
        {
            new[] { At(300, 700), At(1700, 700, 180, 10) },
            new[] { At(500, 700, 90), At(1700, 700, 180, 4) },
            new[] { At(700, 800, 90, 2), At(1700, 700, 180, 4) },
        };
        return new GroundClashPlayer(GroundClashView.None(1, 0, "") with { BeatMinutes = 5, Map = Map(), Groups = groups, Frames = frames, ObjectiveXM = 1000, ObjectiveYM = 700, ObjectiveRadiusM = 100 });
    }

    [Test]
    public void BetweenBeats_GroupsMoveAndTurnEvenly_AndStandOnTheGround()
    {
        var player = Player();
        var scene = new GroundScene3D(player);
        (Vector3 Foot, double Facing) Tanks(double at)
        {
            player.Seek(at);
            scene.Paint(320, 200, 0, 0, 0, -1);
            return (scene.Groups[0].Foot, scene.Groups[0].Shown.FacingDeg);
        }
        Vector3 before = Tanks(0).Foot;
        for (int step = 0; step <= 20; step++)
        {
            double at = step / 10.0;
            var (foot, facing) = Tanks(at);
            Assert.That(foot.X, Is.EqualTo(300 + 200 * at).Within(0.01), $"beat {at}");
            Assert.That(foot.Y, Is.EqualTo(700 + 100 * Math.Max(0, at - 1)).Within(0.01));
            Assert.That(foot.Z, Is.EqualTo(scene.Relief.HeightAt(foot.X, foot.Y)).Within(0.01), "on the ground");
            Assert.That(facing, Is.EqualTo(90 * Math.Min(1, at)).Within(0.01));
            Assert.That(Vector3.Distance(foot, before), Is.LessThan(30), "without a jump");
            before = foot;
        }
        Assert.That(scene.Groups[0].Figures, Has.Count.EqualTo(2), "one of the three was knocked out");
        Assert.That(scene.Groups[1].Figures, Has.Count.EqualTo(4), "4 of 10 fit, of 8 figures at most");
    }

    [Test]
    public void TheGround_HasTheMapsHeights_FromItsLowestPlace()
    {
        var map = Map();
        var relief = new GroundRelief(map);
        float lowest = map.HeightM.Min();
        for (int cell = 0; cell < map.HeightM.Length; cell++)
            Assert.That(relief.HeightAt((cell % Columns + 0.5f) * 50, (cell / Columns + 0.5f) * 50), Is.EqualTo((map.HeightM[cell] - lowest) * GroundRelief.Steeper).Within(0.01));
        Assert.That(relief.HeightAt(-500, 9000), Is.EqualTo(relief.HeightAt(0, 1500)).Within(0.5), "off the map as at its edge");
    }

    [Test]
    public void Rounds_GoFromTheGunToTheTarget_ByThePathOfTheirKind()
    {
        Vector3 from = new(100, 200, 10), to = new(1600, 900, 60);
        foreach (var path in Enum.GetValues<GroundPath>())
        {
            Assert.That(Vector3.Distance(GroundShots3D.At(path, from, to, 0), GroundShots3D.Start(path, from, to)), Is.LessThan(0.01f), $"{path} starts there");
            Assert.That(Vector3.Distance(GroundShots3D.At(path, from, to, 1), to), Is.LessThan(0.01f), $"{path} ends there");
        }
        // How steeply it comes down, in degrees.
        double Falls(GroundPath path)
        {
            var way = to - GroundShots3D.At(path, from, to, 0.97f);
            return Math.Atan2(-way.Z, new Vector2(way.X, way.Y).Length()) * 180 / Math.PI;
        }
        var top = GroundShots3D.At(GroundPath.Lobbed, from, to, 0.5f);
        Assert.That(top.Z, Is.EqualTo(35 + GroundShots3D.Rise(GroundPath.Lobbed, from, to)).Within(0.1), "an arc is highest half way");
        Assert.That(top.Z, Is.GreaterThan(400));
        Assert.That(Falls(GroundPath.Flat), Is.InRange(-5, 5));
        Assert.That(Falls(GroundPath.Lobbed), Is.InRange(35, 65));
        Assert.That(Falls(GroundPath.Dive), Is.GreaterThan(75), "on the roof");
        Assert.That(Falls(GroundPath.RoofFromOrbit), Is.GreaterThan(75));
        Assert.That(Falls(GroundPath.BunkerFromOrbit), Is.GreaterThan(80));
        Assert.That(Falls(GroundPath.Slant), Is.InRange(50, 75), "a gun's slug at a slant");
        // One comes in from the side, the other from right above.
        Assert.That(GroundShots3D.Start(GroundPath.RoofFromOrbit, from, to).X - to.X, Is.LessThan(-1500));
        Assert.That(GroundShots3D.Start(GroundPath.BunkerFromOrbit, from, to).X - to.X, Is.GreaterThan(-300));
    }

    [Test]
    public void EveryRoundOfABeat_FliesAndThenBursts_WithinIt()
    {
        foreach (var path in Enum.GetValues<GroundPath>())
            for (int round = 0; round < 5; round++)
            {
                bool flew = false, burst = false;
                float last = -1;
                for (int step = 0; step <= 1000; step++)
                {
                    var now = GroundShots3D.Phase(path, round, 5, 17, step / 1000f);
                    Assert.That(now.Flight < 0 || now.Burst < 0, Is.True, "not both at once");
                    if (now.Flight >= 0)
                    {
                        Assert.That(now.Flight, Is.InRange(last, 1f));
                        Assert.That(burst, Is.False);
                        (flew, last) = (true, now.Flight);
                    }
                    burst |= now.Burst >= 0;
                }
                Assert.That((flew, burst), Is.EqualTo((true, true)), $"{path} {round}");
                Assert.That(GroundShots3D.Phase(path, round, 5, 17, 1), Is.EqualTo((-1f, -1f)), "all is over at the end");
            }
    }

    [Test]
    public void ALaser_FadesWhereTheSmokeIs_ToTheShareThatGotThrough()
    {
        var left = GroundShots3D.BeamLeft(new[] { 0f, 0f, 0.8f, 0.8f, 0f, 0f }, 0.2f);
        Assert.That(left[0], Is.EqualTo(1));
        Assert.That(left[^1], Is.EqualTo(0.2f).Within(1e-4));
        for (int i = 1; i < left.Length; i++)
            Assert.That(left[i], Is.LessThan(left[i - 1]));
        Assert.That(left[2] - left[4], Is.GreaterThan(0.6f), "nearly all of it is lost in the cloud");
        Assert.That(GroundShots3D.BeamLeft(new float[4], 1), Is.All.EqualTo(1f));
        Assert.That(GroundShots3D.BeamLeft(new[] { 1f }, 0)[1], Is.GreaterThanOrEqualTo(0).And.LessThan(0.01f));
        for (int step = 0; step <= 100; step++)
            Assert.That(GroundShots3D.Pulse(step / 100f, 3), Is.InRange(0f, 1f));
    }

    [Test]
    public void Smoke_GoesFromTheEndOfOneBeatToThatOfTheNext()
    {
        var clash = Player().Clash with { Smoke = new[] { new GroundSmokeView(0, new[] { 5, 6 }, new[] { 80, 40 }), new GroundSmokeView(1, new[] { 5 }, new[] { 20 }) } };
        Assert.That(GroundShots3D.Smoke(clash, 0, 0).Max(), Is.Zero);
        Assert.That(GroundShots3D.Smoke(clash, 0, 0.5f)[5], Is.EqualTo(0.4f).Within(1e-5));
        Assert.That(GroundShots3D.Smoke(clash, 0, 1)[5], Is.EqualTo(GroundShots3D.Smoke(clash, 1, 0)[5]).Within(1e-5));
        Assert.That(GroundShots3D.Smoke(clash, 1, 0.5f)[5], Is.EqualTo(0.5f).Within(1e-5));
        Assert.That(GroundShots3D.Smoke(clash, 1, 1)[6], Is.Zero);
    }

    [Test]
    public void TheCamera_StaysOverTheField_WhateverIsDoneToIt()
    {
        var relief = new GroundRelief(Map());
        var camera = new GroundCamera3D(relief);
        camera.Resize(new Vector2(800, 500));
        var random = new Random(3);
        for (int i = 0; i < 3000; i++)
        {
            var by = new Vector2(random.Next(-900, 900), random.Next(-900, 900));
            switch (random.Next(4))
            {
                case 0: camera.Orbit(by); break;
                case 1: camera.Pan(by); break;
                case 2: camera.Zoom(random.Next(-30, 30)); break;
                default: camera.Resize(new Vector2(random.Next(0, 2000), random.Next(0, 1500))); break;
            }
            Assert.That(camera.Pitch, Is.InRange(GroundCamera3D.LowestPitch, GroundCamera3D.HighestPitch));
            Assert.That(camera.Distance, Is.InRange(GroundCamera3D.NearestM, camera.FarthestM));
            Assert.That(camera.Middle.X, Is.InRange(0, relief.LengthM));
            Assert.That(camera.Middle.Y, Is.InRange(0, relief.WidthM));
            Assert.That(camera.Eye.Z, Is.GreaterThan(relief.HeightAt(camera.Eye.X, camera.Eye.Y)), "over the ground");
            Assert.That(camera.Project(camera.Target, out var at, out float depth), Is.True);
            Assert.That(Vector2.Distance(at, camera.Size / 2), Is.LessThan(1), "it looks at the middle");
            Assert.That(float.IsFinite(depth) && depth > 0, Is.True);
        }
    }

    [Test]
    public void TheCamera_ShowsNorthUpAndEastRight_AndDragsTheGroundAlong()
    {
        var relief = new GroundRelief(Map());
        var camera = new GroundCamera3D(relief);
        camera.Resize(new Vector2(800, 500));
        Vector2 On(float x, float y)
        {
            Assert.That(camera.Project(relief.On(x, y), out var at, out _), Is.True);
            return at;
        }
        foreach (var view in new Action[] { camera.Reset, camera.Overview })
        {
            view();
            foreach (var (x, y) in new[] { (0f, 0f), (2000f, 0f), (0f, 1500f), (2000f, 1500f) })
                Assert.That(On(x, y) is { X: > 0 and < 800, Y: > 0 and < 500 }, Is.True, "the whole field is in the picture");
        }
        Assert.That(On(1000, 1200).Y, Is.LessThan(On(1000, 300).Y));
        Assert.That(On(1500, 750).X, Is.GreaterThan(On(500, 750).X));
        Assert.That(camera.Project(camera.Eye - 100 * camera.Ahead, out _, out _), Is.False, "behind it");

        Vector2 before = On(1000, 750);
        camera.Pan(new Vector2(60, 30));
        Assert.That(Vector2.Distance(On(1000, 750) - before, new Vector2(60, 30)), Is.LessThan(12));
        float distance = camera.Distance, yaw = camera.Yaw, pitch = camera.Pitch;
        camera.Zoom(2);
        Assert.That(camera.Distance, Is.LessThan(distance));
        camera.Orbit(new Vector2(50, -40));
        Assert.That(camera.Yaw, Is.Not.EqualTo(yaw));
        Assert.That(camera.Pitch, Is.LessThan(pitch));
    }

    [Test]
    public void AGroupInThePicture_IsPickedWhereItIsDrawn()
    {
        var player = Player();
        var scene = new GroundScene3D(player);
        scene.Paint(800, 500, 0, 0, 0, -1);
        foreach (int group in new[] { 0, 1 })
        {
            Assert.That(scene.Camera.Project((scene.Groups[group].Foot + scene.Groups[group].Top) / 2, out var at, out _), Is.True);
            Assert.That(scene.GroupAt(at), Is.EqualTo(group));
        }
        Assert.That(scene.GroupAt(new Vector2(5, 5)), Is.EqualTo(-1));
    }

    /// <summary>While the camera rests only what moves is painted again: nothing of the moment before may be left.</summary>
    [Test]
    public void WhatIsKept_WhileTheCameraRests_MakesTheSamePictureAsOneMadeAfresh()
    {
        // The largest is above the size to which the solid part is painted larger than it is.
        foreach (var (wide, high) in new[] { (803, 501), (320, 200), (1700, 1000) })
            foreach (bool near in new[] { false, true })
            {
                GroundScene3D Scene(params double[] beats)
                {
                    var player = Player();
                    var scene = new GroundScene3D(player);
                    scene.Camera.Resize(new Vector2(wide, high));
                    if (near)
                        scene.Camera.Look(new Vector2(600, 720), -110, 20, 300);
                    foreach (double beat in beats)
                    {
                        player.Seek(beat);
                        scene.Paint(wide, high, (float)(beat % 1), beat, 0, beat < 1 ? 0 : 1);
                    }
                    return scene;
                }
                GroundScene3D kept = Scene(0.2, 0.9, 1.6), afresh = Scene(1.6);
                Assert.That(kept.Picture.Pixels.AsSpan().SequenceEqual(afresh.Picture.Pixels), Is.True, $"{wide} x {high}, near: {near}");
                Assert.That(afresh.Picture.Pixels.AsSpan().SequenceEqual(Scene(0.2).Picture.Pixels), Is.False, "something moved");
            }
    }

    // ----- the clash of the Ground Combat Test start -----

    static (Game Game, int Faction) Start()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        created.Game.Settings.EnforceSingleThread = true;
        return (created.Game, created.Faction.Id);
    }

    static T Field<T>(object of, string name) => (T)of.GetType().GetField(name, HeadlessClient.Any)!.GetValue(of)!;

    static void Set(object of, string name, object? value) => of.GetType().GetField(name, HeadlessClient.Any)!.SetValue(of, value);

    static void AllIsFinite(GroundScene3D scene)
    {
        bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        foreach (var (index, group) in scene.Groups)
        {
            Assert.That(Finite(group.Foot) && Finite(group.Top) && float.IsFinite(group.RadiusM), Is.True, $"group {index}");
            foreach (var figure in group.Figures)
                Assert.That(Finite(figure.Foot) && Finite(figure.Ahead) && Finite(figure.Left) && Finite(figure.Up) && Finite(figure.Muzzle) && Finite(figure.Middle), Is.True, $"a figure of group {index}");
        }
        foreach (var (at, _) in scene.Notes)
            Assert.That(Finite(at), Is.True);
    }

    [Test]
    public void TheGroundCombatTestClash_IsDrawnIn3D_AtEveryBeatAndFromEverySide()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        var window = GroundBattleWindow.GetInstance();
        window.Open(screen.Client.GetGroundForces().Battles.Single().Id, 0);
        screen.Frame(2);
        Set(window, "_view", 1);
        screen.Frame(2);
        var player = Field<GroundClashPlayer>(window, "_player");
        var field = Field<GroundField3D>(window, "_field");
        var scene = field.Scene;
        var clash = player.Clash;
        var random = new Random(1);
        foreach (int sight in new[] { 0, 1 })
        {
            Set(window, "_sight", sight);
            for (int beat = 0; beat <= clash.Beats; beat++)
            {
                player.Seek(beat + random.NextDouble());
                scene.Camera.Orbit(new Vector2(random.Next(-200, 200), random.Next(-60, 60)));
                scene.Camera.Zoom(random.Next(-4, 5));
                screen.Frame();
                AllIsFinite(scene);
                Assert.That(scene.Groups.Keys, Is.EquivalentTo(player.Shown().Select(g => g.Index)), "the groups that the map shows");
            }
        }
        // Something was painted, not just the sky.
        scene.Camera.Overview();
        screen.Frame();
        Assert.That(scene.Picture.Pixels.Distinct().Count(), Is.GreaterThan(1000));

        // The same playhead: play goes on in 3D, and a click picks what is under it.
        player.Seek(4);
        player.Play();
        screen.Frame(30);
        Assert.That(player.At, Is.EqualTo(4.5).Within(0.1));
        player.Seek(4);
        screen.Frame();
        // Where the picture is on the screen: under the header and the row with the switch.
        int picked = scene.Groups.Keys.First();
        Assert.That(scene.Camera.Project((scene.Groups[picked].Foot + scene.Groups[picked].Top) / 2, out var at, out _), Is.True);
        picked = scene.GroupAt(at);
        var origin = field.Origin;
        screen.Click(origin.X + at.X, origin.Y + at.Y);
        Assert.That(Field<int>(window, "_group"), Is.EqualTo(picked));

        // A mark of a hit is clicked: that hit is fired again.
        player.Seek(clash.Log.First(l => l.Target >= 0 && l.Hits.Any(h => h.CanReplay)).Beat);
        screen.Frame();
        var (group, hits) = GroundField3D.HitsNow(player).First(h => scene.Groups.ContainsKey(h.Key));
        Assert.That(scene.Camera.Project(scene.Groups[group].Foot, out at, out _), Is.True);
        origin = field.Origin;
        screen.Click(origin.X + at.X + 14 * (0 - (Math.Min(6, hits.Count) - 1) / 2f), origin.Y + at.Y + 15);
        Assert.That(Field<GroundHitView?>(window, "_hit"), Is.Not.Null.And.Property("Reason").Empty);
        screen.Frame(2);

        var watch = Stopwatch.StartNew();
        Set(window, "_hit", null);
        for (int i = 0; i < 40; i++)
        {
            player.Seek(6 + i / 40.0);
            scene.Paint(830, 560, i / 40f, i / 60.0, 0, -1);
        }
        TestContext.Out.WriteLine($"camera at rest: {watch.Elapsed.TotalMilliseconds / 40:0.0} ms a picture");
        watch.Restart();
        for (int i = 0; i < 40; i++)
        {
            scene.Camera.Orbit(new Vector2(5, 0));
            scene.Paint(830, 560, i / 40f, i / 60.0, 0, -1);
        }
        TestContext.Out.WriteLine($"camera turning: {watch.Elapsed.TotalMilliseconds / 40:0.0} ms a picture");
        window.SetActive(false);
    }

    [Test]
    public void SectionsInTransports_AreShownOnlyOnceTheyGetOut_AndComeOutBesideThem()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        var window = GroundBattleWindow.GetInstance();
        window.Open(screen.Client.GetGroundForces().Battles.Single().Id, 0);
        screen.Frame(2);
        var player = Field<GroundClashPlayer>(window, "_player");
        var clash = player.Clash;
        int carrier = Enumerable.Range(0, clash.Groups.Count).First(i => clash.Groups[i].Kind == GroundUnitKind.Carrier);
        Assert.That(clash.Groups.Where((g, i) => clash.Frames[0][i].RidesIn >= 0).Select(g => g.Design), Has.Some.EqualTo("rifle section"));
        var riders = Enumerable.Range(0, clash.Groups.Count).Where(i => clash.Frames[0][i].RidesIn == carrier).ToList();
        Assert.That(riders, Has.Count.EqualTo(2));
        Assert.That((clash.Groups[carrier].Seats, clash.Frames[0][carrier].Passengers), Is.EqualTo((20, 20)));
        foreach (int view in new[] { 0, 1 })
        {
            Set(window, "_view", view);
            player.Seek(0.5);
            screen.Frame(2);
            Assert.That(player.Shown().Select(g => g.Index), Does.Contain(carrier).And.Not.Contain(riders[0]).And.Not.Contain(riders[1]), "they sit in it");
            Assert.That(player.Passengers(carrier), Is.EqualTo(20));
            foreach (int rider in riders)
            {
                Set(window, "_group", rider);
                screen.Frame();
                int beat = Enumerable.Range(0, clash.Beats).First(b => clash.Frames[b + 1][rider].OnMap);
                GroundGroupFrame from = clash.Frames[beat][carrier], to = clash.Frames[beat + 1][rider];
                player.Seek(beat + 0.5);
                screen.Frame();
                Assert.That(player.Passengers(carrier), Is.EqualTo(clash.Frames[beat + 1][carrier].Passengers), "without those who get out");
                var shown = player.Shown().Single(g => g.Index == rider);
                Assert.That((shown.XM, shown.YM, shown.Alpha), Is.EqualTo(((from.XM + to.XM) / 2, (from.YM + to.YM) / 2, 1f)));
                if (view == 1)
                    Assert.That(Field<GroundField3D>(window, "_field").Scene.Groups[rider].Figures, Is.Not.Empty);
                player.Seek(0.5);
            }
        }
        // The other side does not know who sits in it.
        player.SeenBy = 1 - clash.Groups[carrier].Side;
        Assert.That(player.Passengers(carrier), Is.Zero);
        window.SetActive(false);
    }

    /// <summary>Pictures of sections in their transports and getting out, in the folder for temporary files. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void DrawTransports()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        var window = GroundBattleWindow.GetInstance();
        window.Open(screen.Client.GetGroundForces().Battles.Single().Id, 0);
        screen.Frame(2);
        var player = Field<GroundClashPlayer>(window, "_player");
        var clash = player.Clash;
        // The rifle sections, not the lasers.
        int rider = Enumerable.Range(0, clash.Groups.Count).First(i => clash.Frames[0][i].RidesIn >= 0 && clash.Groups[i].Design == "rifle section"), carrier = clash.Frames[0][rider].RidesIn;
        int beat = Enumerable.Range(0, clash.Beats).First(b => clash.Frames[b + 1][rider].OnMap);
        void Save(string name)
        {
            screen.Frame(3);
            screen.Save(Path.Combine(Path.GetTempPath(), $"ground-p3-transports-{name}.png"));
        }
        Set(window, "_sight", 1);
        Set(window, "_group", carrier);
        player.Seek(1.5);
        Save("2d");
        Set(window, "_view", 1);
        screen.Frame(2);
        var field = Field<GroundField3D>(window, "_field");
        field.Clock = 12.3;
        void Closer(float pitch, float distance)
        {
            screen.Frame();
            var foot = field.Scene.Groups[carrier].Foot;
            field.Scene.Camera.Look(new Vector2(foot.X, foot.Y), 95, pitch, distance);
        }
        Closer(22, 110);
        Save("3d-mounted");
        player.Seek(beat + 0.85);
        Closer(34, 190);
        Save("3d-dismount");
        window.SetActive(false);
    }

    /// <summary>Pictures for looking at, in the folder for temporary files. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        var window = GroundBattleWindow.GetInstance();
        int battle = screen.Client.GetGroundForces().Battles.Single().Id;
        // The ship's missiles come down in the second clash.
        var fleet = screen.Client.GetGroundForces().Fleets.Single(f => f.Name == GroundCombatTestStart.FleetName);
        void Aim(AttackProfile profile) => Assert.That(screen.Client.SubmitCommandAsync(new SupportGroundBattleCommand(fleet.Id, battle) { Profile = profile }).Result.Accepted, Is.True);
        void Save(string name)
        {
            screen.Frame(3);
            screen.Save(Path.Combine(Path.GetTempPath(), $"ground-3d-replay-{name}.png"));
        }
        GroundClashPlayer player = null!;
        GroundScene3D scene = null!;
        GroundClashView clash = null!;
        void Open(int number)
        {
            window.Open(battle, number);
            screen.Frame(2);
            Set(window, "_view", 1);
            Set(window, "_sight", 1);
            screen.Frame(2);
            player = Field<GroundClashPlayer>(window, "_player");
            var field = Field<GroundField3D>(window, "_field");
            field.Clock = 12.3;
            scene = field.Scene;
            clash = player.Clash;
        }
        Vector2 Of(int beat, int group) => new((float)clash.Frames[beat][group].XM, (float)clash.Frames[beat][group].YM);

        Open(0);
        int busy = Enumerable.Range(0, clash.Beats).MaxBy(b => clash.Fire.Count(f => f.Beat == b) + 3 * clash.Shelling.Count(f => f.Beat == b));
        player.Seek(busy + 0.42);
        Save("overview");
        scene.Camera.Overview();
        Save("top");
        var hot = clash.Fire.Where(f => f.Beat == busy).MaxBy(f => f.Hits)!;
        scene.Camera.Look(Vector2.Lerp(Of(busy, hot.From), Of(busy, hot.To), 0.6f), -120, 26, 2100);
        Save("action");
        scene.Camera.LowAngle(Of(busy, hot.To));
        Save("low-angle");
        // One that goes some way and loses much of its light.
        var laser = clash.Fire.Where(f => f.BeamShare is > 0.05 and < 0.7).MaxBy(f => (Of(f.Beat, f.To) - Of(f.Beat, f.From)).Length())!;
        for (int i = 0; i < 40; i++)
        {
            player.Seek(laser.Beat + 0.3 + i * 0.01);
            if (GroundShots3D.Pulse((float)(player.At % 1), laser.From * 97 + laser.To * 13 + laser.Beat) > 0.95)
                break;
        }
        var way = Of(laser.Beat, laser.To) - Of(laser.Beat, laser.From);
        scene.Camera.Look((Of(laser.Beat, laser.From) + Of(laser.Beat, laser.To)) / 2, MathF.Atan2(way.Y, way.X) * 180 / MathF.PI - 90, 20, MathF.Max(450, 1.3f * way.Length()));
        Save("smoke-lasers");
        TestContext.Out.WriteLine($"laser of {way.Length():0} m, {laser.BeamShare:P0} gets through");
        int tanks = Enumerable.Range(0, clash.Groups.Count).First(i => clash.Groups[i].Kind == GroundUnitKind.Armour && clash.Frames[5][i].OnMap && clash.Frames[5][i].Fit > 1);
        player.Seek(5.3);
        scene.Camera.Look(Of(5, tanks), -60, 18, 420);
        Save("close");
        if (clash.Fire.FirstOrDefault(f => f.FromAbove) is { } roof)
        {
            player.Seek(roof.Beat + 0.5);
            way = Of(roof.Beat, roof.To) - Of(roof.Beat, roof.From);
            scene.Camera.Look((Of(roof.Beat, roof.From) + Of(roof.Beat, roof.To)) / 2, MathF.Atan2(way.Y, way.X) * 180 / MathF.PI - 90, 16, MathF.Max(900, 1.7f * way.Length()));
            Save("roof");
        }
        window.SetActive(false);

        Aim(AttackProfile.TopAttack);
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(1.1));
        Aim(AttackProfile.BunkerBuster);
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(3.2));
        Open(1);
        TestContext.Out.WriteLine(string.Join(", ", clash.Strikes.GroupBy(s => (s.Beat, s.Profile)).Select(s => $"beat {s.Key.Beat}: {s.Count()} {s.Key.Profile}")));
        foreach (var profile in new[] { AttackProfile.TopAttack, AttackProfile.BunkerBuster })
            if (clash.Strikes.FirstOrDefault(s => s.Profile == profile) is { } strike)
            {
                scene.Camera.Look(new Vector2((float)strike.XM, (float)strike.YM), -110, 9, 2600);
                player.Seek(strike.Beat + 0.45);
                Save("orbit-" + profile);
            }
        window.SetActive(false);
    }
}
