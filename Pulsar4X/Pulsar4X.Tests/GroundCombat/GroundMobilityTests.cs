using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>How fast units on feet, wheels and tracks go over different ground in a clash.</summary>
[TestFixture]
public class GroundMobilityTests
{
    static readonly ClashTestField Field = Steady();

    /// <summary>Those who withdraw go no faster than in an advance: what is tested is the ground. <see cref="GroundHasteTests"/> has the rest.</summary>
    static ClashTestField Steady()
    {
        var field = new ClashTestField(coarse: true);
        field.Rules.Haste = new();
        // Nor in dashes, whose speed hangs on the engine (ClashDashTests).
        field.Rules.Dash = null;
        field.Renew();
        return field;
    }

    static double Share(GroundMobility? mobility, SurfaceKind ground, double cover = 0, double climb = 0) => GroundGoing.Share(mobility, ground, cover, climb, Field.Rules);

    /// <summary>
    /// The speed, m/s, at which one group of these designs goes east over a field that is all alike and rises evenly that way. It has orders
    /// to leave, because trucks without anybody to supply stay where they are otherwise.
    /// </summary>
    static double Drives(ClashTestField field, SurfaceKind ground, double climb, double cover, params string[] designs)
    {
        var terrain = field.Terrain(1);
        Array.Fill(terrain.Ground, ground);
        Array.Fill(terrain.Cover, (float)cover);
        Array.Clear(terrain.ObstacleM);
        for (int cell = 0; cell < terrain.HeightM.Length; cell++)
            terrain.HeightM[cell] = (float)(cell % terrain.Columns * terrain.CellM * climb);
        var design = new GroundGroupBlueprint { UniqueID = "test", Name = "Test", Members = designs.ToDictionary(d => d, _ => 1) };
        field.Data.GroundGroups["test"] = design;
        var group = GroupState.Fresh(1, design, 1, new Vec2d(500, 2000), 0, 0, field.Runner);
        var enemy = GroupState.Fresh(101, field.Data.GroundGroups["rifle-section"], 1, new Vec2d(terrain.LengthM - 100, 3900), 0, 0, field.Runner);
        var moved = field.Runner.Run(new ClashSetup(1, 0, terrain, 1.2, new Vec2d(3000, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Withdraw, new Vec2d(terrain.LengthM, 2000), new[] { group }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, 2000), new[] { enemy }),
        })).Events.OfType<GroupMoved>().First(m => m.GroupId == 1);
        return (moved.ToM - moved.FromM).Length / (field.Rules.BeatMinutes * 60);
    }

    [TestCase("tank", GroundMobility.Tracks)]
    [TestCase("light-scout-tank", GroundMobility.Tracks)]
    [TestCase("heavy-tank", GroundMobility.Tracks)]
    [TestCase("troop-carrier", GroundMobility.Tracks)]
    [TestCase("troop-truck", GroundMobility.Wheels)]
    [TestCase("supply-truck", GroundMobility.Wheels)]
    [TestCase("anti-tank-gun", GroundMobility.Wheels)]
    [TestCase("field-howitzer", GroundMobility.Wheels)]
    [TestCase("rifle-soldier", GroundMobility.Feet)]
    [TestCase("medic", GroundMobility.Feet)]
    public void AStockDesign_GoesOn(string design, GroundMobility mobility) => Assert.That(Field.Runner.PieceOf(design).Mobility, Is.EqualTo(mobility));

    [Test]
    public void TheStockData_HaveEveryKindOfMobility_AndSayWhatAllRunningGearIs()
    {
        Assert.That(Field.Data.GroundComponents.Values.Where(c => c.Kind == GroundComponentKind.RunningGear).Select(c => c.Mobility), Is.Not.Empty.And.None.Null);
        Assert.That(Field.Rules.Mobility.Keys, Is.EquivalentTo(Enum.GetValues<GroundMobility>().Except(new[] { GroundMobility.Boat })), "a boat goes on no ground at all");
        var land = new[] { SurfaceKind.Lowland, SurfaceKind.Regolith, SurfaceKind.Sand, SurfaceKind.Rock, SurfaceKind.Ice, SurfaceKind.SeaIce };
        foreach (var (kind, its) in Field.Rules.Mobility)
        {
            Assert.That(its.GroundSpeed.Keys, Is.EquivalentTo(land), kind.ToString());
            Assert.That(its.GroundSpeed.Values.Append(its.WoodsSpeed).Append(its.RoadSpeed), Is.All.GreaterThan(0), kind.ToString());
        }
        double Climb(GroundMobility kind) => Field.Rules.Mobility[kind].ClimbSlowdown!.Value;
        Assert.That(Field.Rules.Mobility.Keys.MinBy(Climb), Is.EqualTo(GroundMobility.Legs));
        Assert.That(Field.Rules.Mobility.Keys.MaxBy(Climb), Is.EqualTo(GroundMobility.Wheels));
    }

    [TestCase(SurfaceKind.Lowland, 1, 1, 1)]
    [TestCase(SurfaceKind.Sand, 0.8, 0.45, 0.85)]
    [TestCase(SurfaceKind.Rock, 0.85, 0.5, 0.85)]
    [TestCase(SurfaceKind.Ice, 0.7, 0.5, 0.8)]
    public void SoldiersTrucksAndTanks_GoAtTheirOwnPaceOverTheGround(SurfaceKind ground, double feet, double wheels, double tracks)
    {
        Assert.That(Drives(Field, ground, 0, 0, "rifle-soldier"), Is.EqualTo(Field.Rules.PersonSpeedMs * feet).Within(1e-6));
        Assert.That(Drives(Field, ground, 0, 0, "supply-truck"), Is.EqualTo(Field.Rules.VehicleSpeedMs * wheels).Within(1e-6));
        Assert.That(Drives(Field, ground, 0, 0, "tank"), Is.EqualTo(Field.Rules.VehicleSpeedMs * tracks).Within(1e-6));
    }

    [Test]
    public void Uphill_WheelsLoseMost_AndDownhillNobodyLosesAnything()
    {
        double On(string design, double climb) => Drives(Field, SurfaceKind.Lowland, climb, 0, design) / Field.Runner.PieceOf(design).SpeedMs;
        double feet = On("rifle-soldier", 0.2), wheels = On("supply-truck", 0.2), tracks = On("tank", 0.2);
        Assert.That(wheels, Is.EqualTo(1 / 2.4).Within(1e-4));
        Assert.That(tracks, Is.EqualTo(1 / 1.8).Within(1e-4));
        Assert.That(feet, Is.EqualTo(1 / 1.7).Within(1e-4));
        Assert.That(On("supply-truck", -0.2), Is.EqualTo(1).Within(1e-6));
    }

    [Test]
    public void EnoughCoverIsWoods_WhichNeverMakeTheGroundFaster()
    {
        Assert.That(Drives(Field, SurfaceKind.Lowland, 0, 0.5, "supply-truck"), Is.EqualTo(Field.Rules.VehicleSpeedMs * 0.4).Within(1e-6));
        Assert.That(Share(GroundMobility.Tracks, SurfaceKind.Lowland, 0.5), Is.EqualTo(0.7));
        Assert.That(Share(GroundMobility.Tracks, SurfaceKind.Lowland, Field.Rules.WoodsAtCover - 0.01), Is.EqualTo(1));
        Assert.That(Share(GroundMobility.Feet, SurfaceKind.Ice, 0.5), Is.EqualTo(0.7), "not the 0.8 of woods");
    }

    [Test]
    public void AMixedGroup_GoesAtThePaceOfWhoeverIsSlowestOnThatGround()
    {
        double person = Field.Rules.PersonSpeedMs, vehicle = Field.Rules.VehicleSpeedMs;
        // As fast as each other on a plain; on sand the truck holds the tank back.
        Assert.That(Drives(Field, SurfaceKind.Lowland, 0, 0, "tank", "supply-truck"), Is.EqualTo(vehicle).Within(1e-6));
        Assert.That(Drives(Field, SurfaceKind.Sand, 0, 0, "tank", "supply-truck"), Is.EqualTo(vehicle * 0.45).Within(1e-6));
        // Soldiers are slower than a truck on a plain, and the truck than they on a steep slope of sand.
        Assert.That(Drives(Field, SurfaceKind.Lowland, 0, 0, "rifle-soldier", "supply-truck"), Is.EqualTo(person).Within(1e-6));
        Assert.That(Drives(Field, SurfaceKind.Sand, 0.2, 0, "rifle-soldier", "supply-truck"), Is.EqualTo(vehicle * 0.45 / 2.4).Within(1e-4).And.LessThan(person * 0.8 / 1.7));
    }

    [Test]
    public void NobodyCrossesSeaOrLava_WhateverTheirOwnTableSays()
    {
        var rules = JsonConvert.DeserializeObject<GroundClashRulesBlueprint>("""{ "GroundSpeed": { "Ocean": 0, "Lava": 0 }, "Mobility": { "Hover": { "GroundSpeed": { "Ocean": 1 } } } }""")!;
        Assert.That(GroundGoing.Share(GroundMobility.Hover, SurfaceKind.Ocean, 0, 0, rules), Is.Zero);
        foreach (var kind in Enum.GetValues<GroundMobility>())
            foreach (var ground in new[] { SurfaceKind.Ocean, SurfaceKind.Lava, SurfaceKind.Cloud })
                Assert.That(Share(kind, ground), Is.Zero, $"{kind} on {ground}");
    }

    [Test]
    public void DataFromBeforeTheTable_GoByTheSpeedsThatAllShare()
    {
        // As they stood: no kinds of running gear and no table.
        var old = Steady();
        old.Rules.Mobility = JsonConvert.DeserializeObject<GroundClashRulesBlueprint>("""{ "GroundSpeed": { "Sand": 0.7 }, "ClimbSlowdown": 4 }""")!.Mobility;
        Assert.That(old.Rules.Mobility, Is.Empty);
        foreach (string design in new[] { "tank", "supply-truck", "rifle-soldier" })
        {
            double full = old.Runner.PieceOf(design).SpeedMs;
            Assert.That(Drives(old, SurfaceKind.Sand, 0, 0.5, design), Is.EqualTo(full * 0.7).Within(1e-6), design);
            Assert.That(Drives(old, SurfaceKind.Lowland, 0.2, 0, design), Is.EqualTo(full / 1.8).Within(1e-4), design);
        }

        // A mod's own track that does not say what it is, beside the new table.
        var track = JsonConvert.DeserializeObject<GroundComponentBlueprint>("""{ "UniqueID": "old-track", "Kind": "RunningGear", "MassKg": 1000 }""")!;
        Assert.That(GroundGoing.MobilityOf(new[] { track }, false), Is.Null);
        Assert.That(Share(null, SurfaceKind.Sand, 0.5, 0.2), Is.EqualTo(0.7 / 1.8).Within(1e-9));
        // What has no running gear at all is dragged on foot.
        Assert.That(GroundGoing.MobilityOf(new List<GroundComponentBlueprint>(), false), Is.EqualTo(GroundMobility.Feet));
    }
}
