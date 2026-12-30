using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Client;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using SDL3;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The ground that battles get from where they are fought: its variety, water, roads and crossings, and how units get over it.</summary>
[TestFixture]
public class BattleTerrainTests
{
    static readonly ClashTestField Field = new(coarse: true);

    // Seed, style, radius, albedo, temperature, pressure, hydrosphere, tectonics, dust, iron.
    static readonly BodySurface Earth = BodySurfaces.SurfaceFor(new BodySurfaceParams(42, SurfaceStyle.Rocky, 6.371e6, 0.306, 15, 1, 71, 0.66, 0, 0.05));
    static readonly BodySurface DesertWorld = BodySurfaces.SurfaceFor(new BodySurfaceParams(11, SurfaceStyle.Rocky, 5e6, 0.3, 28, 0.6, 8, 0.4, 0.2, 0.3));
    static readonly BodySurface IceWorld = BodySurfaces.SurfaceFor(new BodySurfaceParams(12, SurfaceStyle.Rocky, 5.5e6, 0.6, -45, 0.8, 60, 0.4, 0, 0.05));
    static readonly BodySurface Moon = BodySurfaces.SurfaceFor(new BodySurfaceParams(BodySurfaceSeeds.ByName("Luna"), SurfaceStyle.Rocky, 1.737e6, 0.12, -20, 0, 0, 0, 0, 0.1));
    static readonly BodySurface VolcanicWorld = BodySurfaces.SurfaceFor(new BodySurfaceParams(13, SurfaceStyle.Rocky, 6e6, 0.2, 460, 40, 0, 1, 0, 0.2));

    /// <summary>Places on a body where its surface is of a kind, from all over it, in the hundredths of a degree that the ground goes by.</summary>
    static IEnumerable<(double Latitude, double Longitude)> Sites(BodySurface surface, SurfaceKind kind, int count)
        => Enumerable.Range(0, 4000).Select(i => BodySurface.FibonacciPoint(i * 1597 % 4000, 4000)).Select(p => (Latitude: Math.Round(Math.Asin(p.z) * 180 / Math.PI, 2), Longitude: Math.Round(Math.Atan2(p.y, p.x) * 180 / Math.PI, 2)))
            .Where(p => surface.Sample(p.Latitude, p.Longitude).Kind == kind).Take(count);

    static BattleTerrain At(BodySurface surface, (double Latitude, double Longitude) site) => BattleTerrain.Generate(surface, site.Latitude, site.Longitude, Field.Rules);

    static List<BattleTerrain> Maps(BodySurface surface, SurfaceKind kind, int count) => Sites(surface, kind, count).Select(s => At(surface, s)).ToList();

    static void AssertSame(BattleTerrain a, BattleTerrain b) => Assert.That(JToken.DeepEquals(JToken.FromObject(a), JToken.FromObject(b)), Is.True);

    [Test]
    public void TheSamePlace_HasTheSameGround_AndAnotherPlaceOrPlanetHasNot()
    {
        var site = Sites(Earth, SurfaceKind.Lowland, 1).Single();
        var first = At(Earth, site);
        AssertSame(At(new BodySurface(Earth.Params), site), first);
        AssertSame(At(Earth, (site.Latitude + 1e-9, site.Longitude - 1e-9)), first);
        AssertSame(BattleTerrain.Generate(Moon, 12.3, -180, Field.Rules), BattleTerrain.Generate(Moon, 12.3, 180, Field.Rules));
        Assert.That(At(Earth, (site.Latitude + 0.1, site.Longitude)).HeightM, Is.Not.EqualTo(first.HeightM));
        Assert.That(At(BodySurfaces.SurfaceFor(Earth.Params with { Seed = 43 }), site).HeightM, Is.Not.EqualTo(first.HeightM));
    }

