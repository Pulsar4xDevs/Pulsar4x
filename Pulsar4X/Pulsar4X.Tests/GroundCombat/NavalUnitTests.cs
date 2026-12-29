using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Vessels, hovercraft and vehicles that swim: how deep the water is, what floats on it, where they go, and how they fight. The pictures are in the other part.</summary>
[TestFixture]
public partial class NavalUnitTests
{
    const string PatrolBoat = "patrol-boat", Gunboat = "gunboat", LandingShip = "landing-ship", Hovercraft = "hovercraft", Amphibious = "amphibious-carrier";
    static readonly string[] Naval = { PatrolBoat, Gunboat, LandingShip, Hovercraft, Amphibious };

    static readonly ClashTestField Field = new(coarse: true);
    static readonly BodySurface Earth = BodySurfaces.SurfaceFor(new BodySurfaceParams(42, SurfaceStyle.Rocky, 6.371e6, 0.306, 15, 1, 71, 0.66, 0, 0.05));
    static readonly BodySurface VolcanicWorld = BodySurfaces.SurfaceFor(new BodySurfaceParams(13, SurfaceStyle.Rocky, 6e6, 0.2, 460, 40, 0, 1, 0, 0.2));

    static IEnumerable<BattleTerrain> Maps(BodySurface surface, SurfaceKind kind, int count)
        => Enumerable.Range(0, 4000).Select(i => BodySurface.FibonacciPoint(i * 1597 % 4000, 4000)).Select(p => (Latitude: Math.Asin(p.z) * 180 / Math.PI, Longitude: Math.Atan2(p.y, p.x) * 180 / Math.PI))
            .Where(p => surface.Sample(p.Latitude, p.Longitude).Kind == kind).Take(count).Select(p => BattleTerrain.Generate(surface, p.Latitude, p.Longitude, Field.Rules));

    static readonly List<BattleTerrain> Wet = Maps(Earth, SurfaceKind.Lowland, 40).Where(m => m.Ground.Contains(SurfaceKind.Ocean)).ToList();

    static List<GroundComponentBlueprint> Parts(string design) => Field.Data.GroundDesigns[design].PartsIn(Field.Data).ToList();
    static ClashRunner.Piece Piece(string design) => Field.Runner.PieceOf(design);

    /// <summary>A draft of a stock design with some parts taken off and others put on.</summary>
    static GroundDesignBlueprint Changed(string design, string[] off, params string[] on)
    {
        var from = Field.Data.GroundDesigns[design];
        return GroundDesigner.Draft(new GroundDesignSpec("New", "", from.Components.Where(c => !off.Contains(c)).Concat(on).ToList(), 0) { CustomHull = from.CustomHull!.Asked }, Field.Data, "new", 1);
    }

    static string? Problem(GroundDesignBlueprint design) => GroundDesigner.Problem(design, 0, Field.Data);

    // ----- water -----

    [Test]
    public void Water_IsShallowInFords_DeepInTheMiddleOfRivers_AndNowhereElse()
    {
        Assert.That(Wet, Has.Count.GreaterThan(10));
        double deepest = 0;
        foreach (var map in Wet)
        {
            bool Water(int cell) => map.Ground[cell] == SurfaceKind.Ocean;
            for (int cell = 0; cell < map.Ground.Length; cell++)
                if (!Water(cell))
                    Assert.That(map.DepthAt(cell), Is.Zero, "land");
                else if (map.WayAt(cell) == GroundWay.Ford)
                    Assert.That(map.DepthAt(cell), Is.InRange(0.39, 0.91), "a ford");
                else
                    Assert.That(map.DepthAt(cell), Is.InRange(1.99, 18.01), "a river, a lake or water under a bridge");
            // By the shore against further out.
            var open = Enumerable.Range(0, map.Ground.Length).Where(c => Water(c) && map.WayAt(c) != GroundWay.Ford).ToList();
            bool Shore(int c) => c % map.Columns > 0 && !Water(c - 1) || c % map.Columns < map.Columns - 1 && !Water(c + 1) || c >= map.Columns && !Water(c - map.Columns) || c < map.Ground.Length - map.Columns && !Water(c + map.Columns);
            if (open.Any(c => !Shore(c)))
                Assert.That(open.Where(c => !Shore(c)).Average(map.DepthAt), Is.GreaterThan(open.Where(Shore).Average(map.DepthAt)));
            deepest = Math.Max(deepest, open.Max(map.DepthAt));
        }
        Assert.That(deepest, Is.GreaterThan(8), "some lake is deep");
    }

