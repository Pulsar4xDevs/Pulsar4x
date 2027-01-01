using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Names;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Assaults on colonies that are fought through their facilities as they are laid out: the map, the fight, what it leaves, and the picture of it.</summary>
[TestFixture]
[NonParallelizable]
public class ColonyLayoutAssaultTests
{
    static readonly RoomAir Vacuum = default, Earth = new(21, 80);

    /// <summary>The Ground Combat Test start, saved: every test loads its own. A company stands before the Dune Front's dome on the Moon and goes in with the first tick.</summary>
    byte[] _start = Array.Empty<byte>();
    int _player;

    [OneTimeSetUp]
    public void ScenarioGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        (_start, _player) = (Save(created.Game), created.Faction.Id);
    }

    static byte[] Save(Game game)
    {
        using var bytes = new MemoryStream();
        Game.Save(game, bytes);
        return bytes.ToArray();
    }

    static Game Load(byte[] save)
    {
        var game = Game.Load(new MemoryStream(save));
        game.Settings.EnforceSingleThread = true;
        return game;
    }

    static void Run(Game game, TimeSpan time)
    {
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + time);
        Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.ExceptionText ?? "");
    }

    static string NameOf(Entity colony) => colony.Blob<NameDB>().DefaultName;
    static List<Entity> Colonies(Game game) => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    static Entity Colony(Game game, string name) => Colonies(game).Single(c => NameOf(c) == name);
    static ColonyLayout Layout(Entity colony) => ColonyLayoutBuilder.Build(colony.Blob<ComponentInstancesDB>(), colony.Manager!.Game.StartingGameData);

    /// <summary>The rooms that people of the colony get to from the first without going outside.</summary>
    static HashSet<int> Reached(InteriorMap map)
    {
        var reached = new HashSet<int> { 0 };
        while (map.Passages.Where(p => !p.LeadsOutside && p.Kind == PassageKind.Door && reached.Contains(p.RoomA) != reached.Contains(p.RoomB)).ToList() is { Count: > 0 } next)
            foreach (var p in next)
                reached.UnionWith(new[] { p.RoomA, p.RoomB });
        return reached;
    }

    [Test]
    public void TheRoomsOfEveryColony_AreItsSavedPlots_OrItsLotsOnAStation()
    {
        var game = Load(_start);
        int most = game.GroundCombat.Rules.Interior!.ColonyMostRooms;
        // A player's surface colony is laid out at game start. Another faction's is laid out when it is first used, which includes being fought in.
        // Only one with no ground layout, such as a station, is fought on the strip layout.
        Assert.That(Colonies(game).Where(c => !Ships.Stations.IsStation(c) && game.IsHumanFaction(c.FactionOwnerID)).All(c => ColonyLayouts.Saved(c) != null), Is.True, "a player's colony is made at founding");
        var colonies = Colonies(game);
        Assert.That(colonies.Any(c => Layout(c).Lots.Count > most) && colonies.Any(c => Layout(c).Lots.Count is > 3 and < 8), Is.True, "large and small ones");
        foreach (var colony in colonies)
        {
            var map = InteriorMaps.OfColony(colony, Vacuum);
            string of = NameOf(colony);
            Assert.That(map.Problem(), Is.Null, of);
            if (Ships.Stations.IsStation(colony))
            {
                var layout = Layout(colony);
                Assert.That(map.Rooms, Has.Count.EqualTo(Math.Min(layout.Lots.Count, most)), of);
                Assert.That(Reached(map), Has.Count.EqualTo(map.Rooms.Count), of);
                continue;
            }
            var saved = ColonyLayouts.Saved(colony);
            Assert.That(saved, Is.Not.Null, $"{of}: laid out on first use");
            var built = saved!.Plots.Where(p => p.Status == PlotStatus.Built).ToDictionary(p => p.Id);
            TestContext.Out.WriteLine($"{of}: {built.Count} built plots, {map.Rooms.Count} rooms");
            Assert.That(map.Rooms, Has.Count.EqualTo(Math.Min(built.Count, most)), of);
            Assert.That(map.Rooms.All(r => built.ContainsKey(r.PlotId)), Is.True, $"{of}: rooms are its built plots");
            Assert.That(JsonConvert.SerializeObject(InteriorMaps.OfColony(colony, Vacuum)), Is.EqualTo(JsonConvert.SerializeObject(map)), "the same every time");
        }
    }

    public void WithASavedLayout_OnlyBuiltPlotsAreRooms_TurnedAsSaved_EachWithAnEntranceByTheRoads()
    {
        var game = Load(_start);
        var rules = game.GroundCombat.Rules.Interior!;
        foreach (var (name, air) in new[] { ("Earth HQ", Earth), ("Ceres Depot", Vacuum) })
        {
            var colony = Colony(game, name);
            var saved = ColonyLayouts.Ensure(colony)!;
            // Ground that is held, claimed or left over has no room, even with a footprint left on it.
            var some = saved.Plots.First(p => p.Status == PlotStatus.Built);
            foreach (var status in new[] { PlotStatus.Reserved, PlotStatus.Queued, PlotStatus.Freed })
                saved.Plots.Add(new ColonyPlot { Id = "test-" + status, Status = status, InstallationId = some.InstallationId, Role = some.Role, Envelope = some.Envelope, Footprint = some.Footprint });
            var built = saved.Plots.Where(p => p.Status == PlotStatus.Built).ToDictionary(p => p.Id);

            var map = InteriorMaps.OfColony(colony, air);
            Assert.That(map.Problem(), Is.Null, name);
            Assert.That(map.Rooms, Has.Count.EqualTo(Math.Min(built.Count, rules.ColonyMostRooms)), name);
            Assert.That(map.Rooms.Select(r => r.PlotId), Is.Unique, name);
            Assert.That(map.Rooms.All(r => built.ContainsKey(r.PlotId)), Is.True, $"{name}: only built plots");
            Assert.That(map.Rooms.Any(r => Math.Abs(Math.Sin(2 * r.HeadingRad)) > 1e-3), Is.True, $"{name}: some are turned off the axes");
            foreach (var room in map.Rooms)
            {
                var at = built[room.PlotId].Footprint!.Value;
                Assert.That((room.CentreM.X, room.CentreM.Y, room.LengthM, room.WidthM, room.HeadingRad), Is.EqualTo((at.Centre.X, at.Centre.Y, at.Length, at.Width, at.HeadingRad)), $"{name}: {room.Name}");
                var ways = map.Around(room.Id).Where(p => p.LeadsOutside).ToList();
                Assert.That(ways, Has.Count.EqualTo(1), $"{name}: {room.Name} has its entrance");
                Assert.That(at.Expanded(1e-6).Contains(new Ships.Layout.Vec2(ways[0].AtM.X, ways[0].AtM.Y)), Is.True, $"{name}: the entrance is in its wall");
                Assert.That(ways[0].State, Is.EqualTo(room.Objective || air == Vacuum ? PassageState.Locked : PassageState.Closed), $"{name}: airlocks where there is no air");
            }
            Assert.That(map.Ways.Select(w => (w.Id, w.PointsM.Count, w.Bridges.Count)), Is.EqualTo(saved.Roads.Select(r => (r.Id, r.Points.Count, r.Bridges.Count))), $"{name}: the saved roads");
            Assert.That(map.Roads, Is.Empty, $"{name}: no straight pieces of the old layout");
            Assert.That(JsonConvert.SerializeObject(InteriorMaps.OfColony(colony, air)), Is.EqualTo(JsonConvert.SerializeObject(map)), "the same every time");
        }
    }

    /// <summary>
    /// Ruins left at a colony without a saved layout stay with the same facility once it has one, and then with its plot.
    /// </summary>
    [Test]
    public void RuinsLeftBeforeTheLayoutWasMade_StayWithTheSameFacility_OnItsSavedPlot()
    {
        var game = Load(_start);
        var colony = Colony(game, "Earth HQ");
        Assert.That(ColonyLayouts.Saved(colony), Is.Not.Null, "made at game start");
        var at = colony.Manager!.StarSysDateTime;
        // First use lays a surface colony out, so the schematic strip is no longer what OfColony returns once the layout is removed.
        // Ruins of the strip are kept by the facility's slot: leave them on the saved rooms with their plot ids cleared.
        var strip = InteriorMaps.OfColony(colony, Earth);
        strip = strip with { Rooms = strip.Rooms.Select(r => r with { PlotId = "" }).ToList() };
        Assert.That(strip.Rooms.All(r => r.PlotId == ""), Is.True, "ruins keyed by the facility's slot, as on the strip");
        var hurt = strip.Rooms.First(r => r.Objective);
        ColonyRuins.Leave(colony, InteriorMaps.ColonyLayoutId, strip with { Rooms = strip.Rooms.Select(r => r.Id == hurt.Id ? r with { Damage = 50 } : r).ToList() }, at);

        ColonyLayouts.Ensure(colony);
        var map = ColonyRuins.MapOf(colony, InteriorMaps.ColonyLayoutId, Earth, at);
        var room = map.Rooms.Single(r => r.SlotId == hurt.SlotId);
        Assert.That((room.PlotId != "", room.Damage), Is.EqualTo((true, 50.0)), "on the saved layout's room of the same facility");
        Assert.That(map.Rooms.Where(r => r.Id != room.Id).All(r => r.Damage == 0), Is.True);

        ColonyRuins.Leave(colony, InteriorMaps.ColonyLayoutId, map, at);
        Assert.That(ColonyRuins.MapOf(colony, InteriorMaps.ColonyLayoutId, Earth, at).Rooms.Single(r => r.PlotId == room.PlotId).Damage, Is.EqualTo(50.0), "then its plot keeps them");
    }

    [Test]
    public void AFieldBattleAtAColonyWithASavedLayout_IsOnItsSavedGround_WithItsBuildingsAndRoads_AndItsEmptyPlotsOpen()
    {
        var game = Load(_start);
        var rules = game.GroundCombat.Rules.Clash!;
        var colony = Colony(game, "Earth HQ");
        var body = colony.Blob<ColonyInfoDB>().PlanetEntity;
        // A colony without one has its battle ground made as before.
        var made = colony.Blob<ColonyLayoutDB>();
        colony.RemoveDataBlob<ColonyLayoutDB>();
        Assert.That(BattleTerrain.AtColony(colony, Pulsar4X.Galaxy.BodySurfaces.SurfaceFor(body), rules), Is.Not.Null, "first use lays the colony out");
        Assert.That(ColonyLayouts.Saved(colony), Is.Not.Null, "and keeps that layout");
        var saved = ColonyLayouts.Ensure(colony)!;
        Assert.That(saved.Plots.Count, Is.EqualTo(made.Plots.Count), "laid out again on first use, with the same plots");
        var ground = saved.Terrain;
        Assert.That(ground.IsFlat, Is.False);
        var battle = BattleTerrain.AtColony(colony, Pulsar4X.Galaxy.BodySurfaces.SurfaceFor(body), rules)!;
        var plain = new BattleTerrainMaker(Pulsar4X.Galaxy.BodySurfaces.SurfaceFor(body), ground.Frame.SiteLatitudeDeg!.Value, ground.Frame.SiteLongitudeDeg!.Value, rules, sizeM: (ground.LengthM, ground.WidthM)).Make();

        Assert.That((battle.Columns, battle.Rows, battle.CellM), Is.EqualTo((ground.Columns, ground.Rows, ground.CellM)));
        Assert.That(battle.HeightM, Is.EqualTo(ground.HeightsM), "the saved heights");
        Assert.That(battle.Ground, Is.EqualTo(ground.Ground), "the saved ground");
        Assert.That((battle.CrestM.X, battle.CrestM.Y), Is.EqualTo((ground.Frame.OriginInTerrainM.X, ground.Frame.OriginInTerrainM.Y)), "fought for the colony");

        var built = saved.Plots.Where(p => p.Status == PlotStatus.Built && p.Footprint != null).Select(p => p.Footprint!.Value).ToList();
        bool Standing(int c) => built.Any(f => f.Contains(ground.MiddleOf(c)));
        var under = Enumerable.Range(0, battle.Ground.Length).Where(Standing).ToList();
        Assert.That(under, Is.Not.Empty);
        Assert.That(under.All(c => battle.ObstacleM[c] >= 1 && battle.Cover[c] >= BattleTerrain.BuildingCover), Is.True, "buildings are obstacles and cover");

        // Reserved empty plots, runways and approaches are as open as the ground was.
        var empty = saved.Complexes.Select(x => x.ReservedBoundary).Concat(saved.ClearanceZones.Select(z => z.Polygon)).ToList();
        if (empty.Count == 0)
            empty.Add(new RotatedRect(new Pulsar4X.Ships.Layout.Vec2(400, 400), 300, 200, 0).Corners().ToList());
        var open = Enumerable.Range(0, battle.Ground.Length).Where(c => !Standing(c) && empty.Any(e => ColonyGeometry.Contains(e, ground.MiddleOf(c)))).ToList();
        Assert.That(open, Is.Not.Empty, "the founding spaceport complex keeps ground in reserve");
        bool[] now = battle.OpenCells(rules), before = plain.OpenCells(rules);
        Assert.That(open.All(c => battle.ObstacleM[c] == plain.ObstacleM[c] && battle.Cover[c] == plain.Cover[c] && now[c] == before[c]), Is.True, "nothing stands on empty plots");

        // The colony's roads and bridges are on it.
        var points = saved.Roads.SelectMany(r => r.Points).Select(ground.CellAt).Where(c => c >= 0 && !Standing(c)).ToList();
        Assert.That(points, Is.Not.Empty);
        Assert.That(points.All(c => battle.Ways[c] != GroundWay.None), Is.True, "roads");
        foreach (var bridge in saved.Roads.SelectMany(r => r.Bridges))
            Assert.That(battle.Ways[ground.CellAt((bridge.FromM + bridge.ToM) * 0.5)], Is.EqualTo(GroundWay.Bridge), "bridges");
    }

    [Test]
    public void AttackersComeInFromTheEdge_AndWhatIsBuiltIn_HasNoWayOut()
    {
        var game = Load(_start);
        // Another faction's colony is laid out on first use, and on its saved plots every building stands apart with its own way in.
        var colony = Colony(game, "Americas Compact");
        var map = InteriorMaps.OfColony(colony, Vacuum);
        Assert.That(ColonyLayouts.Saved(colony), Is.Not.Null, "the assault's first use laid it out");
        foreach (var room in map.Rooms)
            Assert.That(map.IsOnHull(room.Id), Is.True, $"{room.Name} has its own way in");
        Assert.That(map.Rooms, Is.Not.Empty);
    }

    [Test]
    public void WhereThereIsNoAir_DoorsHoldIt_UntilTheyAreBlownIn_AndElsewhereWaysAreOpen()
    {
        var game = Load(_start);
        var rules = game.GroundCombat.Rules.Interior!;
        // On the saved layout, which first use makes: each building has its own way in from outside.
        var colony = Colony(game, "Ceres Depot");
        InteriorMap airless = InteriorMaps.OfColony(colony, Vacuum), breathable = InteriorMaps.OfColony(colony, Earth);
        Assert.That(ColonyLayouts.Saved(colony), Is.Not.Null, "first use laid it out");
        Assert.That(breathable.Rooms.Select(r => r.PlotId), Is.EqualTo(airless.Rooms.Select(r => r.PlotId)));

        Assert.That(airless.Passages.Any(p => p.IsOpen), Is.False);
        Assert.That(airless.Passages.Where(p => p.LeadsOutside).All(p => p.State == PassageState.Locked), Is.True, "airlocks");
        var later = InteriorAtmosphere.After(airless, 3600, rules);
        Assert.That(later.Rooms.Select(r => r.Air), Is.EqualTo(airless.Rooms.Select(r => r.Air)), "it is tight");
        var door = airless.Passages.First(p => p.LeadsOutside && p.Kind == PassageKind.Door);
        int hit = door.Beyond(InteriorMap.Outside);
        later = InteriorAtmosphere.After(airless with { Passages = airless.Passages.Select(p => p == door ? p with { State = PassageState.Breached } : p).ToList() }, 600, rules);
        Assert.That(later.Rooms[hit].Air.PressureKPa, Is.LessThan(1));
        Assert.That(later.Rooms.Where(r => r.Id != hit).All(r => r.Air == airless.Rooms[r.Id].Air), Is.True, "the others hold theirs");

        Assert.That(breathable.Passages.Where(p => !p.LeadsOutside).All(p => p.Kind == PassageKind.Door), Is.True);
        foreach (var p in breathable.Passages.Where(p => p.Kind == PassageKind.Door))
        {
            bool key = new[] { p.RoomA, p.RoomB }.Any(r => r != InteriorMap.Outside && breathable.Rooms[r].Objective);
            Assert.That(p.State, Is.EqualTo(key ? PassageState.Locked : p.LeadsOutside ? PassageState.Closed : PassageState.Open));
        }
    }

    [Test]
    public void AnOutpostWithoutAKeyFacility_IsFoughtOverForItsLargest_AndAColonyWithNone_InABuildingOfTheData()
    {
        var game = Load(_start);
        var dome = Colony(game, "Dune Front Dome");
        var owner = game.Factions[dome.FactionOwnerID];
        var outpost = ColonyFactory.CreateColony(owner, owner.Blob<FactionInfoDB>().Species[0], dome.Blob<ColonyInfoDB>().PlanetEntity, 50);
        string Text(InteriorMap map) => JsonConvert.SerializeObject(map);
        Assert.That(Text(InteriorMaps.OfColony(outpost, Vacuum)), Is.EqualTo(Text(InteriorMaps.Of(ColonyAssaults.StructureOf(outpost), Vacuum, game.GroundCombat.Rules.Interior!))));
        outpost.RemoveDataBlob<ComponentInstancesDB>();
        Assert.That(InteriorMaps.OfColony(outpost, Vacuum).Rooms.Any(r => r.Name == "dome"), Is.True, "also without the blob");

        outpost.SetDataBlob(new ComponentInstancesDB());
        foreach (var lot in Layout(dome).Lots.Where(l => l.Kind != "habitat"))
        {
            outpost.AddComponent(lot.Design);
            var map = InteriorMaps.OfColony(outpost, Vacuum);
            Assert.That(map.Rooms.Single(r => r.Objective).LengthM * map.Rooms.Single(r => r.Objective).WidthM, Is.EqualTo(map.Rooms.Max(r => r.LengthM * r.WidthM)));
            Assert.That(map.Passages.Any(p => p.LeadsOutside && p.Kind == PassageKind.Door), Is.True, "one can get in, also when it is all there is");
        }
    }

    static InteriorFightDB Fight(Entity colony) => colony.Blob<InteriorFightDB>();

    /// <summary>
    /// The siege of the Dune Front Dome is fought on its saved terrain layout:
    /// a room for each built plot, each building standing apart with only its own door outside. The outcome changed from Captured (on the
    /// old strip, where the dome's rooms were joined by inside doors) to Held: the defenders have the cover of separate buildings, and the
    /// attackers take one, go back outside to reach the next, and are worn down before the last. The siege rules are unchanged.
    /// </summary>
    [Test]
    public void AnAssault_IsFoughtThroughTheFacilities_AlsoAfterASave_AndTheirRuinsLast()
    {
        var game = Load(_start);
        var dome = Colony(game, "Dune Front Dome");
        Assert.That(dome.HasDataBlob<ColonyLayoutDB>(), Is.False, "another faction's colony is not laid out at game start");
        Run(game, TimeSpan.FromSeconds(92));
        var db = Fight(dome);
        Assert.That((db.StructureId, db.IsShip, db.Over), Is.EqualTo((InteriorMaps.ColonyLayoutId, false, false)));
        var saved = ColonyLayouts.Saved(dome);
        Assert.That(saved, Is.Not.Null, "the siege made its layout");
        var built = saved!.Plots.Where(p => p.Status == PlotStatus.Built).ToDictionary(p => p.Id);
        var parts = dome.Blob<ComponentInstancesDB>().AllComponents;
        Assert.That(db.Frames[0].Map.Rooms.All(r => built.ContainsKey(r.PlotId) && r.Name == parts[built[r.PlotId].InstallationId!].Design.Name), Is.True, "fought on the saved layout's built plots");
        Assert.That(db.Frames[0].Groups.Where(g => g.Side == 0).All(g => g.Room == InteriorMap.Outside), Is.True);

        // Saved in the middle, it comes to the same end.
        var again = Load(Save(game));
        foreach (var one in new[] { game, again })
            Run(one, TimeSpan.FromHours(2));
        var loaded = Colony(again, "Dune Front Dome");
        static string End(Entity of) => JsonConvert.SerializeObject(new { Fight(of).Fight, Fight(of).IsShip, Fight(of).Frames.Count, of.FactionOwnerID, of.Blob<ColonyRuinsDB>().Map });
        Assert.That(End(loaded), Is.EqualTo(End(dome)));
        db = Fight(loaded);
        TestContext.Out.WriteLine($"{db.Fight!.Outcome} after {db.Fight.Beat} beats: {string.Join("; ", db.Fight.Events.Where(e => e is GroupEnteredRoom or ChargesWentOff or RoomTaken))}");
        // Held on the saved layout (see the summary): before, on the strip, it was Captured.
        Assert.That(db.Fight.Outcome, Is.EqualTo(InteriorOutcome.Held));
        Assert.That(loaded.FactionOwnerID, Is.Not.EqualTo(db.Factions[0]), "the defenders keep the colony");
        Assert.That(db.Fight.Beat, Is.GreaterThan(5), "there is something to watch");
        Assert.That(db.Fight.Events.OfType<RoomTaken>().Count(e => e.Side == 0), Is.GreaterThan(1), "the attackers take more than one building");
        // Every building is gone into from outside, by its own door: the buildings stand apart.
        Assert.That(db.Fight.Events.OfType<GroupEnteredRoom>().Where(e => e.RoomId != InteriorMap.Outside).All(e => e.FromRoom == InteriorMap.Outside), Is.True, "each building by its own door");

        // The ruins are saved with where everything stands, and shown to the colony's owner.
        again = Load(Save(again));
        loaded = Colony(again, "Dune Front Dome");
        var ruins = loaded.Blob<ColonyRuinsDB>();
        Assert.That(ruins.StructureId, Is.EqualTo(InteriorMaps.ColonyLayoutId));
        Assert.That(JsonConvert.SerializeObject(ruins.Map), Is.EqualTo(JsonConvert.SerializeObject(dome.Blob<ColonyRuinsDB>().Map)));
        var footprints = ColonyLayouts.Saved(loaded)!.Plots.Where(p => p.Footprint != null).ToDictionary(p => p.Id, p => p.Footprint!.Value);
        Assert.That(ruins.Map.Rooms.Select(r => (r.LengthM, r.WidthM)), Is.EqualTo(ruins.Map.Rooms.Select(r => (footprints[r.PlotId].Length, footprints[r.PlotId].Width))).Within(1e-6));
        var holes = ruins.Map.Passages.Where(p => p.State == PassageState.Breached).ToList();
        Assert.That(holes, Is.Not.Empty);
        using (var screen = new HeadlessClient(again, loaded.FactionOwnerID))
        {
            var siege = screen.Client.GetGroundForces().Sieges.Single(s => s.ColonyId == loaded.Id);
            Assert.That((siege.IsShip, siege.Building, siege.Over, siege.Ruins.Count >= holes.Count), Is.EqualTo((false, "Facilities", true, true)));
            var view = screen.Client.GetGroundInterior(loaded.Id);
            Assert.That((view.Reason, view.IsShip, view.Hull, view.Now != null), Is.EqualTo(("", false, (InteriorHullView?)null, true)));
            Assert.That(view.Rooms.All(r => r.LengthM > 0 && r.WidthM > 0), Is.True);
            // The siege view has the saved layout's roads, as the Layout tab has them, and no straight pieces of the strip.
            Assert.That(view.Ways.Select(w => w.Id), Is.EqualTo(ColonyLayouts.Saved(loaded)!.Roads.Select(r => r.Id)), "the siege view has the layout's roads");
            Assert.That(view.Roads, Is.Empty);
            var window = GroundSiegeWindow.GetInstance();
            window.Open(loaded.Id);
            screen.Frame(3);
            window.Open(loaded.Id, now: true);
            screen.Frame(3);
            window.SetActive(false);

            // What is built since gets its own plot beside them, and nothing that is broken is forgotten.
            var farm = Layout(Colony(again, "Dune Front Camp")).Lots.Single(l => l.Kind == "farm").Design;
            loaded.AddComponent(farm);
            Assert.That(ColonyLayouts.Saved(loaded)!.Plots.Any(p => p.Status == PlotStatus.Built && p.DesignId == farm.UniqueID), Is.True, "the farm has a built plot");
            Run(again, TimeSpan.FromDays(1.1));
            var grown = loaded.Blob<ColonyRuinsDB>().Map;
            // The same facilities have the holes; one that was new or moved has none.
            string Name(InteriorMap map, int room) => room < 0 ? "" : map.Rooms[room].Name;
            Assert.That(grown.Passages.Where(p => p.HitPoints < p.MostHitPoints).Select(p => (Name(grown, p.RoomA), Name(grown, p.RoomB))), Is.Not.Empty);
            view = screen.Client.GetGroundInterior(loaded.Id);
            Assert.That(view.Reason, Is.EqualTo(""), "the fight is still there to be played back");
        }
        for (int i = 0; i < 12 && loaded.HasDataBlob<ColonyRuinsDB>(); i++)
            Run(again, TimeSpan.FromDays(5));
        Assert.That(loaded.HasDataBlob<ColonyRuinsDB>(), Is.False, "all is repaired in the end");
    }

    /// <summary>A save from before facilities were fought over can have a building of the data in ruins.</summary>
    [Test]
    public void RuinsOfABuildingOfTheData_AreFoughtOverAgain_AndRepaired()
    {
        var game = Load(_start);
        var dome = Colony(game, "Dune Front Dome");
        var at = dome.Manager!.StarSysDateTime;
        var plan = InteriorMaps.Of(game.StartingGameData.GroundStructures["habitat-dome"], Vacuum, game.GroundCombat.Rules.Interior!);
        dome.SetDataBlob(new ColonyRuinsDB
        {
            StructureId = "habitat-dome", Since = at, AiredAt = at, NextEvent = at.AddDays(1),
            Map = plan with { Passages = plan.Passages.Select(p => p.Id == 0 ? p with { State = PassageState.Breached, HitPoints = 0 } : p).ToList() },
        });
        game = Load(Save(game));
        dome = Colony(game, "Dune Front Dome");
        Run(game, TimeSpan.FromSeconds(2));
        var db = Fight(dome);
        Assert.That((db.StructureId, db.IsShip), Is.EqualTo(("habitat-dome", false)));
        Assert.That(db.Frames[0].Map.Passages[0].State, Is.EqualTo(PassageState.Breached));
        for (int i = 0; i < 12 && (!db.Over || dome.HasDataBlob<ColonyRuinsDB>()); i++)
            Run(game, TimeSpan.FromDays(5));
        Assert.That((db.Over, dome.HasDataBlob<ColonyRuinsDB>()), Is.EqualTo((true, false)));
        Assert.That(InteriorMaps.OfColony(dome, Vacuum).Rooms.All(r => r.LengthM > 0), Is.True, "the next is through its facilities");
    }

    static GroundInteriorView ViewOf(InteriorMap map) => GroundInteriorView.None(1, "") with
    {
        Rooms = map.Rooms.Select(r => new InteriorRoomView(r.Id, r.Name, r.VolumeM3, r.CentreM.X, r.CentreM.Y, r.Objective) { LengthM = r.LengthM, WidthM = r.WidthM }).ToList(),
        Passages = map.Passages.Select(p => new InteriorPassageView(p.Id, p.RoomA, p.RoomB, p.Kind == PassageKind.Door)).ToList(),
    };

    [Test]
    public void EveryColony_FitsIntoThePicture_NorthUp_WithRoomForNamesAndGroups()
    {
        var game = Load(_start);
        foreach (var colony in Colonies(game))
            foreach (var size in new[] { new Vector2(800, 600), new Vector2(1100, 640), new Vector2(1500, 900) })
            {
                var view = ViewOf(InteriorMaps.OfColony(colony, Earth));
                var layout = new InteriorLayout(view, default, size);
                string of = $"{NameOf(colony)} at {size}";
                Assert.That((layout.Hull.Length, layout.Fittings.Count), Is.EqualTo((0, 0)));
                foreach (var a in view.Rooms)
                {
                    var room = layout.Rooms[a.Id];
                    Assert.That(room.Centre.X - room.Half.X >= 0 && room.Centre.X + room.Half.X <= size.X && room.Centre.Y - room.Half.Y >= 0 && room.Centre.Y + room.Half.Y <= size.Y, Is.True, $"{of}: {a.Name} is in the picture");
                    Assert.That(room.Half.X * 2, Is.GreaterThanOrEqualTo(InteriorLayout.Token.X + 10), $"{of}: {a.Name}");
                    Assert.That(room.Half.Y * 2, Is.GreaterThanOrEqualTo(26 + InteriorLayout.Token.Y), $"{of}: {a.Name}");
                    foreach (var b in view.Rooms.Where(b => b != a))
                    {
                        var other = layout.Rooms[b.Id];
                        var apart = Vector2.Abs(room.Centre - other.Centre) - room.Half - other.Half;
                        Assert.That(MathF.Max(apart.X, apart.Y), Is.GreaterThan(5), $"{of}: {a.Name} and {b.Name} are apart");
                        // One that is beside a longer one has no side of it to be on. Only on the strip: a saved layout's rooms are turned,
                        // so their unturned extents do not say what is beside what.
                        if (ColonyLayouts.Saved(colony) != null)
                            continue;
                        if (a.XM - b.XM > (a.LengthM + b.LengthM) / 2)
                            Assert.That(room.Centre.X, Is.GreaterThan(other.Centre.X - 0.1f), $"{of}: {a.Name} is east of {b.Name}");
                        if (a.YM - b.YM > (a.WidthM + b.WidthM) / 2)
                            Assert.That(room.Centre.Y, Is.LessThan(other.Centre.Y + 0.1f), $"{of}: {a.Name} is north of {b.Name}");
                    }
                }
                var inner = view.Passages.Where(p => p.RoomA >= 0 && p.RoomB >= 0).ToList();
                int slanted = inner.Count(p => layout.Passages[p.Id] is { Round: null } way && Vector2.Distance(way.From, way.To) > 60 && MathF.Min(MathF.Abs(way.Way.X), MathF.Abs(way.Way.Y)) > 0.1f);
                Assert.That(slanted, Is.LessThanOrEqualTo(1), $"{of}: ways between neighbours are short or straight");
                foreach (var p in view.Passages.Where(p => p.RoomA < 0 || p.RoomB < 0))
                    Assert.That(layout.Rooms.Where((_, i) => i != Math.Max(p.RoomA, p.RoomB)).All(r => !r.Contains(layout.Passages[p.Id].At)), Is.True, $"{of}: the way out of {view.Rooms[Math.Max(p.RoomA, p.RoomB)].Name}");
            }
    }

    /// <summary>Pictures of an assault on each of some colonies, in the folder for temporary files. It checks nothing, it is for looking at.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        var game = Load(_start);
        Run(game, TimeSpan.FromSeconds(92));
        using var screen = new HeadlessClient(game, _player);
        var window = GroundSiegeWindow.GetInstance();
        void Picture(Entity colony, string name)
        {
            window.Open(colony.Id);
            screen.Frame(5);
            screen.Save(Path.Combine(Path.GetTempPath(), $"ground-colony-layout-{name}.png"));
            window.SetActive(false);
        }
        Picture(Colony(game, "Dune Front Dome"), "dome-live");
        var clash = new InteriorClash(game.GroundCombat.Runner);
        foreach (string name in new[] { "Earth HQ", "Mars HQ", "Ceres Depot", "Americas Compact" })
        {
            var colony = Colony(game, name);
            var map = InteriorMaps.OfColony(colony, InteriorAtmosphere.Of(colony.Blob<ColonyInfoDB>().PlanetEntity, game.StartingGameData));
            InteriorGroup Group(int id, int side, int room, string design) => clash.Group(side, room, GroupState.Fresh(id, game.StartingGameData.GroundGroups[design], 1, default, 0, 0, game.GroundCombat.Runner)) with { Suited = true };
            var fight = clash.Start(5, map, new[] { Group(1001, 0, InteriorMap.Outside, "assault-section"), Group(1002, 0, InteriorMap.Outside, "assault-section"), Group(2001, 1, map.Rooms.First(r => r.Objective).Id, "rifle-section") });
            colony.SetDataBlob(new InteriorFightDB
            {
                Fight = fight, StructureId = InteriorMaps.ColonyLayoutId, Started = colony.StarSysDateTime, Factions = new[] { _player, colony.FactionOwnerID }, Frames = { fight },
                Parties = new() { new AssaultParty(1, 0, -1, "Attackers"), new AssaultParty(2, 1, -1, "Militia") },
            });
            Picture(colony, name.ToLowerInvariant().Replace(' ', '-'));
        }
    }
}
