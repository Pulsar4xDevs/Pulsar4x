using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Movement;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Spaceport and shuttlebay rework 1219: every template property's description and formulas evaluate (the NCalc apostrophe crash),
/// the shuttlebay's Shuttle Class dropdown, trimmed stats, one-shuttle default, fuel consumption on range and the drop class, the
/// Spaceport's pads and rated delta-v, and the ground-to-orbit rules (the climb to orbit, a Spaceport to lift off Earth, drop
/// shuttles one way down onto a world with air).
/// </summary>
[TestFixture]
public class SpaceportShuttlebayTests
{
    Game _game = null!;
    ModDataStore _store = null!;
    Entity _faction = null!;
    int _designs;

    FactionDataStore Data => (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data;

    [SetUp]
    public void SetUp()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _game.Settings.EnforceSingleThread = true;
        _faction = FactionFactory.CreateBasicFaction(_game, "Port", "PRT", 0);
        _faction.FactionOwnerID = _faction.Id;
    }

    ComponentDesign Design(string templateId, params (string Key, double Value)[] properties)
    {
        Data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "port-test-" + (++_designs),
            Name = "Test",
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property { Key = p.Key, Value = new JValue(p.Value) }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    ComponentDesigner Designer(string templateId)
    {
        Data.Unlock(templateId);
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        return new(Data.ComponentTemplates[templateId], Data, factionTechDB);
    }

    // ---- task 1: the NCalc crash ----

    [Test]
    public void EveryTemplateProperty_DescriptionAndFormulas_EvaluateWithoutAnException()
    {
        var failures = new List<string>();
        foreach (var id in Data.LockedComponentTemplates.Keys.ToList())
            Data.Unlock(id);
        Assert.That(Data.ComponentTemplates.Count, Is.EqualTo(_store.ComponentTemplates.Count), "every template, basemod and scenario");
        foreach (var (id, template) in Data.ComponentTemplates.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            ComponentDesigner designer;
            try
            {
                if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionFactionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
                designer = new ComponentDesigner(template, Data, factionFactionTechDB);
            }
            catch (Exception e)
            {
                failures.Add($"{id}: designer: {e.GetBaseException().Message}");
                continue;
            }
            foreach (var property in designer.ComponentDesignProperties.Values)
            {
                try { _ = property.Description; }
                catch (Exception e) { failures.Add($"{id} / {property.Name}: description: {e.GetBaseException().Message}"); }
            }
        }
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    [TestCase("cargo-Shuttlebay")]
    [TestCase("spaceport")]
    [TestCase("planetary-spaceport-crate")]
    public void ShuttlebayAndSpaceports_EveryPropertyValueEvaluates(string templateId)
    {
        var designer = Designer(templateId);
        foreach (var property in designer.ComponentDesignProperties.Values)
        {
            Assert.DoesNotThrow(() => _ = property.Description, property.Name);
            if (property.GuiHint is GuiHint.GuiTextDisplay or GuiHint.GuiSelectionMaxMinInt or GuiHint.GuiSelectionMaxMin or GuiHint.GuiEnumSelectionList)
                Assert.That(double.IsFinite(property.Value), property.Name);
        }
    }

    // ---- task 2: shuttlebay designer ----

    [Test]
    public void ShuttleClass_IsANamedDropdown_LongRangeStillNeedsComposites()
    {
        var designer = Designer("cargo-Shuttlebay");
        Assert.That(designer.TryGetProperty("Shuttle Class", out var cls));
        Assert.That(cls!.GuiHint, Is.EqualTo(GuiHint.GuiEnumSelectionList));
        Assert.That(cls.EnumType, Is.EqualTo(typeof(ShuttleClass)));
        Assert.That(cls.Value, Is.EqualTo((double)ShuttleClass.Standard));
        Assert.That(cls.MinValue, Is.EqualTo((double)ShuttleClass.Light), "cargo drop pods 1219: no drop shuttles");
        Assert.That(cls.MaxValue, Is.EqualTo((double)ShuttleClass.Standard), "Long-range needs Composite Materials");
        Assert.That((int)ShuttleClass.Light, Is.EqualTo(1), "stock designs keep their numbers");
        Assert.That((int)ShuttleClass.LongRange, Is.EqualTo(3));
    }

    [Test]
    public void ShuttlebayDesigner_ShowsOnlyRateRangeRowsAndDecks_AndDefaultsToOneShuttle()
    {
        var designer = Designer("cargo-Shuttlebay");
        var shown = designer.ComponentDesignProperties.Values.Where(p => p.GuiHint == GuiHint.GuiTextDisplay).Select(p => p.Name).ToList();
        Assert.That(shown, Is.EquivalentTo(new[] { "Rows", "Decks", "Transfer Rate", "Transfer Range" }));
        Assert.That(designer.TryGetProperty("Shuttle Count", out var count));
        Assert.That(count!.Value, Is.EqualTo(1));
        Assert.That(designer.TryGetProperty("Bay Volume", out var volume), "hidden stats are still computed");
        Assert.That(volume!.Value, Is.GreaterThan(15));
    }

    // ---- task 3: spaceport ----

    [Test]
    public void StockSpaceport_FourHeavyPads_LiftsToAnyEarthOrbit()
    {
        var port = Design("spaceport", ("Launch Pads", 4), ("Rated Delta-v", 14000));
        var transfer = port.GetAttribute<CargoTransferAtb>();
        Assert.That(transfer.TransferRate_kgs, Is.EqualTo(4 * 50000 / 3600.0).Within(1e-6), "4 pads x 50 t an hour");
        Assert.That(transfer.RatedDv_ms, Is.EqualTo(14000));
        Assert.That(transfer.TransferRange_ms, Is.InRange(17800, 18000), "a trickle beyond the rated delta-v");
        Assert.That(port.VolumePerUnit, Is.EqualTo(100000).Within(1), "the old stock size");

        var low = Design("spaceport", ("Launch Pads", 4), ("Rated Delta-v", 5000));
        var eight = Design("spaceport", ("Launch Pads", 8), ("Rated Delta-v", 14000));
        Assert.That(low.GetAttribute<CargoTransferAtb>().TransferRate_kgs, Is.EqualTo(transfer.TransferRate_kgs).Within(1e-9), "the rate is the pads'");
        Assert.That(low.GetAttribute<CargoTransferAtb>().TransferRange_ms, Is.LessThan(transfer.TransferRange_ms));
        Assert.That(low.VolumePerUnit, Is.LessThan(port.VolumePerUnit), "smaller rockets, smaller pads");
        Assert.That(eight.GetAttribute<CargoTransferAtb>().TransferRate_kgs, Is.EqualTo(2 * transfer.TransferRate_kgs).Within(1e-6), "linear in the pads");
    }

    /// <summary>The Spaceport's inputs are its pads and rated delta-v (and the ship-launch fuel); a design file with the old Launch Vehicle still loads.</summary>
    [Test]
    public void SpaceportDesigner_HasPadsAndRatedDeltaV_AndIgnoresTheRetiredLaunchVehicle()
    {
        var designer = Designer("spaceport");
        var inputs = designer.ComponentDesignProperties.Values.Where(p => p.GuiHint is not (GuiHint.None or GuiHint.GuiTextDisplay)).Select(p => p.Name);
        Assert.That(inputs, Is.EquivalentTo(new[] { "Launch Pads", "Payload Class", "Rated Delta-v", "Launch Fuel" }));
        Assert.That(designer.ComponentDesignProperties["Rated Delta-v"].Value, Is.EqualTo(14000));

        var old = Design("spaceport", ("Launch Pads", 4), ("Launch Vehicle", 1)).GetAttribute<CargoTransferAtb>();
        Assert.That(old.RatedDv_ms, Is.EqualTo(14000));
    }

    [Test]
    public void Spaceport_RocketTechsRaiseItsRangeAndRatedLimit_AndShrinkItsPads()
    {
        double MaxRated()
        {
            var rated = Designer("spaceport").ComponentDesignProperties["Rated Delta-v"];
            rated.SetMax();
            return rated.MaxValue;
        }
        var before = Design("spaceport", ("Launch Pads", 4), ("Rated Delta-v", 14000));
        Assert.That(MaxRated(), Is.EqualTo(18000));
        Data.Unlock("tech-conventional-engine-fuel-consumption");
        for (int i = 0; i < 10; i++)
            Data.IncrementTechLevel("tech-conventional-engine-fuel-consumption");
        var after = Design("spaceport", ("Launch Pads", 4), ("Rated Delta-v", 14000));
        Assert.That(after.GetAttribute<CargoTransferAtb>().TransferRange_ms, Is.GreaterThan(before.GetAttribute<CargoTransferAtb>().TransferRange_ms));
        Assert.That(after.VolumePerUnit, Is.LessThan(before.VolumePerUnit));
        Assert.That(MaxRated(), Is.EqualTo(20000), "18000 / 0.9");
    }

    // ---- payload class (1225) ----

    [Test]
    public void PayloadClass_RunsFrom10To100Tonnes_AndSlipResearchRaisesItTo220()
    {
        double Max()
        {
            var payload = Designer("spaceport").ComponentDesignProperties["Payload Class"];
            payload.SetMin();
            payload.SetMax();
            Assert.That(payload.MinValue, Is.EqualTo(10));
            Assert.That(payload.Value, Is.EqualTo(50), "the default");
            return payload.MaxValue;
        }
        Assert.That(Max(), Is.EqualTo(100));
        Data.Unlock("tech-shipyard-slip-max-size");
        Data.IncrementTechLevel("tech-shipyard-slip-max-size");
        Assert.That(Max(), Is.EqualTo(105), "5 t a level");
        for (int level = 1; level < 24; level++)
            Data.IncrementTechLevel("tech-shipyard-slip-max-size");
        Assert.That(Max(), Is.EqualTo(220));
        Data.IncrementTechLevel("tech-shipyard-slip-max-size");
        Assert.That(Max(), Is.EqualTo(220), "no further");
    }

    /// <summary>What a pad launches from Earth is the cargo curve at Earth's climb, between the payload class and twice it, 220 t at most.</summary>
    [TestCase(50, 14000, 100)]
    [TestCase(50, 10000, 64.6)]
    [TestCase(50, 9400, 50)]
    [TestCase(110, 14000, 220)]
    [TestCase(110, 10000, 142.2)]
    [TestCase(220, 10000, 220)] // 284 t by the curve
    [TestCase(50, 2500, 50)] // below Earth's climb: rated for its payload class, for the worlds it reaches
    public void ShipLaunchMass_IsTheCargoCurveAtEarthsClimb(double payload, double ratedDv, double tonnes)
    {
        var port = Design("spaceport", ("Payload Class", payload), ("Rated Delta-v", ratedDv));
        var launch = port.GetAttribute<Pulsar4X.Ships.LaunchComplexAtb>();
        Assert.That(launch.MaxTonnage / 1000, Is.EqualTo(tonnes).Within(0.1));
        Assert.That(launch.RatedDv_mps, Is.EqualTo(ratedDv));

        var bay = port.GetAttribute<CargoTransferAtb>().Bay;
        double curve = bay.RateAt(Pulsar4X.Ships.SurfaceLimits.EarthDv_mps) / bay.RateKgS * bay.PayloadKg;
        Assert.That(launch.MaxTonnage, Is.EqualTo(Math.Clamp(curve, bay.PayloadKg, Pulsar4X.Ships.SurfaceLimits.EarthCap_kg)).Within(1), "one curve for cargo and ships");
    }

    [Test]
    public void DraggingEitherSlider_ChangesShipLaunchMass_AndTheDescriptions()
    {
        var designer = Designer("spaceport");
        var properties = designer.ComponentDesignProperties;
        var mass = properties["Ship Launch Mass"];
        Assert.That(mass.Value, Is.EqualTo(100_000));
        Assert.That(properties["Rated Delta-v"].Description, Does.Contain("full 50 t").And.Contain("up to 100 t"));

        properties["Rated Delta-v"].SetValueFromInput(10_000);
        Assert.That(mass.Value, Is.EqualTo(64_600).Within(100));
        properties["Payload Class"].SetValueFromInput(80);
        Assert.That(mass.Value, Is.EqualTo(1.6 * 64_600).Within(200), "the curve scales with the class");
        Assert.That(properties["Rated Delta-v"].Description, Does.Contain("full 80 t").And.Contain("up to 160 t"));
        properties["Payload Class"].SetValueFromInput(500);
        Assert.That(properties["Payload Class"].Value, Is.EqualTo(100), "held to the research's limit");

        foreach (var name in new[] { "Payload Class", "Rated Delta-v", "Ship Launch Mass" })
            Assert.That(properties[name].Description.Split('\n'), Has.Length.LessThanOrEqualTo(3).And.All.Length.LessThanOrEqualTo(110), name);
    }

    [Test]
    public void PayloadClass_ScalesThePadsTheRateAndTheVehicle()
    {
        var stock = Design("spaceport", ("Launch Pads", 4));
        var twice = Design("spaceport", ("Launch Pads", 4), ("Payload Class", 100));
        Assert.That(Designer("spaceport").ComponentDesignProperties["Pad Volume"].Value, Is.EqualTo(22_500).Within(1e-6), "the default pad");
        Assert.That(stock.VolumePerUnit, Is.EqualTo(10_000 + 4 * 22_500).Within(1));
        Assert.That(twice.VolumePerUnit, Is.EqualTo(10_000 + 4 * 45_000).Within(1));
        Assert.That(twice.MassPerUnit, Is.GreaterThan(stock.MassPerUnit));

        var (one, two) = (stock.GetAttribute<CargoTransferAtb>(), twice.GetAttribute<CargoTransferAtb>());
        Assert.That(two.TransferRate_kgs, Is.EqualTo(2 * one.TransferRate_kgs).Within(1e-6));
        Assert.That((two.PayloadKg, two.MaxPayloadKg, two.DryMassKg), Is.EqualTo((100_000.0, 200_000.0, 50_000.0)));
    }

    [Test]
    public void PrefabSpaceport_ReachesOffMars_ButNotOffEarth()
    {
        var prefab = Design("planetary-spaceport-crate", ("Cargo Transfer Rate", 10), ("Transfer Range", 7000)).GetAttribute<CargoTransferAtb>();
        Assert.That(prefab.TransferRange_ms, Is.EqualTo(7000));
        var sol = Sol();
        Assert.That(prefab.TransferRange_ms, Is.GreaterThan(SurfaceLaunch.LaunchDv_mps(Body(sol, "Mars")) + 1500));
        Assert.That(prefab.TransferRange_ms, Is.LessThan(SurfaceLaunch.LaunchDv_mps(Body(sol, "Earth"))));
    }

    [Test]
    public void PrefabSpaceport_TransferRange_IsAWholeNumber()
    {
        var designer = Designer("planetary-spaceport-crate");
        var range = designer.ComponentDesignProperties["Transfer Range"];
        Assert.That(range.GuiHint, Is.EqualTo(GuiHint.GuiSelectionMaxMinInt));
        Assert.That(range.Value, Is.EqualTo(7000));
        Assert.That(Design("planetary-spaceport-crate").GetAttribute<CargoTransferAtb>().TransferRange_ms, Is.EqualTo(7000));

        // The designer's slider and typed input both go through SetValueFromInput.
        range.SetValueFromInput(7342.61);
        Assert.That(range.Value, Is.EqualTo(7343));
        Assert.That(designer.GetAttribute<CargoTransferAtb>().TransferRange_ms, Is.EqualTo(7343));
        Assert.That(designer.CreateDesign(_faction).GetAttribute<CargoTransferAtb>().TransferRange_ms, Is.EqualTo(7343));

        // A design file with a fractional range loads as a whole number too.
        Assert.That(Design("planetary-spaceport-crate", ("Transfer Range", 7342.4)).GetAttribute<CargoTransferAtb>().TransferRange_ms, Is.EqualTo(7342));
    }

    // ---- ground to orbit ----

    StarSystem? _sol;

    StarSystem Sol()
    {
        if (_sol != null)
            return _sol;
        StarSystemFactory.LoadFromBlueprint(_game, _store.Systems["system-sol"]);
        return _sol = _game.Systems.Single(s => s.ID == "system-sol");
    }

    static Entity Body(StarSystem sol, string name) => NameLookup.GetFirstEntityWithName(sol, name);

    [TestCase("Earth", 9200, 9600, true, true)]
    [TestCase("Mars", 4300, 4800, true, true)] // the game's Mars has 0.87 atm
    [TestCase("Luna", 1600, 2000, false, false)]
    [TestCase("Ceres", 200, 600, false, false)]
    public void ClimbToOrbit_FollowsGravityRadiusAndAir(string name, double low, double high, bool air, bool needsPort)
    {
        var body = Body(Sol(), name);
        Assert.That(SurfaceLaunch.LaunchDv_mps(body), Is.InRange(low, high));
        Assert.That(SurfaceLaunch.HasAtmosphere(body), Is.EqualTo(air));
        Assert.That(SurfaceLaunch.NeedsSpaceport(body), Is.EqualTo(needsPort));
    }

    static readonly TestCargoItem Goods = new() { ID = 9001, UniqueID = "port-goods", Name = "Goods", CargoTypeID = "general-storage", MassPerUnit = 1, VolumePerUnit = 0.001 };

    (Entity colony, Entity ship) GroundAndOrbit(string bodyName, (double Rate, double Range)[] groundBays, (double Rate, double Range)[] shipBays,
        double altitude_m = 400_000)
    {
        var sol = Sol();
        var body = Body(sol, bodyName);
        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM;

        var colony = Entity.Create();
        var ground = new CargoStorageDB("general-storage", 1e6);
        if (groundBays.Length > 0)
            ground.SetTransferBays(groundBays.Select(b => new TransferBay(b.Rate, b.Range)).ToList());
        sol.AddEntity(colony, new BaseDataBlob[]
        {
            new ColonyInfoDB(new Dictionary<int, long>(), body), ground, new PositionDB(new Vector3(radius, 0, 0), body), new NameDB("Test Colony"),
        });

        var ship = Entity.Create();
        var hold = new CargoStorageDB("general-storage", 1e6);
        hold.SetTransferBays(shipBays.Select(b => new TransferBay(b.Rate, b.Range)).ToList());
        sol.AddEntity(ship, new BaseDataBlob[]
        {
            hold, new PositionDB(new Vector3(radius + altitude_m, 0, 0), body), new MassVolumeDB { MassDry = 10000 }, new NameDB("Test Ship"),
        });
        ground.AddCargoByUnit(Goods, 1000);
        hold.AddCargoByUnit(Goods, 1000);
        return (colony, ship);
    }

    [Test]
    public void ShipToShip_HasNoClimb_ShipToGround_Does()
    {
        var (colony, ship) = GroundAndOrbit("Earth", Array.Empty<(double, double)>(), new[] { (10.0, 1500.0) });
        double dv = CargoTransferProcessor.CalcDVDifference_m(ship, colony);
        Assert.That(dv, Is.InRange(9400, 10000), "Earth to a 400 km orbit: about 9.4 km/s up and a little Hohmann");
        var leg = SurfaceLaunch.LegOf(ship, colony);
        Assert.That(leg.Surface, Is.EqualTo(colony));
        Assert.That(leg.DeorbitDv_mps, Is.LessThan(200));
    }

    [Test]
    public void Earth_WithoutASpaceport_LiftsNothing_AndSaysSo()
    {
        var (colony, ship) = GroundAndOrbit("Earth", Array.Empty<(double, double)>(), new[] { (10.0, 3000.0) });
        Assert.That(SurfaceLaunch.Rate(colony, ship), Is.EqualTo(0));
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(0), "ship shuttles do not reach the ground either");
        Assert.That(SurfaceLaunch.BlockedReason(colony, ship, _faction.Id), Does.StartWith("Build a Spaceport on Test Colony to lift cargo to orbit"));
        Assert.That(SurfaceLaunch.NoSpaceportReason(colony, ship, _faction.Id), Does.StartWith("Build a Spaceport on Test Colony"));
        Assert.That(SurfaceLaunch.BlockedReason(ship, colony, _faction.Id), Does.Contain("load cargo packed in drop pods"));
    }

    [Test]
    public void Earth_WithASpaceport_WorksBothWays_AtTheSpaceportsRate()
    {
        var (colony, ship) = GroundAndOrbit("Earth", new[] { (55.0, 14000.0) }, new[] { (16.0, 1500.0) });
        Assert.That(SurfaceLaunch.Rate(colony, ship), Is.EqualTo(55));
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(55));
        Assert.That(SurfaceLaunch.BlockedReason(colony, ship, _faction.Id), Is.Null);
    }