    [Test]
    public void Lava_AndTheGroundOfOldSaves_HaveNoDepth_AndNobodyGoesOnThem()
    {
        var lava = Maps(VolcanicWorld, SurfaceKind.Rock, 20).First(m => m.Ground.Contains(SurfaceKind.Lava));
        Assert.That(lava.WaterDepthM, Is.All.Zero);
        foreach (string design in Naval)
        {
            var open = GroundGoing.OpenTo(Piece(design), lava, Field.Rules);
            for (int cell = 0; cell < open.Length; cell++)
                if (lava.Ground[cell] == SurfaceKind.Lava && lava.WayAt(cell) != GroundWay.Bridge)
                    Assert.That(open[cell], Is.False, design);
        }

        var saved = Newtonsoft.Json.Linq.JObject.FromObject(Wet[0]);
        saved.Remove(nameof(BattleTerrain.WaterDepthM));
        var old = saved.ToObject<BattleTerrain>()!;
        Assert.That(Enumerable.Range(0, old.Ground.Length).Select(old.DepthAt), Is.All.Zero);
        Assert.That(GroundGoing.OpenTo(Piece(PatrolBoat), old, Field.Rules), Is.All.False);
    }

    [Test]
    public void LandUnits_CrossWaterOnlyByFordsAndBridges_AsBefore()
    {
        foreach (var map in Wet)
            foreach (string design in new[] { "rifle-soldier", "tank", "troop-carrier", "supply-truck" })
            {
                var open = GroundGoing.OpenTo(Piece(design), map, Field.Rules);
                Assert.That(open, Is.EqualTo(map.OpenCells(Field.Rules)), design);
                for (int cell = 0; cell < open.Length; cell++)
                    if (map.Ground[cell] == SurfaceKind.Ocean)
                        Assert.That(open[cell], Is.EqualTo(map.WayAt(cell) is GroundWay.Ford or GroundWay.Bridge));
            }
    }

    // ----- what floats -----

    [Test]
    public void TheStarterDesigns_FloatAsTheyShould() => Assert.Multiple(() =>
    {
        foreach (string id in Naval)
        {
            var design = Field.Data.GroundDesigns[id];
            var piece = Piece(id);
            var view = GroundCustomHull.ViewOf(design.CustomHull!, design.CustomHull!.Asked!, Parts(id));
            TestContext.Out.WriteLine(FormattableString.Invariant($"{design.Name}: {Parts(id).Sum(p => p.MassKg):0} kg, hull {view.MassKg:0} kg, {view.LengthM:0.0} x {view.WidthM:0.0} x {view.HeightM:0.0} m, draft {piece.DraftM:0.00} m, {piece.SpeedMs * 3.6:0.0} km/h on land, {piece.WaterSpeedMs * 3.6:0.0} on water; {string.Join(", ", design.CustomHull.Hull.Hull!.Blocks.Select(b => b.Name))}; {Problem(design)}"));
            Assert.That(Problem(design), Is.Null, design.Name);
        }
        Assert.That(Piece(PatrolBoat).DraftM, Is.InRange(0.6, 1.2));
        Assert.That(Piece(Gunboat).DraftM, Is.InRange(1.8, 3.5));
        Assert.That(Piece(Hovercraft).DraftM, Is.Zero);
        Assert.That(Piece(PatrolBoat).WaterSpeedMs, Is.GreaterThan(Piece(Gunboat).WaterSpeedMs));
        Assert.That(Piece(Hovercraft).WaterSpeedMs, Is.GreaterThan(Piece("tank").SpeedMs));
        Assert.That(Piece(Amphibious).WaterSpeedMs, Is.GreaterThan(0).And.LessThan(Piece(Amphibious).SpeedMs), "slower than on land");
        Assert.That(Piece("tank").WaterSpeedMs, Is.Zero);
    });

