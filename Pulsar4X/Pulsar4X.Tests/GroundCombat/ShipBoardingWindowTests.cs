using System;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Boarding as a player of the Ground Combat Test start orders and sees it, drawn without a display.</summary>
[TestFixture]
[NonParallelizable]
public class ShipBoardingWindowTests
{
    static void Run(Game game, TimeSpan time)
    {
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + time);
        Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.ExceptionText ?? "");
    }

    static (Game Game, int Faction) Start()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        created.Game.Settings.EnforceSingleThread = true;
        return (created.Game, created.Faction.Id);
    }

    static InteriorPlayer Player() => (InteriorPlayer)typeof(GroundSiegeWindow).GetField("_player", HeadlessClient.Any)!.GetValue(GroundSiegeWindow.GetInstance())!;

    /// <param name="ways">Whether the ways between rooms have to lead round the others; in a picture too small for the ship they may not.</param>
    static void AssertClear(GroundInteriorView view, Vector2 size, bool ways = true)
    {
        AssertLikeTheDesign(view, size, ways);
        var layout = new InteriorLayout(view, default, size);
        for (int a = 0; a < layout.Rooms.Length; a++)
        {
            var room = layout.Rooms[a];
            Assert.That(room.Centre.X - room.Half.X >= 0 && room.Centre.X + room.Half.X <= size.X && room.Centre.Y - room.Half.Y >= 0 && room.Centre.Y + room.Half.Y <= size.Y, Is.True, "all of it is in the picture");
            Assert.That(room.Half.X * 2, Is.GreaterThanOrEqualTo(InteriorLayout.Token.X + 10), $"{view.Rooms[a].Name} has room for a group");
            Assert.That(room.Half.Y * 2, Is.GreaterThanOrEqualTo(34 + InteriorLayout.Token.Y), $"{view.Rooms[a].Name} has room for its name and a group");
            for (int b = a + 1; b < layout.Rooms.Length; b++)
            {
                var apart = Vector2.Abs(room.Centre - layout.Rooms[b].Centre) - room.Half - layout.Rooms[b].Half;
                Assert.That(MathF.Max(apart.X, apart.Y), Is.GreaterThanOrEqualTo(8), $"{view.Rooms[a].Name} and {view.Rooms[b].Name} are apart");
            }
        }
        Assert.That(layout.Passages, Has.Length.EqualTo(view.Passages.Count));
        foreach (var frame in view.Frames)
            foreach (var (at, group) in layout.Places(frame).Zip(frame.Groups))
                Assert.That(group.Room < 0 ? layout.Rooms.All(r => !r.Contains(at)) : layout.Rooms[group.Room].Contains(at), Is.True, "everybody is drawn where they are");
    }

    /// <summary>Rooms keep the order that they have in the design, along the ship and across it, and are in its hull; no way between two leads over a third.</summary>
    static void AssertLikeTheDesign(GroundInteriorView view, Vector2 size, bool ways)
    {
        var layout = new InteriorLayout(view, default, size);
        double Width(int room) => view.Rooms[room].WidthM > 0 ? view.Rooms[room].WidthM : Math.Cbrt(view.Rooms[room].VolumeM3);
        for (int a = 0; a < layout.Rooms.Length; a++)
            for (int b = 0; b < layout.Rooms.Length; b++)
            {
                string both = $"{view.Rooms[a].Name} and {view.Rooms[b].Name}";
                if (view.Rooms[a].XM > view.Rooms[b].XM + 0.2)
                    Assert.That(layout.Rooms[a].Centre.X, Is.GreaterThan(layout.Rooms[b].Centre.X - 0.1f), $"{both}: the bow is to the right");
                if (view.Rooms[a].YM > view.Rooms[b].YM + 0.2 + 0.25 * Math.Min(Width(a), Width(b)))
                    Assert.That(layout.Rooms[a].Centre.Y, Is.LessThan(layout.Rooms[b].Centre.Y + 0.1f), $"{both}: port is at the top");
                if (layout.DeckOf(a) > 0 && layout.DeckOf(b) < 0 && Math.Abs(view.Rooms[a].XM - view.Rooms[b].XM) < 0.1)
                    Assert.That(layout.Rooms[a].Centre.Y, Is.LessThan(layout.Rooms[b].Centre.Y), $"{both}: the upper deck is above");
            }
        foreach (var p in view.Passages.Where(_ => ways))
        {
            var way = layout.Passages[p.Id];
            var path = way.Round ?? new[] { way.From, way.To };
            for (int r = 0; r < layout.Rooms.Length; r++)
                if (r != p.RoomA && r != p.RoomB)
                    Assert.That(path.Zip(path.Skip(1)).Any(s => layout.Rooms[r].Meets(s.First, s.Second)), Is.False, $"passage {p.Id} ({p.RoomA} to {p.RoomB}) leads over {view.Rooms[r].Name}");
        }
        if (view.Hull == null)
            return;
        var plan = new ShipPlan(view, default, size);
        foreach (var r in view.Rooms)
        {
            var (centre, half) = (layout.Rooms[r.Id].Centre, r.Straddles ? Vector2.Zero : layout.Rooms[r.Id].Half);
            foreach (var corner in new[] { -half, half, half with { X = -half.X }, half with { Y = -half.Y } })
                Assert.That(r.Straddles || plan.InHull(centre + corner), Is.True, $"{r.Name} is in the hull");
        }
        Assert.That(plan.Hull.All(p => p.X >= 0 && p.X <= size.X && p.Y >= 0 && p.Y <= size.Y), Is.True, "all of the hull is in the picture");
    }

    [Test]
    public void BoardShip_IsOrderedAndWatched_LiveAndPlayedBack()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        var before = screen.Client.GetGroundForces();
        var ship = before.TroopShips.Single();
        Assert.That((ship.Name, ship.Doing, ship.BoardsId), Is.EqualTo((GroundCombatTestStart.ShipName, "aboard", -1)));
        var target = ship.Targets.Single(t => t.Name == GroundCombatTestStart.EnemyShipName);
        Assert.That(target.Refusal, Is.Empty);
        Assert.That(target.DistanceKm, Is.InRange(10, 200));
        Assert.That(before.Sieges.Any(s => s.IsShip), Is.False);
        var forces = GroundForcesWindow.GetInstance();
        forces.Open("");
        screen.Frame(3);

        Assert.That(screen.Client.SubmitCommandAsync(new BoardShipCommand(ship.ShipId, ship.ShipId)).Result.RejectionReason, Is.EqualTo("That ship is not hostile."));
        var order = screen.Client.SubmitCommandAsync(new BoardShipCommand(ship.ShipId, target.ShipId)).Result;
        Assert.That(order.Accepted, Is.True, order.RejectionReason);
        Assert.That(screen.Client.GetGroundForces().TroopShips.Single().Doing, Does.StartWith("on their way to board " + GroundCombatTestStart.EnemyShipName));
        Run(game, TimeSpan.FromMinutes(game.GroundCombat.Rules.Boarding!.TransitMinutes + 1.6));
        screen.Frame(3);
        Assert.That(screen.Client.GetGroundForces().TroopShips.Single().Doing, Is.EqualTo("fighting inside " + GroundCombatTestStart.EnemyShipName));
        forces.SetActive(false);

        var siege = screen.Client.GetGroundForces().Sieges.Single(s => s.IsShip);
        Assert.That((siege.ColonyId, siege.Over, siege.YourSide, siege.BodyName), Is.EqualTo((target.ShipId, false, (int?)0, "Earth")));
        var window = GroundSiegeWindow.GetInstance();
        window.Open(target.ShipId);
        screen.Frame(3);
        Assert.That((Player().Follows, Player().AtEnd, Player().View.IsShip), Is.EqualTo((true, true, true)));
        Assert.That(Player().View.Rooms, Has.Count.GreaterThan(4));
        Assert.That(Player().View.Rooms.Any(r => r.Objective), Is.True);

        for (int i = 0; i < 70 && !screen.Client.GetGroundForces().Sieges.Single(s => s.IsShip).Over; i++)
            Run(game, TimeSpan.FromMinutes(1));
        window.Open(target.ShipId);
        var view = Player().View;
        TestContext.Out.WriteLine($"{view.State} after {view.Beats} beats, {view.Rooms.Count} rooms, {view.Charges.Count} charges, {view.Shots.Count} shots");
        Assert.That((view.Over, view.Now), Is.EqualTo((true, (InteriorFrame?)null)));
        Assert.That(view.Beats, Is.GreaterThan(3), "there is something to watch");
        Assert.That(view.Charges, Is.Not.Empty);
        Assert.That(view.Hull, Is.Not.Null, "the hull of its design is drawn");
        Assert.That(view.Log.Any(l => l.Text.Contains("building") || l.Text.Contains("colony")), Is.False);
        AssertClear(view, new Vector2(800, 600));
        Player().Play();
        screen.Frame(90);
        Assert.That(Player().At, Is.GreaterThan(1));
        for (int beat = 0; beat < view.Beats; beat++)
        {
            Player().Seek(beat + 0.3);
            screen.Frame();
        }
        window.SetActive(false);
        forces.Open("");
        screen.Frame(3);
        forces.SetActive(false);
    }

    /// <summary>Every class of ship that people can fight in, large ones with many compartments too, has a picture in which nothing is hidden.</summary>
    [Test]
    public void TheRoomsOfEveryShip_AreApart()
    {
        var (game, factionId) = Start();
        var faction = game.Factions[factionId];
        var rolling = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipTroopsDB>()).First(s => s.FactionOwnerID == factionId);
        int most = 0;
        foreach (var design in faction.Blob<FactionInfoDB>().ShipDesigns.Values.Append(rolling.Blob<ShipInfoDB>().Design).ToList())
        {
            var ship = ShipFactory.CreateShip(design, faction, rolling.Blob<PositionDB>().Parent!, design.Name);
            if (ShipBoarding.MapOf(ship) is not { } map)
                continue;
            most = Math.Max(most, map.Rooms.Count);
            TestContext.Out.WriteLine($"{design.UniqueID}: {map.Rooms.Count} rooms, {map.Passages.Count} passages");
            var view = ViewOf(map, design);
            Assert.That(view.Hull, Is.Not.Null);
            foreach (var size in new[] { new Vector2(900, 540), new Vector2(1500, 900), new Vector2(790, 540), new Vector2(600, 460) })
                AssertClear(view, size, map.Rooms.Count <= 10 || size.X >= 900);
            // The design has changed since.
            AssertClear(ViewOf(map, null), new Vector2(790, 540));
        }
        Assert.That(most, Is.GreaterThan(4));

        // A very long one: forty compartments in three rows.
        var rooms = Enumerable.Range(0, 40).Select(i => new InteriorRoomView(i, $"Compartment {i}", 40 + i * i, i / 3 * 6, i % 3 * 4 - 4, i == 39)).ToList();
        var passages = rooms.Skip(1).Select(r => new InteriorPassageView(r.Id - 1, r.Id % 3 == 0 ? r.Id - 3 : r.Id - 1, r.Id, true)).Append(new InteriorPassageView(39, 0, -1, true)).ToList();
        AssertClear(GroundInteriorView.None(1, "") with { IsShip = true, Rooms = rooms.Select(r => r with { LengthM = 5.5, WidthM = 3.5 }).ToList(), Passages = passages }, new Vector2(1100, 540));
        AssertClear(GroundInteriorView.None(1, "") with { IsShip = true, Rooms = rooms, Passages = passages }, new Vector2(790, 540), ways: false);
    }

    [Test]
    public void TheGunship_LooksLikeItsDesign()
    {
        var (game, factionId) = Start();
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).First(s => s.Blob<ShipInfoDB>().Design.UniqueID == "default-ship-design-gunship");
        var view = ViewOf(ShipBoarding.MapOf(ship)!, ship.Blob<ShipInfoDB>().Design);
        var layout = new InteriorLayout(view, default, new Vector2(790, 540));
        string PartName(string id) => game.StartingGameData.ComponentDesigns[id].Name;
        RoomShape Room(string id) => layout.Rooms[view.Rooms.Single(r => r.Name.StartsWith(PartName(id))).Id];
        var bridge = Room("default-design-bridge-well");
        var engines = view.Rooms.Where(r => r.Name.StartsWith(PartName("default-design-NTR1.8"))).ToList();
        Assert.That(engines, Has.Count.EqualTo(4));
        Assert.That(layout.Rooms.Max(r => r.Centre.X), Is.EqualTo(bridge.Centre.X), "the bridge is at the bow");
        float stern = layout.Rooms.Where((_, i) => engines.All(e => e.Id != i)).Min(r => r.Centre.X - r.Half.X);
        Assert.That(engines.Select(e => layout.Rooms[e.Id].Centre.X + layout.Rooms[e.Id].Half.X), Is.All.LessThan(stern), "the engines are at the stern");
        // Of the ring of engines: port, the upper, the lower, starboard.
        Assert.That(engines.OrderBy(e => layout.Rooms[e.Id].Centre.Y).Select(e => layout.DeckOf(e.Id)), Is.EqualTo(new[] { 0, 1, -1, 0 }));
        Assert.That(engines.MinBy(e => layout.Rooms[e.Id].Centre.Y)!.YM, Is.GreaterThan(1));
        var (hold, reactor) = (Room("default-design-cargo-hold-1t"), Room("default-design-reactor-72t"));
        Assert.That(hold.Half.Y, Is.GreaterThan(1.4f * reactor.Half.Y), "large rooms are large");
    }

    /// <summary>Domes, bunkers and hab blocks stand as in their plans, all to one scale and with north up, and have no hull.</summary>
    [Test]
    public void TheBuildingsOfColonies_StandAsInTheirPlans()
    {
        var (game, _) = Start();
        Assert.That(game.StartingGameData.GroundStructures, Has.Count.EqualTo(3));
        foreach (var plan in game.StartingGameData.GroundStructures.Values)
        {
            var view = Bare(InteriorMaps.Of(plan, default, game.GroundCombat.Rules.Interior!)) with { IsShip = false };
            var layout = new InteriorLayout(view, default, new Vector2(800, 600));
            Assert.That((layout.Hull.Length, layout.Fittings.Count), Is.EqualTo((0, 0)));
            Vector2 Plan(int room) => new((float)view.Rooms[room].XM, -(float)view.Rooms[room].YM);
            int far = Enumerable.Range(1, view.Rooms.Count - 1).MaxBy(r => Vector2.Distance(Plan(r), Plan(0)));
            float scale = Vector2.Distance(layout.Rooms[far].Centre, layout.Rooms[0].Centre) / Vector2.Distance(Plan(far), Plan(0));
            foreach (var room in view.Rooms)
                Assert.That(Vector2.Distance(layout.Rooms[room.Id].Centre - layout.Rooms[0].Centre, (Plan(room.Id) - Plan(0)) * scale), Is.LessThan(0.5f), $"{plan.UniqueID}: {room.Name}");
            Assert.That(layout.Passages.All(p => p.Round == null), Is.True);
        }
    }

    /// <summary>Rooms without a design round them, and a picture that is too small for all of them: still none hides another.</summary>
    [Test]
    public void TooManyRooms_BecomeSmaller()
    {
        var rooms = Enumerable.Range(0, 80).Select(i => new InteriorRoomView(i, $"Compartment {i}", 60, i / 4 * 5, i % 4 * 5, i == 0)).ToList();
        var layout = new InteriorLayout(GroundInteriorView.None(1, "") with { IsShip = true, Rooms = rooms }, default, new Vector2(500, 350));
        for (int a = 0; a < rooms.Count; a++)
            for (int b = a + 1; b < rooms.Count; b++)
            {
                var apart = Vector2.Abs(layout.Rooms[a].Centre - layout.Rooms[b].Centre) - layout.Rooms[a].Half - layout.Rooms[b].Half;
                Assert.That(MathF.Max(apart.X, apart.Y), Is.GreaterThan(0), $"{a} and {b}");
            }
    }

    static GroundInteriorView ViewOf(InteriorMap map, ShipDesign? design) =>
        GroundInteriorProjector.DesignOf(map, design?.Layout) is { } drawn ? Bare(map) with { Rooms = drawn.Rooms, Hull = drawn.Hull } : Bare(map);

    static GroundInteriorView Bare(InteriorMap map) => GroundInteriorView.None(1, "") with
    {
        IsShip = true, Rooms = map.Rooms.Select(r => new InteriorRoomView(r.Id, r.Name, r.VolumeM3, r.CentreM.X, r.CentreM.Y, r.Objective)).ToList(),
        Passages = map.Passages.Select(p => new InteriorPassageView(p.Id, p.RoomA, p.RoomB, p.Kind == Pulsar4X.Blueprints.PassageKind.Door)).ToList(),
    };

    /// <summary>Pictures of ships of several designs at the start of a fight in them, in the folder for temporary files. It checks nothing, it is for looking at.</summary>
    [Test, Explicit, Category("Slow")]
    public void DrawDesigns()
    {
        var (game, factionId) = Start();
        using var screen = new HeadlessClient(game, factionId);
        var faction = game.Factions[factionId];
        var rolling = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipTroopsDB>()).First(s => s.FactionOwnerID == factionId);
        var designs = faction.Blob<FactionInfoDB>().ShipDesigns.Values.ToList();
        var ships = new (string Name, Entity Ship)[] { ("rolling-thunder", rolling), ("sand-viper", null!), ("freighter", null!), ("dropship", null!), ("starship", null!) };
        var runner = game.GroundCombat.Runner;
        var clash = new InteriorClash(runner);
        foreach (var (name, known) in ships)
        {
            var ship = known ?? ShipFactory.CreateShip(designs.Single(d => d.UniqueID == "default-ship-design-" + (name == "sand-viper" ? "gunship" : name)), faction, rolling.Blob<PositionDB>().Parent!, name);
            if (ShipBoarding.MapOf(ship) is not { } map)
                continue;
            InteriorGroup Group(int id, int side, int room, string design) => clash.Group(side, room, GroupState.Fresh(id, game.StartingGameData.GroundGroups[design], 1, default, 0, 0, runner));
            var fight = clash.Start(5, map, new[] { Group(1001, 0, InteriorMap.Outside, "assault-section"), Group(1002, 0, InteriorMap.Outside, "assault-section"), Group(2001, 1, map.Rooms.First(r => r.Objective).Id, "rifle-section") });
            ship.SetDataBlob(new InteriorFightDB
            {
                Fight = fight, Started = ship.StarSysDateTime, Factions = new[] { factionId, factionId }, Frames = { fight },
                Parties = new() { new AssaultParty(1, 0, -1, "Boarders"), new AssaultParty(2, 1, -1, "Crew") },
            });
            var window = GroundSiegeWindow.GetInstance();
            window.Open(ship.Id);
            screen.Frame(5);
            screen.Save(Path.Combine(Path.GetTempPath(), $"ground-ship-layout-{name}.png"));
            window.SetActive(false);
        }
    }

    /// <summary>Pictures of the boarding, in the folder for temporary files. It checks nothing, it is for looking at.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        var (game, faction) = Start();
        using var screen = new HeadlessClient(game, faction);
        void Save(string name) => screen.Save(Path.Combine(Path.GetTempPath(), $"ground-ship-layout-fight-{name}.png"));
        FunctionBar.GetInstance().SetActive();
        var forces = GroundForcesWindow.GetInstance();
        forces.Open("");
        screen.Frame(5);
        Save("forces-ready");
        var ship = screen.Client.GetGroundForces().TroopShips.Single();
        int target = ship.Targets.First(t => t.Refusal.Length == 0).ShipId;
        Assert.That(screen.Client.SubmitCommandAsync(new BoardShipCommand(ship.ShipId, target)).Result.Accepted, Is.True);
        Run(game, TimeSpan.FromMinutes(game.GroundCombat.Rules.Boarding!.TransitMinutes + 1.6));
        forces.Open("");
        screen.Frame(5);
        Save("forces-live");
        forces.SetActive(false);
        var window = GroundSiegeWindow.GetInstance();
        window.Open(target);
        screen.Frame(5);
        Save("live");
        for (int i = 0; i < 70 && !screen.Client.GetGroundForces().Sieges.Single(s => s.IsShip).Over; i++)
            Run(game, TimeSpan.FromMinutes(1));
        window.Open(target);
        var view = Player().View;
        foreach (var line in view.Log)
            TestContext.Out.WriteLine($"{line.Beat}: {line.Text}");
        for (int beat = 0; beat < view.Beats; beat++)
        {
            Player().Seek(beat + 0.35);
            screen.Frame(3);
            Save($"beat-{beat:00}");
        }
        Player().Seek(view.Beats);
        screen.Frame(3);
        Save("end");
        window.SetActive(false);
        forces.Open("");
        screen.Frame(5);
        Save("forces-after");
    }
}