    [Test]
    public void Luna_IsAirless_ShipShuttlesThatReachWorkBothWays()
    {
        var (colony, ship) = GroundAndOrbit("Luna", Array.Empty<(double, double)>(), new[] { (12.0, 3000.0) }, altitude_m: 100_000);
        Assert.That(SurfaceLaunch.Rate(colony, ship), Is.EqualTo(12), "Long-range shuttles lift off Luna without a Spaceport");
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(12), "and land");

        var (colony2, ship2) = GroundAndOrbit("Luna", Array.Empty<(double, double)>(), new[] { (16.0, 1500.0) }, altitude_m: 100_000);
        Assert.That(SurfaceLaunch.Rate(colony2, ship2), Is.EqualTo(0), "Standard shuttles fall short of the 1.9 km/s climb");
        Assert.That(SurfaceLaunch.NoSpaceportReason(colony2, ship2, _faction.Id), Is.Null, "a longer-range shuttle could: not a Spaceport-only world");
    }

    [Test]
    public void Mars_PrefabSpaceport_LiftsToOrbit()
    {
        var (colony, ship) = GroundAndOrbit("Mars", new[] { (10.0, 7000.0) }, new[] { (16.0, 1500.0) });
        Assert.That(SurfaceLaunch.Rate(colony, ship), Is.EqualTo(10));
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(10));
    }

    /// <summary>
    /// The designer's 3D shuttlebay (<see cref="Pulsar4X.Damage.ShuttlebayModel3D"/>): a shuttle (body, wing and fin) for every shuttle the
    /// bay holds, and no two solids overlapping, bar a shuttle's own pieces, so nothing z-fights; the shuttles at the fore end.
    /// </summary>
    [TestCase(1, ShuttleClass.Standard)]
    [TestCase(2, ShuttleClass.Light)]
    [TestCase(3, ShuttleClass.Light)]
    [TestCase(6, ShuttleClass.Standard)]
    [TestCase(13, ShuttleClass.LongRange)]
    [TestCase(30, ShuttleClass.Standard)]
    public void Model3D_HasEveryShuttle_AndNoOverlaps(int count, ShuttleClass shuttleClass)
    {
        var pack = ShuttlebayPack.Of(count, shuttleClass);
        var (volumes, modules) = Pulsar4X.Damage.ShuttlebayModel3D.Build(pack, "test bay");
        Assert.That(modules.Select(m => m.SlotId), Is.EquivalentTo(new[] { "bay", "shuttles", "doors" }));
        var shuttles = volumes.Where(v => v.SlotId == "shuttles").ToList();
        Assert.That(shuttles.Count, Is.EqualTo(3 * count), "a body, a wing and a fin a shuttle");
        double aftOfShuttles = -pack.LengthM / 2 + pack.Column(0).From * pack.LengthM;
        Assert.That(shuttles.Min(v => v.CenterM.X - v.HalfExtentsM.X), Is.GreaterThanOrEqualTo(aftOfShuttles - 1e-6), "the handling strip aft of the shuttles");
        Assert.That(shuttles.Max(v => v.CenterM.X + v.HalfExtentsM.X), Is.LessThanOrEqualTo(pack.LengthM / 2 + 1e-6), "the shuttles at the fore end");

        int Owner(ModuleVolume3D v) => v.SlotId == "shuttles" ? shuttles.IndexOf(v) / 3 : -1;
        const double eps = 1e-6;
        var overlaps = new List<string>();
        for (int i = 0; i < volumes.Count; i++)
            for (int j = i + 1; j < volumes.Count; j++)
            {
                var a = volumes[i];
                var b = volumes[j];
                if (Owner(a) >= 0 && Owner(a) == Owner(b))
                    continue;
                bool apart = Math.Abs(a.CenterM.X - b.CenterM.X) >= a.HalfExtentsM.X + b.HalfExtentsM.X - eps
                    || Math.Abs(a.CenterM.Y - b.CenterM.Y) >= a.HalfExtentsM.Y + b.HalfExtentsM.Y - eps
                    || Math.Abs(a.CenterM.Z - b.CenterM.Z) >= a.HalfExtentsM.Z + b.HalfExtentsM.Z - eps;
                if (!apart)
                    overlaps.Add($"{a.SlotId} {i} at {a.CenterM} and {b.SlotId} {j} at {b.CenterM}");
            }
        Assert.That(overlaps, Is.Empty);
    }

    static void RunTransfer(Entity primary, Entity secondary, List<(ICargoable, long)> items, int seconds)
    {
        var data = new CargoTransferDataDB(primary, secondary, items);
        foreach (var end in new[] { primary, secondary })
        {
            if (!end.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var transfer = new CargoTransferDB(data) { ParentStorageDB = cargoStorageDB };
            end.SetDataBlob(transfer);
        }
        var processor = new CargoTransferProcessor();
        for (int i = 0; i < seconds; i++)
        {
            if (!primary.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(cargoTransferDB, 1);
            if (!secondary.TryGetDataBlob<CargoTransferDB>(out var secondaryCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(secondaryCargoTransferDB, 1);
        }
    }
}