    [Test]
    public void WhatCannotFloat_IsToldWhatItLacks() => Assert.Multiple(() =>
    {
        Assert.That(Problem(Changed(PatrolBoat, new[] { "combustion-engine" })), Does.Contain("no engine"));
        Assert.That(Problem(Changed(PatrolBoat, Array.Empty<string>(), "truck-axle")), Does.Contain("water like a boat"));
        Assert.That(Problem(Changed(Hovercraft, new[] { "thrust-fans" })), Does.Contain("Add Thrust fans"));
        Assert.That(Problem(Changed("tank", Array.Empty<string>(), "thrust-fans")), Does.Contain("push a hovercraft"));
        Assert.That(Problem(Changed(PatrolBoat, Array.Empty<string>(), "swim-drive")), Does.Contain("Take it off"));
        Assert.That(Problem(Changed("tank", Array.Empty<string>(), "swim-drive")), Does.Contain("It would sink"), "too much armour");
        Assert.That(Problem(Changed(Amphibious, new[] { "swim-drive" })), Is.Null, "an ordinary carrier");
        Assert.That(GroundFloating.SpeedOf(Changed(Amphibious, new[] { "swim-drive" }).PartsIn(Field.Data).ToList(), Field.Rules), Is.Zero);
    });

    [Test]
    public void Draft_GrowsWithTheWeight_AndIsTheSameWhateverTheWorld()
    {
        var parts = Parts(PatrolBoat);
        double before = GroundFloating.DraftM(parts), kg = parts.Sum(p => p.MassKg);
        parts.Add(new GroundComponentBlueprint { UniqueID = "ballast", Name = "Ballast", Kind = GroundComponentKind.Cargo, MassKg = kg / 4 });
        Assert.That(GroundFloating.DraftM(parts), Is.EqualTo(1.25 * before).Within(1e-6));
        Assert.That(GroundFloating.SpeedOf(parts, Field.Rules), Is.LessThanOrEqualTo(GroundFloating.SpeedOf(Parts(PatrolBoat), Field.Rules)));
    }

    // ----- where they go -----

    [Test]
    public void AVessel_GoesOnlyWhereTheWaterIsAsDeepAsItsDraft()
    {
        int shallow = 0, deep = 0;
        foreach (var map in Wet)
        {
            bool[] patrol = GroundGoing.OpenTo(Piece(PatrolBoat), map, Field.Rules), gun = GroundGoing.OpenTo(Piece(Gunboat), map, Field.Rules);
            for (int cell = 0; cell < patrol.Length; cell++)
            {
                if (patrol[cell])
                    Assert.That((map.Ground[cell], map.DepthAt(cell) >= Piece(PatrolBoat).DraftM), Is.EqualTo((SurfaceKind.Ocean, true)));
                if (gun[cell])
                    Assert.That((patrol[cell], map.DepthAt(cell) >= Piece(Gunboat).DraftM), Is.EqualTo((true, true)));
            }
            (shallow, deep) = (shallow + map.NavigableCells(1).Count(c => c), deep + map.NavigableCells(3.5).Count(c => c));
        }
        Assert.That(deep, Is.InRange(1, shallow - 1), "a deeper vessel has less water");
    }