    /// <summary>Two armies that meet at the same place on another day find the same ground, and fight another battle on it.</summary>
    [Test]
    public void ArmiesThatMeetAtTheSamePlace_OnAnotherDay_FightOnTheSameGround()
    {
        GroundBattle Meet(int hoursAgo)
        {
            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed).Game;
            var (body, first) = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<GroundBattleDB>()).Select(b => (GroundArmies.BodyOf(b), b.Need<GroundBattleDB>())).First();
            Entity Raise(int side) => GroundArmies.Place(first.Factions[side], body, first.Site, $"Army {side}", new Dictionary<string, int> { ["rifle-section"] = 2 }, ArmyPosture.Defend);
            return GroundArmies.HaveMet(Raise(0), Raise(1), body.Manager.StarSysDateTime.AddHours(-hoursAgo)).Need<GroundBattleDB>().Battle;
        }
        var (early, late) = (Meet(2), Meet(1));
        Assert.That(early.Terrain.HeightM, Is.EqualTo(late.Terrain.HeightM));
        Assert.That(early.Terrain.Ground, Is.EqualTo(late.Terrain.Ground));
        Assert.That(early.Terrain.Ways, Is.EqualTo(late.Terrain.Ways));
        Assert.That(early.ObjectiveM, Is.EqualTo(late.ObjectiveM));
        Assert.That(early.Seed, Is.Not.EqualTo(late.Seed), "the fight has chances of its own");
    }

    /// <summary>The owner of a colony is sent the ground round its site (the map draws it), made once, and it is the ground of a battle fought at the colony.</summary>
    [Test]
    public void AColonysGround_IsTheGroundOfABattleFoughtAtIt()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed).Game;
        var (body, first) = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<GroundBattleDB>()).Select(b => (GroundArmies.BodyOf(b), b.Need<GroundBattleDB>())).First();
        var colony = body.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == first.Factions[0] && GroundArmies.SiteOf(c) != null && c.Need<ColonyInfoDB>().PlanetEntity == body);
        var site = GroundArmies.SiteOf(colony)!.Value;

        var projector = new GameProjector(game);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var view = projector.ProjectEntity(colony, colony.FactionOwnerID).GetView<ColonyGroundView>();
        TestContext.Out.WriteLine($"the colony's ground, made and sent: {watch.Elapsed.TotalMilliseconds:0} ms");
        Assert.That(view, Is.Not.Null);
        Assert.That(projector.ProjectEntity(colony, colony.FactionOwnerID).GetView<ColonyGroundView>(), Is.SameAs(view), "made once");
        Assert.That(projector.ProjectEntity(colony, first.Factions[1]).GetView<ColonyGroundView>(), Is.Null, "to the owner only");

        Entity Raise(int side) => GroundArmies.Place(first.Factions[side], body, site, $"Army {side}", new Dictionary<string, int> { ["rifle-section"] = 2 }, ArmyPosture.Defend);
        var battle = GroundArmies.HaveMet(Raise(0), Raise(1), body.Manager.StarSysDateTime.AddHours(-1)).Need<GroundBattleDB>();
        Assert.That(battle.Site, Is.EqualTo(site), "fought at the colony");
        var ground = battle.Battle.Terrain;
        Assert.That((view!.Map.Columns, view.Map.Rows, view.Map.CellM), Is.EqualTo((ground.Columns, ground.Rows, ground.CellM)));
        Assert.That(view.Map.HeightM, Is.EqualTo(ground.HeightM));
        Assert.That(view.Map.Ground, Is.EqualTo(ground.Ground));
        Assert.That(view.Map.Cover, Is.EqualTo(ground.Cover));
        Assert.That(view.Map.Ways, Is.EqualTo(ground.Ways));
        Assert.That(view.Map.WaterDepthM, Is.EqualTo(ground.WaterDepthM));
        Assert.That((view.SiteXM, view.SiteYM), Is.EqualTo((battle.Battle.ObjectiveM.X, battle.Battle.ObjectiveM.Y)), "the colony stands on the objective");
    }

    [Test]
    public void EachClimate_HasItsOwnZones_AndNoFieldIsAllAlike()
    {
        void Zones(BodySurface surface, SurfaceKind site, SurfaceKind most, params SurfaceKind[] also)
        {
            foreach (var map in Maps(surface, site, 12))
            {
                double Share(SurfaceKind kind) => map.Ground.Count(g => g == kind) / (double)map.Ground.Length;
                Assert.That(Enum.GetValues<SurfaceKind>().MaxBy(Share), Is.EqualTo(most), site.ToString());
                foreach (var kind in also)
                    Assert.That(Share(kind), Is.GreaterThan(0.02), $"{kind} on {site}");
                Assert.That(Share(most), Is.LessThan(0.9));
                Assert.That(map.Ground, Has.None.EqualTo(SurfaceKind.Cloud));
                Assert.That(map.HeightM.Max() - map.HeightM.Min(), Is.InRange(25, 400), "hills and valleys");
            }
        }
        Zones(Earth, SurfaceKind.Lowland, SurfaceKind.Lowland, SurfaceKind.Rock, SurfaceKind.Sand, SurfaceKind.Regolith);
        Zones(DesertWorld, SurfaceKind.Sand, SurfaceKind.Sand, SurfaceKind.Rock, SurfaceKind.Regolith);
        Zones(IceWorld, SurfaceKind.Ice, SurfaceKind.Ice, SurfaceKind.Rock, SurfaceKind.Regolith);
        Zones(Moon, SurfaceKind.Regolith, SurfaceKind.Regolith, SurfaceKind.Rock, SurfaceKind.Sand);
        Zones(VolcanicWorld, SurfaceKind.Rock, SurfaceKind.Rock, SurfaceKind.Regolith);
        foreach (var map in Maps(Earth, SurfaceKind.Lowland, 12))
            Assert.That(map.Cover.Count(c => c >= Field.Rules.WoodsAtCover) / 9600.0, Is.InRange(0.05, 0.6), "woods, and room between them");
    }

    [Test]
    public void WaterIsWhereItIsWarmAndWet_AndLavaOnVolcanicWorlds()
    {
        bool Any(BattleTerrain map, SurfaceKind kind) => map.Ground.Contains(kind);
        int rivers = Maps(Earth, SurfaceKind.Lowland, 40).Count(m => Any(m, SurfaceKind.Ocean));
        Assert.That(rivers, Is.InRange(15, 38), "on many fields, not on all");
        Assert.That(Maps(Moon, SurfaceKind.Regolith, 20).Any(m => Any(m, SurfaceKind.Ocean) || Any(m, SurfaceKind.Lava)), Is.False);
        Assert.That(Maps(IceWorld, SurfaceKind.Ice, 20).Any(m => Any(m, SurfaceKind.Ocean)), Is.False, "frozen");
        Assert.That(Maps(VolcanicWorld, SurfaceKind.Rock, 20).Count(m => Any(m, SurfaceKind.Lava)), Is.InRange(8, 20));
        Assert.That(Maps(Earth, SurfaceKind.Ocean, 5).All(m => Any(m, SurfaceKind.Ocean) && m.Ground.Count(g => g == SurfaceKind.Ocean) < 3000), Is.True, "a battle at sea is fought on a shore");
    }

    /// <summary>All cells from which one can get to a place, going from side to side.</summary>
    static bool[] Reached(BattleTerrain map, Vec2d from)
    {
        var open = map.OpenCells(Field.Rules);
        var reached = new bool[open.Length];
        var next = new Queue<int>(new[] { map.CellAt(from) });
        reached[map.CellAt(from)] = open[map.CellAt(from)];
        while (next.TryDequeue(out int cell))
            foreach (int other in new[] { cell % map.Columns > 0 ? cell - 1 : cell, cell % map.Columns < map.Columns - 1 ? cell + 1 : cell, Math.Max(cell - map.Columns, cell % map.Columns), cell + map.Columns < open.Length ? cell + map.Columns : cell })
                if (open[other] && !reached[other])
                {
                    reached[other] = true;
                    next.Enqueue(other);
                }
        return reached;
    }

    [Test]
    public void EveryPlaceOnLand_CanReachTheObjective_AndRiversHaveSeveralCrossings()
    {
        var worlds = new[] { (Earth, SurfaceKind.Lowland, 60), (Earth, SurfaceKind.Ocean, 20), (Earth, SurfaceKind.Sand, 20), (Earth, SurfaceKind.Rock, 20), (VolcanicWorld, SurfaceKind.Rock, 30), (Moon, SurfaceKind.Regolith, 10) };
        int bridged = 0, waded = 0;
        foreach (var (surface, kind, count) in worlds)
            foreach (var site in Sites(surface, kind, count))
            {
                var map = At(surface, site);
                string where = $"{kind} {site}";
                var open = map.OpenCells(Field.Rules);
                Assert.That(Reached(map, map.CrestM), Is.EqualTo(open), where);
                Assert.That(open[map.CellAt(map.CrestM)], Is.True, where);
                for (int from = 0; from < 360; from += 45)
                {
                    var edge = map.NearestOpen(map.Edge(map.CrestM, from), Field.Rules);
                    Assert.That((edge - map.Edge(map.CrestM, from)).Length, Is.LessThan(1100), "an army comes in near where it wants to");
                    Assert.That(GroundPaths.Around(map, edge, map.CrestM, open, _ => 1), Is.Not.Empty, where);
                }
                for (int cell = 0; cell < open.Length; cell++)
                {
                    bool wet = map.Ground[cell] is SurfaceKind.Ocean or SurfaceKind.Lava;
                    Assert.That(wet && map.WayAt(cell) == GroundWay.Road, Is.False, "a road over water is a bridge");
                    Assert.That(!wet && map.WayAt(cell) is GroundWay.Bridge or GroundWay.Ford, Is.False, "bridges and fords are over water");
                }
                bridged += map.Ways.Contains(GroundWay.Bridge) ? 1 : 0;
                waded += map.Ways.Contains(GroundWay.Ford) ? 1 : 0;

                // A river leaves the map on two sides: without its bridges and fords somebody would be cut off.
                var closed = map.Ways.Select((w, c) => open[c] && w is not (GroundWay.Bridge or GroundWay.Ford)).ToArray();
                if (map.Ground.Contains(SurfaceKind.Ocean) && !Joined(map, closed))
                    Assert.That(Crossings(map), Is.GreaterThanOrEqualTo(2), where);
            }
        TestContext.Out.WriteLine($"{bridged} fields with bridges, {waded} with fords");
        Assert.That(bridged, Is.GreaterThan(20));
        Assert.That(waded, Is.GreaterThan(20));
    }

    /// <summary>For a landing: sea on one side, open sand before it, cover behind that, and dry land all in one piece as anywhere else.</summary>
    [Test]
    public void ACoast_HasTheSeaOnTheSideAskedFor_AnOpenBeach_AndCoverBehindIt()
    {
        var rules = Field.Rules.Terrain;
        foreach (var (surface, kind) in new[] { (Earth, SurfaceKind.Lowland), (Earth, SurfaceKind.Ocean), (Earth, SurfaceKind.Sand), (DesertWorld, SurfaceKind.Sand), (IceWorld, SurfaceKind.Ice) })
            foreach (var site in Sites(surface, kind, 3))
                foreach (double sea in new[] { 0, 60, 90, 180, 225, 330 })
                {
                    string where = $"{kind} {site}, the sea at {sea}";
                    var map = BattleTerrain.Generate(surface, site.Latitude, site.Longitude, Field.Rules, sea);
                    AssertSame(BattleTerrain.Generate(surface, site.Latitude, site.Longitude, Field.Rules, sea), map);
                    Assert.That(map.Afloat(map.Edge(map.CrestM, sea)), Is.True, where);
                    Assert.That(map.Afloat(map.Edge(map.CrestM, sea + 180)) || map.Afloat(map.CrestM), Is.False, where);
                    var shore = map.Waterline(map.CrestM, sea);
                    Assert.That((shore - map.CrestM).Length, Is.InRange(400, 1100), where);
                    var inland = new Vec2d(-Math.Cos(sea * Math.PI / 180), -Math.Sin(sea * Math.PI / 180));
                    int beach = map.CellAt(shore + inland * (rules.BeachWidthM / 2)), behind = map.CellAt(shore + inland * (rules.BeachWidthM + rules.ShoreCoverDepthM / 2));
                    if (map.WayAt(beach) == GroundWay.None)
                        Assert.That((map.Ground[beach], map.Cover[beach]), Is.EqualTo((SurfaceKind.Sand, (float)rules.BeachCover)), where);
                    if (map.WayAt(behind) == GroundWay.None)
                        Assert.That(map.Cover[behind], Is.InRange(rules.ShoreCover[0] - 1e-6, rules.ShoreCover[1] + 1e-6), where);
                    Assert.That(Reached(map, map.CrestM), Is.EqualTo(map.OpenCells(Field.Rules)), where);
                }
    }

    static bool Joined(BattleTerrain map, bool[] open)
    {
        var sites = Enumerable.Range(0, open.Length).Where(c => open[c]).ToList();
        var seen = new HashSet<int> { sites[0] };
        var next = new Queue<int>(seen);
        while (next.TryDequeue(out int cell))
            foreach (int other in Sides(map, cell))
                if (open[other] && seen.Add(other))
                    next.Enqueue(other);
        return seen.Count == sites.Count;
    }

    static IEnumerable<int> Sides(BattleTerrain map, int cell)
        => new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Select(s => (C: cell % map.Columns + s.Item1, R: cell / map.Columns + s.Item2)).Where(s => s.C >= 0 && s.R >= 0 && s.C < map.Columns && s.R < map.Rows).Select(s => s.R * map.Columns + s.C);

    /// <summary>Bridges and fords that do not touch one another.</summary>
    static int Crossings(BattleTerrain map)
    {
        var left = Enumerable.Range(0, map.Ways.Length).Where(c => map.Ways[c] is GroundWay.Bridge or GroundWay.Ford).ToHashSet();
        int count = 0;
        for (; left.Count > 0; count++)
        {
            var next = new Queue<int>(new[] { left.Min() });
            left.Remove(next.Peek());
            while (next.TryDequeue(out int cell))
                foreach (int other in Sides(map, cell).Where(left.Remove).ToList())
                    next.Enqueue(other);
        }
        return count;
    }

    [Test]
    public void AMainRoad_GoesFromEdgeToEdge_OverTheObjective()
    {
        foreach (var (surface, kind) in new[] { (Earth, SurfaceKind.Lowland), (DesertWorld, SurfaceKind.Sand), (IceWorld, SurfaceKind.Ice), (Moon, SurfaceKind.Regolith) })
            foreach (var map in Maps(surface, kind, 10))
            {
                bool Drives(int cell) => map.WayAt(cell) is GroundWay.Road or GroundWay.Bridge;
                var seen = new HashSet<int> { map.CellAt(map.CrestM) };
                var next = new Queue<int>(seen);
                while (next.TryDequeue(out int cell))
                    for (int side = 0; side < 9; side++)
                        if (cell % map.Columns + side % 3 - 1 is var c && cell / map.Columns + side / 3 - 1 is var r && c >= 0 && r >= 0 && c < map.Columns && r < map.Rows && Drives(r * map.Columns + c) && seen.Add(r * map.Columns + c))
                            next.Enqueue(r * map.Columns + c);
                Assert.That(Drives(map.CellAt(map.CrestM)) && seen.Any(c => c % map.Columns == 0) && seen.Any(c => c % map.Columns == map.Columns - 1), Is.True, kind.ToString());
            }
    }

    [Test]
    public void OnARoad_EveryKindOfRunningGear_HasItsRoadSpeed()
    {
        double Share(GroundMobility? kind, SurfaceKind ground, GroundWay way, double cover = 0, double climb = 0, double pressure = 1) => GroundGoing.Share(kind, ground, cover, climb, Field.Rules, pressure, way);
        foreach (var (kind, its) in Field.Rules.Mobility)
        {
            foreach (var ground in new[] { SurfaceKind.Sand, SurfaceKind.Rock, SurfaceKind.Ice })
                Assert.That(Share(kind, ground, GroundWay.Road), Is.EqualTo(Math.Max(its.RoadSpeed, its.GroundSpeed[ground])), $"{kind} on {ground}");
            Assert.That(Share(kind, SurfaceKind.Ocean, GroundWay.Bridge), Is.EqualTo(its.RoadSpeed));
            Assert.That(Share(kind, SurfaceKind.Ocean, GroundWay.Ford), Is.EqualTo(Field.Rules.FordSpeed));
            Assert.That(Share(kind, SurfaceKind.Ocean, GroundWay.None), Is.Zero);
        }
        Assert.That(Share(GroundMobility.Wheels, SurfaceKind.Sand, GroundWay.Road, pressure: 2), Is.EqualTo(1.3), "it does not sink in");
        Assert.That(Share(GroundMobility.Wheels, SurfaceKind.Lowland, GroundWay.Road, climb: 0.1), Is.EqualTo(1.3 / 1.7).Within(1e-9), "but it climbs");
        Assert.That(Share(null, SurfaceKind.Sand, GroundWay.Road), Is.EqualTo(1));
    }

    /// <summary>Flat lowland with a river from north to south, 150 m wide, at 3000 m east.</summary>
    static BattleTerrain Flat(bool road = false, params (int Row, GroundWay Way)[] crossings)
    {
        const int columns = 120, rows = 80, cells = columns * rows;
        var ways = new GroundWay[cells];
        var ground = Enumerable.Range(0, cells).Select(c => crossings.Length > 0 && c % columns is 60 or 61 or 62 ? SurfaceKind.Ocean : SurfaceKind.Lowland).ToArray();
        foreach (var (row, way) in crossings)
            for (int column = 60; column < 63; column++)
                ways[row * columns + column] = way;
        if (road)
            Array.Fill(ways, GroundWay.Road, 40 * columns, columns);
        return new BattleTerrain
        {
            CellM = 50, Columns = columns, Rows = rows, HeightM = new float[cells], Ground = ground, RegolithM = Enumerable.Repeat(2f, cells).ToArray(), Cover = new float[cells], ObstacleM = new float[cells],
            Trench = new float[cells], Wrecks = new int[cells], Craters = new int[cells], Ways = ways, CrestM = new Vec2d(5000, 2025),
        };
    }

    /// <summary>A group of one design attacks from the west, against somebody far away who hides in the corner.</summary>
    static ClashReport Goes(BattleTerrain map, string design)
    {
        var alone = new GroundGroupBlueprint { UniqueID = "alone", Name = "Alone", Members = new Dictionary<string, int> { [design] = 1 } };
        Field.Data.GroundGroups["alone"] = alone;
        var enemy = GroupState.Fresh(101, Field.Data.GroundGroups["rifle-section"], 1, new Vec2d(5950, 3950), 0, 0, Field.Runner);
        return Field.Runner.Run(new ClashSetup(1, 0, map, 1.2, map.CrestM, new[]
        {
            new ClashSide("Red", ClashPlan.Withdraw, map.CrestM, new[] { GroupState.Fresh(1, alone, 1, new Vec2d(1025, 2025), 0, 0, Field.Runner) }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 3950), new[] { enemy }),
        }));
    }

    [Test]
    public void InAClash_ATruckOnTheRoad_IsFasterByItsRoadSpeed()
    {
        // The first beat: since vehicles that leave go faster (Clash.Haste), the truck reaches its goal within three beats, and the last, short move would skew an average.
        double Speed(bool road) => Goes(Flat(road), "supply-truck").Events.OfType<GroupMoved>().Where(m => m.GroupId == 1).Select(m => (m.ToM - m.FromM).Length).First();
        Assert.That(Speed(true) / Speed(false), Is.EqualTo(Field.Rules.Mobility[GroundMobility.Wheels].RoadSpeed).Within(1e-6));
    }

    [TestCase(GroundWay.Bridge)]
    [TestCase(GroundWay.Ford)]
    public void WithARiverInTheWay_AGroupCrossesWhereItCan_AndGetsThere(GroundWay way)
    {
        foreach (int row in new[] { 5, 41, 70 })
        {
            var map = Flat(false, (row, way));
            var open = map.OpenCells(Field.Rules);
            var report = Goes(map, "tank");
            var moves = report.Events.OfType<GroupMoved>().Where(m => m.GroupId == 1).ToList();
            Assert.That(moves.Select(m => open[map.CellAt(m.ToM)]), Is.All.True, "never in the water");
            Assert.That((moves[^1].ToM - map.CrestM).Length, Is.LessThan(50), $"over the {way} in row {row}");
            Assert.That(report.Events.OfType<GroupLeft>().Select(l => l.GroupId), Does.Contain(1));
        }
        var none = Flat(false, (40, GroundWay.None));
        Assert.That(Goes(none, "tank").Events.OfType<GroupMoved>().Any(m => m.GroupId == 1), Is.False, "without a crossing it stays, and nothing hangs");
    }

    [Test]
    public void OnRealFields_BothSidesGetAcrossTheWater()
    {
        int crossed = 0;
        foreach (var map in Maps(Earth, SurfaceKind.Lowland, 30).Where(m => m.Ground.Contains(SurfaceKind.Ocean)))
            foreach (int from in new[] { 0, 90, 180, 270 })
            {
                var open = map.OpenCells(Field.Rules);
                var start = map.NearestOpen(map.Edge(map.CrestM, from), Field.Rules);
                var enemy = GroupState.Fresh(101, Field.Data.GroundGroups["rifle-section"], 1, map.NearestOpen(new Vec2d(from < 180 ? 0 : 6000, from < 180 ? 0 : 4000), Field.Rules), 0, 0, Field.Runner);
                var report = Field.Runner.Run(new ClashSetup(1, 0, map, 1.2, map.CrestM, new[]
                {
                    new ClashSide("Red", ClashPlan.Withdraw, map.CrestM, new[] { GroupState.Fresh(1, Field.Data.GroundGroups["tank-squad"], 1, start, 0, 0, Field.Runner) }), new ClashSide("Blue", ClashPlan.Hold, enemy.PositionM, new[] { enemy }),
                }));
                var end = report.Sides[0].End.Single().PositionM;
                Assert.That((end - map.CrestM).Length, Is.LessThan(60), $"from {from}, {start}");
                crossed += map.Clear(start, map.CrestM, open) ? 0 : 1;
            }
        TestContext.Out.WriteLine($"{crossed} went round water");
        Assert.That(crossed, Is.GreaterThan(8));
    }

    [Test]
    public void TheStraightWay_IsClear_OnlyWhenEveryCellOnItIsOpen()
    {
        var map = Flat();
        var open = Enumerable.Repeat(true, 9600).ToArray();
        open[10 * 120 + 10] = false;
        Assert.That(map.Clear(new Vec2d(25, 525), new Vec2d(1025, 525), open), Is.False);
        Assert.That(map.Clear(new Vec2d(25, 575), new Vec2d(1025, 575), open), Is.True);
        Assert.That(map.Clear(new Vec2d(475, 575), new Vec2d(575, 475), open), Is.False, "aslant right through it");
        Assert.That(map.Clear(new Vec2d(475, 525), new Vec2d(525, 575), open), Is.False, "past its corner");
        Assert.That(map.Clear(new Vec2d(525, 525), new Vec2d(1025, 1025), open), Is.True, "out of it");
        Assert.That(map.Clear(new Vec2d(0, 0), new Vec2d(6000, 4000), Enumerable.Repeat(true, 9600).ToArray()), Is.True);
        Assert.That(map.NearestOpen(new Vec2d(505, 525), open), Is.EqualTo(new Vec2d(475, 525)));
    }

    /// <summary>A battle from a save has its cells, whatever the generator does now; one from before there were roads has none.</summary>
    [Test]
    public void ASavedField_IsAsItWas_AndAnOldOneHasNoRoads()
    {
        var map = Maps(Earth, SurfaceKind.Lowland, 1).Single();
        AssertSame(GroundBattleJson.Copy(map), map);
        var old = JObject.FromObject(map);
        old.Remove(nameof(BattleTerrain.Ways));
        var loaded = old.ToObject<BattleTerrain>()!;
        Assert.That(loaded.Ways, Is.Empty);
        Assert.That(loaded.WayAt(5000), Is.EqualTo(GroundWay.None));
        Assert.That(loaded.OpenCells(Field.Rules), Has.Length.EqualTo(9600));
    }

    // ----- pictures -----

    static GroundMapView ViewOf(BattleTerrain map) => new(map.Columns, map.Rows, map.CellM, map.HeightM, map.Cover, map.Ground, map.Trench, map.Wrecks, map.Craters) { Ways = map.Ways };

    static void Save(uint[] pixels, int width, int height, SDL.PixelFormat format, string path)
    {
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        var surface = SDL.CreateSurfaceFrom(width, height, format, handle.AddrOfPinnedObject(), width * 4);
        Assert.That(SDL.SavePNG(surface, path), Is.True, SDL.GetError());
        SDL.DestroySurface(surface);
        handle.Free();
    }

    /// <summary>Pictures of fields of several climates, flat and in 3D, in proc-battle-maps-previews in the folder for temporary files. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        string folder = Directory.CreateDirectory(Path.Combine("/tmp", "proc-battle-maps-previews")).FullName;
        bool River(BattleTerrain m) => m.Ways.Contains(GroundWay.Bridge) && m.Ways.Contains(GroundWay.Ford);
        void Draw(string name, BodySurface surface, SurfaceKind kind, Func<BattleTerrain, bool> which, int skip = 0)
        {
            var map = Sites(surface, kind, 60).Select(s => At(surface, s)).Where(which).Skip(skip).First();
            var view = ViewOf(map);
            Save(GroundMapRaster.Pixels(view), view.Columns * GroundMapRaster.Scale, view.Rows * GroundMapRaster.Scale, SDL.PixelFormat.RGBA8888, Path.Combine(folder, name + "-2d.png"));
            var player = new GroundClashPlayer(GroundClashView.None(1, 0, "") with
            {
                BeatMinutes = 5, Map = view, ObjectiveXM = map.CrestM.X, ObjectiveYM = map.CrestM.Y, ObjectiveRadiusM = Field.Rules.ObjectiveRadiusM, Frames = new[] { Array.Empty<GroundGroupFrame>(), Array.Empty<GroundGroupFrame>() },
            });
            var scene = new GroundScene3D(player);
            void Shot(string what)
            {
                scene.Paint(1280, 800, 0, 0, null, -1);
                Save(scene.Picture.Pixels, 1280, 800, SDL.PixelFormat.ABGR8888, Path.Combine(folder, $"{name}-3d{what}.png"));
            }
            scene.Camera.Resize(new Vector2(1280, 800));
            Shot("");
            var crossing = Enumerable.Range(0, map.Ways.Length).Where(c => map.Ways[c] == GroundWay.Bridge).Select(map.MiddleOf).DefaultIfEmpty(map.CrestM).First();
            scene.Camera.Look(new Vector2((float)crossing.X, (float)crossing.Y), -60, 24, 1100);
            Shot("-close");
        }
        // What it costs: a field, and a clash of 24 groups on one with a river and on one without.
        var fields = Sites(Earth, SurfaceKind.Lowland, 40).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var maps = fields.Select(s => At(Earth, s)).ToList();
        TestContext.Out.WriteLine($"a field: {watch.Elapsed.TotalMilliseconds / fields.Count:0.0} ms");
        foreach (var some in new[] { maps.Where(River).Take(8).ToList(), maps.Where(m => !m.Ground.Contains(SurfaceKind.Ocean)).Take(8).ToList() })
        {
            var setups = some.Select(map => Field.Meeting(1) with
            {
                Terrain = map, ObjectiveM = map.CrestM, Sides = Field.Meeting(1).Sides.Select((s, i) => s with { Groups = Field.Force(1 + 100 * i, map.CrestM + new Vec2d(i == 0 ? -2000 : 2000, 0), i == 0, 0).Select(g => g with { PositionM = map.NearestOpen(g.PositionM, Field.Rules) }).ToList() }).ToList(),
            }).ToList();
            foreach (var setup in setups)
                Field.Runner.Run(setup);
            watch.Restart();
            foreach (var setup in setups)
                Field.Runner.Run(setup);
            TestContext.Out.WriteLine($"a clash: {watch.Elapsed.TotalMilliseconds / setups.Count:0.0} ms");
        }

        Draw("earthlike-river", Earth, SurfaceKind.Lowland, River);
        Draw("earthlike-river-2", Earth, SurfaceKind.Lowland, River, 5);
        Draw("earthlike-lake", Earth, SurfaceKind.Lowland, m => m.Ground.Contains(SurfaceKind.Ocean) && !m.Ways.Contains(GroundWay.Ford));
        Draw("earthlike-dry", Earth, SurfaceKind.Lowland, m => !m.Ground.Contains(SurfaceKind.Ocean));
        Draw("tundra", Earth, SurfaceKind.Ice, m => m.Ground.Contains(SurfaceKind.Lowland));
        Draw("desert", DesertWorld, SurfaceKind.Sand, _ => true);
        Draw("desert-2", DesertWorld, SurfaceKind.Sand, _ => true, 3);
        Draw("ice", IceWorld, SurfaceKind.Ice, _ => true);
        Draw("airless-moon", Moon, SurfaceKind.Regolith, _ => true);
        Draw("volcanic", VolcanicWorld, SurfaceKind.Rock, m => m.Ways.Contains(GroundWay.Bridge));
    }
}
