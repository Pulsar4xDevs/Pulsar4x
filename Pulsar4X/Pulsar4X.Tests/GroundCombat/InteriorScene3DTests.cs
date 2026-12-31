using System;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>A boarding and an assault on a colony, both fought in the Ground Combat Test start, as they are played back in 3D.</summary>
[TestFixture]
[NonParallelizable]
public class InteriorScene3DTests
{
    Game _game = null!;
    int _faction, _shipId, _colonyId;
    GroundInteriorView _ship = null!, _colony = null!;

    [OneTimeSetUp]
    public void FightBoth()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        (_game, _faction) = (created.Game, created.Faction.Id);
        _game.Settings.EnforceSingleThread = true;
        using var screen = new HeadlessClient(_game, _faction);
        var troops = screen.Client.GetGroundForces().TroopShips.Single();
        _shipId = troops.Targets.First(t => t.Refusal.Length == 0).ShipId;
        Assert.That(screen.Client.SubmitCommandAsync(new BoardShipCommand(troops.ShipId, _shipId)).Result.Accepted, Is.True);
        for (int i = 0; i < 100 && (i < 5 || screen.Client.GetGroundForces().Sieges is var sieges && !(sieges.Count > 1 && sieges.All(s => s.Over))); i++)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.ExceptionText ?? "");
        }
        _colonyId = screen.Client.GetGroundForces().Sieges.First(s => !s.IsShip).ColonyId;
        (_ship, _colony) = (screen.Client.GetGroundInterior(_shipId), screen.Client.GetGroundInterior(_colonyId));
        Assert.That((_ship.Over, _colony.Over), Is.EqualTo((true, true)));
    }

    GroundInteriorView View(bool ship) => ship ? _ship : _colony;

    static bool IsFinite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    [Test]
    public void TheViewSays_WhatEachRoomIsFor_AndWhatIsInIt()
    {
        Assert.That(_ship.Rooms.Select(r => r.Kind), Does.Contain("bridge").And.Contain("engine"));
        Assert.That(_colony.Rooms.Select(r => r.Kind), Does.Contain("habitat"));
        foreach (var view in new[] { _ship, _colony })
        {
            Assert.That(view.Rooms.Where(r => r.Kind.Length == 0).Select(r => r.Name), Is.Empty);
            Assert.That(view.Rooms.Any(r => r.Cover > 0), Is.True);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EveryBeat_IsDrawn_WithEverybodyWhereTheyAre(bool ship)
    {
        var view = View(ship);
        var player = new InteriorPlayer(view);
        var scene = new InteriorScene3D(view);
        var layout = new InteriorLayout(view, default, new Vector2(scene.Relief.LengthM, scene.Relief.WidthM));
        for (int beat = 0; beat < view.Beats; beat++)
            foreach (double share in new[] { 0, 0.2, 0.5, 0.8 })
            {
                player.Seek(beat + share);
                scene.Paint(360, 240, player, null, beat + share, -1);
                var frame = share < 0.75 ? player.Before : player.After;
                Assert.That(scene.Groups.Keys, Is.EquivalentTo(Enumerable.Range(0, view.Groups.Count).Where(i => frame.Groups[i].Fit > 0)));
                foreach (var (index, group) in scene.Groups)
                {
                    Assert.That(IsFinite(group.Foot) && group.Figures.All(f => IsFinite(f.Foot) && IsFinite(f.Muzzle)), Is.True);
                    Assert.That(group.Figures, Is.Not.Empty.And.Count.LessThanOrEqualTo(InteriorScene3D.MostFigures));
                    if (share == 0.2)
                        continue;
                    int room = (share == 0 ? player.Before : player.After).Groups[index].Room;
                    foreach (var figure in group.Figures)
                    {
                        var plan = new Vector2(figure.Foot.X, scene.Relief.WidthM - figure.Foot.Y);
                        Assert.That(room < 0 ? layout.Rooms.All(r => !r.Contains(plan)) : layout.Rooms[room].Contains(plan), Is.True, $"beat {beat} + {share}: {view.Groups[index].Name} is in {(room < 0 ? "no room" : view.Rooms[room].Name)}");
                    }
                }
            }
        Assert.That(scene.Picture.Pixels.Distinct().Count(), Is.GreaterThan(1000));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WhoGoesToAnotherRoom_GoesThroughTheDoorBetween(bool ship)
    {
        var view = View(ship);
        var player = new InteriorPlayer(view);
        var scene = new InteriorScene3D(view);
        var layout = new InteriorLayout(view, default, new Vector2(scene.Relief.LengthM, scene.Relief.WidthM));
        int moves = 0;
        for (int beat = 0; beat < view.Beats; beat++)
            for (int i = 0; i < view.Groups.Count; i++)
            {
                int from = view.Frames[beat].Groups[i].Room, to = view.Frames[beat + 1].Groups[i].Room;
                if (from == to || view.Frames[beat + 1].Groups[i].Fit <= 0)
                    continue;
                moves++;
                player.Seek(beat + 0.5);
                scene.Paint(64, 48, player, null, 0, -1);
                Vector3 At(int frame) => layout.Places(view.Frames[frame])[i] is var p ? new Vector3(p.X, scene.Relief.WidthM - p.Y, 0) : default;
                var way = scene.WayBetween(At(beat), from, At(beat + 1), to);
                Assert.That(way.All(IsFinite), Is.True);
                var doors = view.Passages.Where(p => (p.RoomA, p.RoomB) == (from, to) || (p.RoomA, p.RoomB) == (to, from)).Select(p => layout.Passages[p.Id].At).ToList();
                Assert.That(doors, Is.Not.Empty);
                float length = InteriorScene3D.LengthOf(way);
                float nearest = Enumerable.Range(0, 400).Select(n => InteriorScene3D.Along(way, length * n / 399).At).Min(p => doors.Min(d => Vector2.Distance(d, new Vector2(p.X, scene.Relief.WidthM - p.Y))));
                Assert.That(nearest, Is.LessThan(6), $"beat {beat}: {view.Groups[i].Name}");
            }
        Assert.That(moves, Is.GreaterThan(2));
    }

    /// <summary>While one watches a fight that goes on, its next beats do not move the camera.</summary>
    [Test]
    public void ALiveFight_GoesOn_AndTheCameraStays()
    {
        GroundInteriorView Until(int beats) => _ship with { Over = false, Frames = _ship.Frames.Take(beats + 1).ToList(), Shots = _ship.Shots.Where(s => s.Beat < beats).ToList(), Charges = _ship.Charges.Where(c => c.Beat < beats).ToList() };
        var player = new InteriorPlayer(Until(0));
        var scene = new InteriorScene3D(player.View);
        scene.Paint(360, 240, player, null, 0, -1);
        scene.Camera.Orbit(new Vector2(60, 20));
        var eye = scene.Camera.Eye;
        for (int beats = 1; beats <= _ship.Beats; beats++)
        {
            var next = Until(beats);
            Assert.That(scene.IsOf(next), Is.True);
            player.Update(next);
            scene.Update(next);
            player.Advance(0.6);
            scene.Paint(360, 240, player, null, beats, -1);
            Assert.That(scene.Camera.Eye, Is.EqualTo(eye));
            player.Advance(1);
        }
        Assert.That(scene.IsOf(_colony), Is.False);
    }

    /// <summary>What an older server sends has no kinds and no hull, and a building of the data has none either.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void WithoutKindsAndHull_ItIsDrawnToo(bool ship)
    {
        var view = View(ship) with { Hull = null };
        view = view with { Rooms = view.Rooms.Select(r => r with { Kind = "", Cover = 0, LengthM = 0, WidthM = 0 }).ToList() };
        var player = new InteriorPlayer(view);
        var scene = new InteriorScene3D(view);
        player.Seek(view.Beats / 2 + 0.6);
        scene.Paint(360, 240, player, null, 1, -1);
        Assert.That(scene.Picture.Pixels.Distinct().Count(), Is.GreaterThan(1000));
    }

    [Test]
    public void AHullWithNotches_IsCutIntoTriangles_ThatCoverIt()
    {
        var hull = new Vector2[] { new(0, 0), new(10, 0), new(10, 4), new(6, 4), new(6, 6), new(10, 6), new(10, 10), new(5, 10), new(0, 10), new(2, 5) };
        float Area(params Vector2[] p) => p.Select((a, i) => a.X * p[(i + 1) % p.Length].Y - a.Y * p[(i + 1) % p.Length].X).Sum() / 2;
        var triangles = InteriorScene3D.Triangles(hull);
        Assert.That(triangles.All(t => Area(t.A, t.B, t.C) >= 0), Is.True);
        Assert.That(triangles.Sum(t => Area(t.A, t.B, t.C)), Is.EqualTo(Area(hull)).Within(1e-3));
    }

    static object? Field(string name) => typeof(GroundSiegeWindow).GetField(name, HeadlessClient.Any)!.GetValue(GroundSiegeWindow.GetInstance());

    /// <summary>The window in 3D: the same playhead, a group picked by a click, and another fight after the first.</summary>
    [Test]
    public void TheWindow_ShowsEitherIn3D_AndTheRuinsToo()
    {
        using var screen = new HeadlessClient(_game, _faction);
        var window = GroundSiegeWindow.GetInstance();
        window.Open(_shipId);
        screen.Frame(3);
        Assert.That(Field("_field"), Is.Null, "it opens with the plan");
        typeof(GroundSiegeWindow).GetField("_picture", HeadlessClient.Any)!.SetValue(window, 1);
        screen.Frame(3);
        var field = (InteriorField3D)Field("_field")!;
        var player = (InteriorPlayer)Field("_player")!;
        player.Play();
        screen.Frame(90);
        Assert.That(player.At, Is.GreaterThan(1));
        player.Seek(player.View.Beats);
        screen.Frame(2);
        var group = field.Scene.Groups.Values.First(g => field.Scene.Camera.Project((g.Foot + g.Top) / 2, out var p, out _) && field.Scene.GroupAt(p) == g.Index);
        field.Scene.Camera.Project((group.Foot + group.Top) / 2, out var at, out _);
        at += field.Origin;
        screen.Click(at.X, at.Y);
        Assert.That(typeof(InteriorField3D).GetField("_picked", HeadlessClient.Any)!.GetValue(field), Is.EqualTo(group.Index));

        window.Open(_colonyId);
        screen.Frame(3);
        Assert.That(field.Scene.Groups, Has.Count.GreaterThan(0));
        // Item 64 R4 fix 3: the siege is now fought on the Dune Front Dome's saved terrain layout, where the defenders' cover and separate
        // buildings change the result from Captured to Held. The player attacked and lost, so the colony is not theirs and there is no
        // "as it is now" picture for them: the window stays on the fight. Seen by its owner, as it is now it shows no fight.
        Assert.That(_colony.Now, Is.Null, "the attacker who lost does not see the colony as it is now");
        window.Open(_colonyId, now: true);
        screen.Frame(3);
        Assert.That(field.Scene.Groups, Has.Count.GreaterThan(0), "so the fight stays in the window");
        window.SetActive(false);
        var colony = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Single(c => c.Id == _colonyId);
        Assert.That(colony.FactionOwnerID, Is.Not.EqualTo(_faction), "held by its defenders");
        var now = new Pulsar4X.Engine.Api.GroundInteriorProjector(_game).Interior(colony.FactionOwnerID, _colonyId).Now;
        Assert.That(now, Is.Not.Null, "its owner sees it as it is now");
        Assert.That(now!.Groups, Is.Empty, "as it is now, without the fight");
        ImGui.GetIO().AddMousePosEvent(-1, -1);
    }

    /// <summary>Pictures of both fights and of some larger colonies, in the folder for temporary files. It checks nothing, it is for looking at.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        using var screen = new HeadlessClient(_game, _faction);
        var window = GroundSiegeWindow.GetInstance();
        typeof(GroundSiegeWindow).GetField("_picture", HeadlessClient.Any)!.SetValue(window, 1);
        void Save(string name) => screen.Save(Path.Combine(Path.GetTempPath(), $"interior-3d-{name}.png"));
        foreach (var (name, id) in new[] { ("ship", _shipId), ("colony", _colonyId) })
        {
            window.Open(id);
            screen.Frame(3);
            var player = (InteriorPlayer)Field("_player")!;
            foreach (var line in player.View.Log)
                TestContext.Out.WriteLine($"{name} {line.Beat}: {line.Text}");
            for (int beat = 0; beat < player.View.Beats; beat++)
            {
                player.Seek(beat + (beat % 3 == 0 ? 0.15 : beat % 3 == 1 ? 0.3 : 0.65));
                screen.Frame(2);
                Save($"{name}-{beat:00}");
            }
            var scene = ((InteriorField3D)Field("_field")!).Scene;
            player.Seek(player.View.Shots[player.View.Shots.Count / 2].Beat + 0.65);
            screen.Frame(2);
            scene.Closer(scene.Action(player));
            screen.Frame(2);
            Save($"{name}-close");
            scene.Overview();
            screen.Frame(2);
            Save($"{name}-overview");
            player.Seek(player.View.Beats);
            scene.Reset();
            screen.Frame(2);
            Save($"{name}-end");
        }
        window.Open(_colonyId, now: true);
        screen.Frame(3);
        Save("colony-ruins");

        var clash = new InteriorClash(_game.GroundCombat.Runner);
        foreach (string name in new[] { "Earth HQ", "Mars HQ", "Ceres Depot" })
        {
            var colony = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Single(c => c.Blob<NameDB>().DefaultName == name);
            var map = InteriorMaps.OfColony(colony, InteriorAtmosphere.Of(colony.Blob<ColonyInfoDB>().PlanetEntity, _game.StartingGameData));
            InteriorGroup Group(int id, int side, int room, string design) => clash.Group(side, room, GroupState.Fresh(id, _game.StartingGameData.GroundGroups[design], 1, default, 0, 0, _game.GroundCombat.Runner)) with { Suited = true };
            var fight = clash.Start(5, map, new[] { Group(1001, 0, InteriorMap.Outside, "assault-section"), Group(1002, 0, InteriorMap.Outside, "assault-section"), Group(2001, 1, map.Rooms.First(r => r.Objective).Id, "rifle-section") });
            colony.SetDataBlob(new InteriorFightDB
            {
                Fight = fight, StructureId = InteriorMaps.ColonyLayoutId, Started = colony.StarSysDateTime, Factions = new[] { _faction, colony.FactionOwnerID }, Frames = { fight },
                Parties = new() { new AssaultParty(1, 0, -1, "Attackers"), new AssaultParty(2, 1, -1, "Militia") },
            });
            window.Open(colony.Id);
            screen.Frame(3);
            Save(name.ToLowerInvariant().Replace(' ', '-'));
        }

        var faction = _game.Factions[_faction];
        var near = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipTroopsDB>()).First(s => s.FactionOwnerID == _faction).Blob<PositionDB>().Parent!;
        foreach (string name in new[] { "freighter", "dropship", "starship" })
        {
            var ship = ShipFactory.CreateShip(faction.Blob<FactionInfoDB>().ShipDesigns.Values.Single(d => d.UniqueID == "default-ship-design-" + name), faction, near, name);
            if (ShipBoarding.MapOf(ship) is not { } map)
                continue;
            InteriorGroup Group(int id, int side, int room, string design) => clash.Group(side, room, GroupState.Fresh(id, _game.StartingGameData.GroundGroups[design], 1, default, 0, 0, _game.GroundCombat.Runner));
            var fight = clash.Start(5, map, new[] { Group(1001, 0, InteriorMap.Outside, "assault-section"), Group(1002, 0, InteriorMap.Outside, "assault-section"), Group(2001, 1, map.Rooms.First(r => r.Objective).Id, "rifle-section") });
            ship.SetDataBlob(new InteriorFightDB
            {
                Fight = fight, Started = ship.StarSysDateTime, Factions = new[] { _faction, _faction }, Frames = { fight },
                Parties = new() { new AssaultParty(1, 0, -1, "Boarders"), new AssaultParty(2, 1, -1, "Crew") },
            });
            window.Open(ship.Id);
            screen.Frame(3);
            Save(name);
        }

        foreach (bool ship in new[] { true, false })
        {
            var player = new InteriorPlayer(View(ship));
            var scene = new InteriorScene3D(View(ship));
            player.Seek(5.65);
            scene.Paint(900, 560, player, null, 0, -1);
            foreach (bool turns in new[] { false, true })
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 40; i++)
                {
                    if (turns)
                        scene.Camera.Orbit(new Vector2(2, 0));
                    scene.Paint(900, 560, player, null, i / 40.0, -1);
                }
                TestContext.Out.WriteLine($"{(ship ? "ship" : "colony")}, camera {(turns ? "turning" : "at rest")}: {watch.Elapsed.TotalMilliseconds / 40:0.0} ms a picture");
            }
        }
        window.SetActive(false);
    }

    /// <summary>
    /// Item 64 round 3, slice 7: a siege with a saved layout draws its curved roads, their straight bridges and the terrain's rivers on the
    /// ground, where the rooms' centres put the layout, and the scene still paints cleanly with turned rooms.
    /// </summary>
    [Test]
    public void TheSiegeGround_DrawsTheSavedCurvedRoadsBridgesAndRivers()
    {
        var rooms = _colony.Rooms;
        double x0 = rooms.Min(r => r.XM), x1 = rooms.Max(r => r.XM), y = rooms.Average(r => r.YM);
        // A road bending round below the rooms, a bridge on it, and a river across it.
        var road = new[] { new ColonyPointView(x0 - 40, y - 60), new ColonyPointView((x0 + x1) / 2, y - 90), new ColonyPointView(x1 + 40, y - 60) };
        var bridge = new ColonyBridgeView(new ColonyPointView((x0 + x1) / 2 - 10, y - 90), new ColonyPointView((x0 + x1) / 2 + 10, y - 90));
        var river = new[] { new ColonyPointView((x0 + x1) / 2, y - 200), new ColonyPointView((x0 + x1) / 2 + 5, y - 90), new ColonyPointView((x0 + x1) / 2, y + 200) };
        var view = _colony with
        {
            Rooms = rooms.Select(r => r with { HeadingRad = 0.6 }).ToList(),
            Ways = new[] { new ColonyWayView("way-0", "Road", 8, road, new[] { bridge }, null, null) },
            Rivers = new[] { new ColonyWaterLineView("River", 12, river) },
        };
        var scene = new InteriorScene3D(view);
        var layout = new InteriorLayout(view, default, new Vector2(scene.Relief.LengthM, scene.Relief.WidthM));

        var (line, half) = layout.LineFromMetres(road, 4);
        Assert.That(line, Has.Length.EqualTo(3), "the road's bend is kept");
        Assert.That(line[1], Is.EqualTo(layout.FromMetres(road[1].X, road[1].Y)));
        Assert.That(half, Is.GreaterThanOrEqualTo(1.5f));
        Assert.That(InteriorLayout.Near((line[0] + line[1]) / 2, line, half), Is.True, "on the road between its first two points");
        Assert.That(InteriorLayout.Near(line[1] + new Vector2(0, 10 * half + 10), line, half), Is.False, "well off it");

        var player = new InteriorPlayer(view);
        player.Seek(0);
        scene.Paint(360, 240, player, null, 0, -1);
        Assert.That(scene.Picture.Pixels.Distinct().Count(), Is.GreaterThan(1000));
    }

    /// <summary>
    /// Item 64 R3 follow-up B: a facility room turned on the colony's saved layout is drawn turned at its <c>HeadingRad</c>: its plan shape's
    /// corners and walls run at that angle (the plan's y runs south, so the other way round there), it holds what is inside its turned walls
    /// and not a corner of its unturned box, its floor edge in the picture is turned too, and the scene paints cleanly.
    /// </summary>
    [Test]
    public void ATurnedFacilityRoom_IsDrawnTurnedAtItsSavedHeading()
    {
        const double heading = 0.6;
        var view = _colony with { Rooms = _colony.Rooms.Select(r => r with { HeadingRad = heading }).ToList() };
        var scene = new InteriorScene3D(view);
        var layout = new InteriorLayout(view, default, new Vector2(scene.Relief.LengthM, scene.Relief.WidthM));

        foreach (var room in view.Rooms)
        {
            var shape = layout.Rooms[room.Id];
            Assert.That(shape.Turn, Is.EqualTo(-(float)heading).Within(1e-6f), room.Name);
            var corners = shape.Corners();
            var along = corners[1] - corners[0];
            Assert.That(MathF.Atan2(along.Y, along.X), Is.EqualTo(-(float)heading).Within(1e-4f), $"{room.Name}: its first wall runs at the heading");
            Assert.That(Vector2.Distance(corners[0], corners[2]), Is.EqualTo(2 * shape.Half.Length()).Within(1e-2f), $"{room.Name}: turned, not stretched");
            Assert.That(shape.Contains(shape.Centre), Is.True);
            Assert.That(corners.All(c => shape.Contains(Vector2.Lerp(shape.Centre, c, 0.98f))), Is.True, $"{room.Name}: inside its turned corners");
            Assert.That(shape.Contains(shape.Centre + shape.Half * 0.99f), Is.False, $"{room.Name}: not the corner of its unturned box");
            Assert.That(Vector2.Distance(shape.Edge(along), shape.Centre), Is.EqualTo(shape.Half.X).Within(1e-2f), $"{room.Name}: its edge along its length");

            var (from, to) = scene.NearEdge(room.Id);
            var edge = Vector2.Normalize(new Vector2(to.X - from.X, to.Y - from.Y));
            Assert.That(MathF.Min(MathF.Abs(edge.X), MathF.Abs(edge.Y)), Is.GreaterThan(0.3f), $"{room.Name}: its floor edge in the picture is turned");
        }

        var player = new InteriorPlayer(view);
        player.Seek(0);
        scene.Paint(360, 240, player, null, 0, -1);
        Assert.That(scene.Picture.Pixels.Distinct().Count(), Is.GreaterThan(1000));
    }
}