    [Test]
    public void AHovercraft_GoesOverWaterAndLevelLand_AndNotUpSteepOrWoodedSlopes()
    {
        bool shut = false;
        foreach (var map in Wet)
        {
            var open = GroundGoing.OpenTo(Piece(Hovercraft), map, Field.Rules);
            for (int cell = 0; cell < open.Length; cell++)
                if (open[cell] && map.Ground[cell] != SurfaceKind.Ocean && map.WayAt(cell) == GroundWay.None)
                    Assert.That((map.SteepnessAt(cell) <= Field.Rules.HoverMostClimb, map.Cover[cell] <= Field.Rules.HoverMostCover), Is.EqualTo((true, true)));
                else
                    shut |= !open[cell] && map.Ground[cell] != SurfaceKind.Ocean;
            Assert.That(open.Where((o, c) => o && map.Ground[c] == SurfaceKind.Ocean), Is.Not.Empty);
            Assert.That(open.Where((o, c) => o && map.Ground[c] != SurfaceKind.Ocean), Is.Not.Empty);
        }
        Assert.That(shut, Is.True, "some land is too steep or too wooded");
    }

    /// <summary>Two places on the two sides of a river that a tank has to go a long way round for.</summary>
    static (BattleTerrain Map, Vec2d From, Vec2d To) AcrossARiver()
    {
        foreach (var map in Wet)
        {
            bool[] tank = GroundGoing.OpenTo(Piece("tank"), map, Field.Rules), hover = GroundGoing.OpenTo(Piece(Hovercraft), map, Field.Rules);
            for (int row = 4; row < map.Rows - 4; row += 3)
                for (int column = 2; column < map.Columns - 24; column += 3)
                {
                    int a = row * map.Columns + column, b = a + 20;
                    var (from, to) = (map.MiddleOf(a), map.MiddleOf(b));
                    if (!tank[a] || !tank[b] || map.Clear(from, to, tank) || !map.Clear(from, to, hover))
                        continue;
                    var round = GroundPaths.Around(map, from, to, tank, _ => 1);
                    if (round.Count > 0 && (round[^1] - to).Length < 1 && Length(from, round) > 1.6 * (to - from).Length)
                        return (map, from, to);
                }
        }
        throw new InconclusiveException("no such river");
    }

    static double Length(Vec2d from, IEnumerable<Vec2d> way) => way.Aggregate((At: from, Sum: 0.0), (s, p) => (p, s.Sum + (p - s.At).Length)).Sum;

    static GroupState Group(int id, string design, Vec2d at, double facing = 0)
        => GroupState.Fresh(id, Field.Data.GroundGroups[design], 1, at, facing, 0, Field.Runner);

    [Test]
    public void HovercraftAndSwimmers_GoStraightAcrossARiver_ThatATankGoesRound()
    {
        var (map, from, to) = AcrossARiver();
        foreach (var (group, crosses) in new[] { ("hovercraft-squad", true), ("amphibious-squad", true), ("tank-squad", false) })
        {
            // Nobody is near enough to shoot: the enemy holds a far corner.
            var far = map.NearestOpen(to.Y > map.WidthM / 2 ? new Vec2d(map.LengthM, 0) : new Vec2d(map.LengthM, map.WidthM), Field.Rules);
            var setup = Field.Meeting(1) with
            {
                Terrain = map, ObjectiveM = to,
                Sides = new[]
                {
                    new ClashSide("Red", ClashPlan.Frontal, map.NearestOpen(new Vec2d(0, from.Y), Field.Rules), new[] { Group(1, group, from) }),
                    new ClashSide("Blue", ClashPlan.Hold, far, new[] { Group(101, "supply-column", far) }),
                },
            };
            var moves = Field.Runner.Run(setup).Events.OfType<GroupMoved>().Where(m => m.GroupId == 1).ToList();
            Assert.That(moves, Is.Not.Empty, group);
            bool wet = moves.Any(m => Enumerable.Range(0, 41).Any(i => map.Afloat(m.FromM + (m.ToM - m.FromM) * (i / 40.0))));
            double gone = Length(moves[0].FromM, moves.Select(m => m.ToM));
            TestContext.Out.WriteLine($"{group}: {gone:0} m in {moves.Count} beats for {(to - from).Length:0} m, over water: {wet}, ends {(moves[^1].ToM - to).Length:0} m from it");
            if (!crosses)
                Assert.That(gone, Is.GreaterThan(1.4 * (to - from).Length), "round by a bridge or a ford");
            else
            {
                Assert.That(wet, Is.True, group);
                Assert.That((moves[^1].ToM - to).Length, Is.LessThan(Field.Rules.ObjectiveRadiusM), group);
                Assert.That(gone, Is.LessThan(1.15 * (to - from).Length), "without a detour");
            }
        }
    }

    [Test]
    public void OverTheSea_GoOnlyThoseWhoFloat()
    {
        var rules = Field.Data.GroundCombatRules[CoreIds.GroundCombatRules];
        var battle = rules.Battle!;
        RouteOver Over(params string[] groups) => GroundTransports.GoesOver(groups.Select((g, i) => Group(i + 1, g, Vec2d.Zero)).ToList(), Field.Data, battle);
        Assert.Multiple(() =>
        {
            Assert.That(Over("patrol-boat-squad", "gunboat-squad"), Is.EqualTo(RouteOver.Water));
            Assert.That(Over("hovercraft-squad", "amphibious-squad"), Is.EqualTo(RouteOver.LandAndWater));
            Assert.That(Over("patrol-boat-squad", "tank-squad"), Is.EqualTo(RouteOver.Land));
            Assert.That(Over("hovercraft-squad", "rifle-section"), Is.EqualTo(RouteOver.LandAndWater), "there is room for them aboard");
            Assert.That(Over("hovercraft-squad", "rifle-section", "rifle-section", "rifle-section"), Is.EqualTo(RouteOver.Land));
        });

        // Between two dry places with only sea on the straight way.
        var dry = Enumerable.Range(0, 3000).Select(i => BodySurface.FibonacciPoint(i, 3000)).Select(p => new RoutePoint(Math.Asin(p.z) * 180 / Math.PI, Math.Atan2(p.y, p.x) * 180 / Math.PI))
            .Where(p => Math.Abs(p.LatitudeDeg) < 50 && Earth.Sample(p.LatitudeDeg, p.LongitudeDeg).Kind == SurfaceKind.Lowland).ToList();
        double radius = Earth.Params.RadiusM;
        bool Sea(RoutePoint a, RoutePoint b) => LandRoutes.DistanceKm(a, b, radius) is var km && Enumerable.Range(1, 9).Count(i => LandRoutes.At(new[] { a, b }, km * i / 10, radius) is var p && Earth.Sample(p.LatitudeDeg, p.LongitudeDeg).Kind == SurfaceKind.Ocean) > 4;
        var (from, to) = dry.SelectMany(a => dry.Select(b => (a, b))).First(p => LandRoutes.DistanceKm(p.a, p.b, radius) is > 400 and < 1500 && Sea(p.a, p.b));
        double direct = LandRoutes.DistanceKm(from, to, radius);
        var land = LandRoutes.Find(Earth, from, to, rules);
        var both = LandRoutes.Find(Earth, from, to, rules, RouteOver.LandAndWater);
        TestContext.Out.WriteLine($"{direct:0} km; over land {(land == null ? "no way" : $"{LandRoutes.LengthKm(land, radius):0} km")}, over both {(both == null ? "no way" : $"{LandRoutes.LengthKm(both, radius):0} km")}");
        Assert.That(both, Is.Not.Null);
        Assert.That(LandRoutes.LengthKm(both!, radius), Is.LessThan(1.1 * direct));
        if (land != null)
            Assert.That(LandRoutes.LengthKm(land, radius), Is.GreaterThan(LandRoutes.LengthKm(both!, radius)));
        // Vessels go from shore to shore, and nowhere from far inland.
        var inland = dry.First(p => Enumerable.Range(0, 24).All(i => Earth.Sample(p.LatitudeDeg + 6 * Math.Sin(i * Math.PI / 12), p.LongitudeDeg + 6 * Math.Cos(i * Math.PI / 12)).Kind != SurfaceKind.Ocean && Earth.Sample(p.LatitudeDeg + 3 * Math.Sin(i * Math.PI / 12), p.LongitudeDeg + 3 * Math.Cos(i * Math.PI / 12)).Kind != SurfaceKind.Ocean));
        Assert.That(LandRoutes.Find(Earth, inland, to, rules, RouteOver.Water), Is.Null);
    }

    // ----- battles -----

    /// <summary>A flotilla and a land force on each side, from the west and the east.</summary>
    static GroundBattle Battle(BattleTerrain map, ClashTestField field, int seed)
    {
        var battle = new GroundBattle
        {
            Seed = SeedTree.Root(seed), AirDensityKgM3 = 1.225, Terrain = map, ObjectiveM = map.CrestM, SideNames = new[] { "Red", "Blue" }, WindowOpens = ClashTestField.Contact,
        };
        foreach (int side in new[] { 0, 1 })
        {
            var groups = new[] { "patrol-boat-squad", "patrol-boat-squad", "gunboat-squad", "hovercraft-squad", "amphibious-squad", "rifle-section", "rifle-section", "tank-squad" }
                .Select((g, i) => GroupState.Fresh(i + 1, field.Data.GroundGroups[g], 1, map.CrestM, 0, 0, field.Runner)).ToList();
            battle.Join(field.Runner, side, side == 0 ? "Red army" : "Blue army", groups, side == 0 ? ArmyPosture.Attack : ArmyPosture.Defend, side == 0 ? 180 : 0, ClashTestField.Contact, 100);
        }
        return battle;
    }

    static bool IsBoat(GroupState g) => g.GroupDesignId is "patrol-boat-squad" or "gunboat-squad";

    /// <summary>The boats of all battles start, stay and end on water that is deep enough. Returns how often each kind of target was fired at from the water.</summary>
    static (int AtShore, int AtBoats, int FromShore, int Hits) CheckOnWater(GroundBattle battle, ClashTestField field)
    {
        var (atShore, atBoats, fromShore, hits) = (0, 0, 0, 0);
        foreach (var report in battle.Reports)
        {
            var start = report.Sides.SelectMany(s => s.Start).ToDictionary(g => g.Id);
            var boats = start.Values.Where(IsBoat).Select(g => g.Id).ToHashSet();
            foreach (var (id, at) in start.Values.Where(IsBoat).Select(g => (g.Id, g.PositionM)).Concat(report.Events.OfType<GroupMoved>().Where(m => boats.Contains(m.GroupId)).Select(m => (m.GroupId, m.ToM))))
                Assert.That(battle.Terrain.DepthAt(battle.Terrain.CellAt(at)), Is.GreaterThanOrEqualTo(start[id].Members.Max(m => field.Runner.PieceOf(m.DesignId).DraftM)), $"{start[id].GroupDesignId} at {at}");
            foreach (var fire in report.Events.OfType<GroupFired>())
                if (boats.Contains(fire.GroupId))
                    (atShore, atBoats, hits) = (atShore + (boats.Contains(fire.TargetId) ? 0 : 1), atBoats + (boats.Contains(fire.TargetId) ? 1 : 0), hits + fire.Hits);
                else if (boats.Contains(fire.TargetId))
                    fromShore++;
            Assert.That(report.Events.OfType<ObjectiveTaken>().Select(e => e.ByGroupId), Has.None.Matches<int>(boats.Contains), "the objective is on land");
        }
        return (atShore, atBoats, fromShore, hits);
    }

    [Test]
    public void Vessels_StayOnTheWater_AndSupportThoseOnLandFromThere()
    {
        var maps = Wet.Where(m => m.NavigableCells(Piece(Gunboat).DraftM).Contains(true)).Take(12).ToList();
        Assert.That(maps, Has.Count.GreaterThan(5));
        var (atShore, atBoats, fromShore, hits) = (0, 0, 0, 0);
        for (int i = 0; i < maps.Count; i++)
        {
            var battle = Field.Fight(Battle(maps[i], Field, i + 1), most: 3);
            var seen = CheckOnWater(battle, Field);
            (atShore, atBoats, fromShore, hits) = (atShore + seen.AtShore, atBoats + seen.AtBoats, fromShore + seen.FromShore, hits + seen.Hits);
            foreach (var g in battle.Armies.SelectMany(a => a.Groups).Where(IsBoat))
                Assert.That(g.DugIn, Is.Zero, "nobody digs in on the water");
        }
        TestContext.Out.WriteLine($"{maps.Count} battles: vessels fired {atShore} times at the shore and {atBoats} times at vessels, with {hits} hits, and were fired at {fromShore} times from the shore");
        Assert.That((atShore > 0, atBoats > 0, fromShore > 0, hits > 0), Is.EqualTo((true, true, true, true)));
    }

    [Test]
    public void WithoutWater_VesselsAreAshoreAndStayThere_AndTheBattleGoesOn()
    {
        var dry = Maps(Earth, SurfaceKind.Lowland, 40).First(m => !m.Ground.Contains(SurfaceKind.Ocean));
        var battle = Field.Fight(Battle(dry, Field, 5), most: 3);
        Assert.That(battle.Reports, Is.Not.Empty);
        foreach (var report in battle.Reports)
        {
            var boats = report.Sides.SelectMany(s => s.Start).Where(IsBoat).Select(g => g.Id).ToHashSet();
            Assert.That(report.Events.OfType<GroupMoved>().Where(m => boats.Contains(m.GroupId) && (m.ToM - m.FromM).Length > 0), Is.Empty, "they only turn");
        }
        Assert.That(battle.Reports.SelectMany(r => r.Events).OfType<GroupMoved>(), Is.Not.Empty);
    }

    /// <summary>With the damage engine of the game: shells hit the deckhouse, the turret and the armour of vessels, and what is in them.</summary>
    [Test, Category("Slow")]
    public void InDamageSim3D_VesselsAreHitAndHit_AndTheSameBattleComesOutTheSame()
    {
        var field = BattleTests.FullField();
        var map = Wet.First(m => m.NavigableCells(Piece(Gunboat).DraftM).Contains(true) && CheckOnWater(Field.Fight(Battle(m, Field, 1), most: 1), Field) is { AtShore: > 0, Hits: > 0 });
        string Record(GroundBattle battle) => string.Join("\n", battle.Reports.SelectMany(r => r.Events));
        GroundBattle Fought() => field.Fight(Battle(BattleTerrainCopy(map), field, 1), most: 2);
        var fought = Fought();
        var seen = CheckOnWater(fought, field);
        Assert.That(fought.Reports, Has.All.Property(nameof(ClashReport.Coarse)).False);
        TestContext.Out.WriteLine($"fired at the shore {seen.AtShore}, at vessels {seen.AtBoats}, from the shore {seen.FromShore}, hits {seen.Hits}");
        Assert.That(seen.Hits, Is.GreaterThan(0));
        Assert.That(Record(Fought()), Is.EqualTo(Record(fought)));
    }

    /// <summary>A battle leaves craters and wrecks on its ground.</summary>
    static BattleTerrain BattleTerrainCopy(BattleTerrain map) => Newtonsoft.Json.Linq.JObject.FromObject(map).ToObject<BattleTerrain>()!;
}
