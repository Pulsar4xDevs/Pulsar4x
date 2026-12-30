using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Custom hulls: where the parts are arranged, the armour round them, what it weighs, and what a shot makes of it.</summary>
[TestFixture]
public class GroundCustomHullTests
{
    ModDataStore _data = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
    }

    List<string> PartsOf(string design) => _data.GroundDesigns[design].Components.ToList();

    GroundDesignBlueprint Draft(GroundCustomHullSpec hull, IEnumerable<string> parts) => GroundDesigner.Draft(new GroundDesignSpec("Test", "", parts.ToList(), 1) { CustomHull = hull }, _data, "test", 1);

    string? Problem(GroundDesignBlueprint design) => GroundDesigner.Problem(design, 1, _data);

    static readonly string[] _vehicles =
    {
        "tank", "light-scout-tank", "heavy-tank", "anti-tank-gun", "supply-truck", "field-howitzer", "self-propelled-howitzer", "troop-carrier", "troop-truck", "ambulance", "recovery-truck",
        "attack-jet", "attack-rotorcraft", "lift-gunship", "fighter-jet", "recon-jet", "lift-interceptor", "lift-scout", "anti-air-gun-truck", "anti-air-vehicle",
    };

    static Vec3d Centre(GroundDesignBlueprint design, string part, int number = 1)
        => design.CustomHull!.Spec.Places.Single(p => p.Component == part && p.Number == number) is var at ? new Vec3d(at.XM, at.YM, at.ZM) : default;

    static GroundCustomHullSpec Put(GroundDesignBlueprint design, string part, int number, Vec3d by) => design.CustomHull!.Spec with
    {
        Places = design.CustomHull.Spec.Places.Select(p => p.Component == part && p.Number == number ? p with { XM = p.XM + by.X, YM = p.YM + by.Y, ZM = p.ZM + by.Z } : p).ToList(),
    };

    static Vec3d DoubleArea(HullFace face)
    {
        var sum = Vec3d.Zero;
        for (int i = 2; i < face.CornersM.Count; i++)
        {
            Vec3d u = face.CornersM[i - 1] - face.CornersM[0], v = face.CornersM[i] - face.CornersM[0];
            sum += new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
        }
        return sum;
    }

    /// <summary>All that is true of any hull: closed, its blocks clear of one another, every part in it with its clearance and plate, and a scene.</summary>
    void IsWhole(GroundDesignBlueprint design, string what)
    {
        var hull = design.CustomHull!;
        var blocks = hull.Hull.Hull!.Blocks;
        var faces = GroundHullShape.Faces(blocks);
        var sum = faces.Aggregate(Vec3d.Zero, (s, f) => s + DoubleArea(f));
        Assert.That(sum.Dot(sum), Is.LessThan(1e-9), what + " is closed");
        for (int i = 0; i < blocks.Count; i++)
            for (int k = i + 1; k < blocks.Count; k++)
                Assert.That(GroundHullWrap.Meet(blocks[i], blocks[k]), Is.False, $"{what}: {blocks[i].Name} and {blocks[k].Name}");
        var scene = GroundSceneBuilder.Build(design, _data).Scene;
        Assert.That(scene.Geometry3D!.Modules.Count, Is.EqualTo(hull.Spec.Places.Count), what);
        Assert.That(hull.Hull.Hull.Layers.Select(l => l.Zones.Single()), Is.EquivalentTo(Enum.GetValues<HullZone>()));
        foreach (var part in scene.Geometry3D.Modules)
            foreach (var (x, y, z) in new[] { (1, 1, 1), (1, 1, -1), (1, -1, 1), (1, -1, -1), (-1, 1, 1), (-1, 1, -1), (-1, -1, 1), (-1, -1, -1) })
                Assert.That(blocks.Any(b => Holds(b, part.CenterM + new Vec3d(x * part.HalfExtentsM.X, y * part.HalfExtentsM.Y, z * part.HalfExtentsM.Z))), Is.True, $"{what}: {part.SlotId} sticks out");
    }

    static bool Holds(GroundBlockBlueprint block, Vec3d p) => Enumerable.Range(1, block.Levels.Count - 1).Any(i =>
    {
        var (a, b) = (block.Levels[i - 1], block.Levels[i]);
        double t = (p.Z - a.ZM) / (b.ZM - a.ZM);
        double At(Func<GroundLevelBlueprint, double> of) => of(a) + t * (of(b) - of(a));
        return t is > -1e-6 and < 1 + 1e-6 && p.X > At(l => l.RearM) - 1e-6 && p.X < At(l => l.FrontM) + 1e-6 && Math.Abs(p.Y - block.CentreYM) < At(l => l.HalfWidthM) + 1e-6;
    });

    [Test]
    public void ThePartsOfEveryStockVehicle_AreArranged_WithNothingInTheWayOfAnything([ValueSource(nameof(_vehicles))] string vehicle)
    {
        bool flies = GroundFlight.IsAircraft(_data.GroundDesigns[vehicle], _data);
        foreach (var style in Enum.GetValues<GroundHullStyle>())
            foreach (var engine in new[] { GroundEnginePlace.Rear, GroundEnginePlace.Front })
            {
                string what = $"{vehicle}, {style}, engine {engine}";
                var spec = new GroundCustomHullSpec { Style = style, Engine = engine };
                if (flies)
                    spec = spec with { FrontMm = 1.2, SidesMm = 1.2, RearMm = 1.2, RoofMm = 1.2, BellyMm = 1.2, Material = "steel" };
                var design = Draft(spec, PartsOf(vehicle));
                Assert.That(Problem(design), Is.Null, what);
                IsWhole(design, what);
                var hull = design.CustomHull!;
                var view = GroundCustomHull.ViewOf(hull, spec, design.PartsIn(_data));
                Assert.That(view.Parts.Any(p => p.Overlaps || p.Moved), Is.False, what);
                TestContext.Out.WriteLine(FormattableString.Invariant($"{what}: {view.LengthM:0.0} x {view.WidthM:0.0} x {view.HeightM:0.0} m, {view.MassKg / 1000:0.0} t ({hull.PlatesKg / 1000:0.0} t of plates), {hull.SurfaceM2:0} m2, {hull.InsideM3:0.0} m3; {string.Join(", ", hull.Hull.Hull!.Blocks.Select(b => b.Name))}"));
                Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(Draft(spec, PartsOf(vehicle))), Is.EqualTo(Newtonsoft.Json.JsonConvert.SerializeObject(design)), "the same again");
            }
    }

    [Test]
    public void ATank_IsLaidOutAsTanksAre()
    {
        var spec = new GroundCustomHullSpec { Engine = GroundEnginePlace.Rear };
        var tank = Draft(spec, PartsOf("tank"));
        Vec3d driver = Centre(tank, "crewman"), gun = Centre(tank, "tank-gun-75mm"), engine = Centre(tank, "tank-engine");
        Assert.That(driver.X, Is.GreaterThan(gun.X));
        Assert.That(engine.X, Is.LessThan(Centre(tank, "shell-rack-75mm-he").X));
        Assert.That(gun.Y, Is.Zero);
        Assert.That(Centre(tank, "tank-track", 1).Y, Is.EqualTo(-Centre(tank, "tank-track", 2).Y).And.GreaterThan(0.8));
        foreach (int crewman in new[] { 2, 3, 4 })
            Assert.That(Centre(tank, "crewman", crewman).Z, Is.GreaterThan(driver.Z + 0.5), "in the turret");
        foreach (var rack in tank.CustomHull!.Spec.Places.Where(p => p.Component.StartsWith("shell-rack")))
            Assert.That(rack.ZM, Is.LessThan(0.5), "on the floor");
        Assert.That(tank.CustomHull.Hull.Hull!.Blocks.Select(b => b.Name), Is.EqualTo(new[] { "hull", "turret" }));
        // A front that leans back, as asked for.
        var hull = tank.CustomHull.Hull.Hull.Blocks[0].Levels;
        Assert.That(Math.Atan2(hull[1].FrontM - hull[2].FrontM, hull[2].ZM - hull[1].ZM) * 180 / Math.PI, Is.EqualTo(50).Within(0.1));

        var front = Draft(spec with { Engine = GroundEnginePlace.Front }, PartsOf("tank"));
        Assert.That(Centre(front, "tank-engine").X, Is.GreaterThan(Centre(front, "crewman").X));
        var casemate = Draft(spec with { Style = GroundHullStyle.Casemate }, PartsOf("tank"));
        Assert.That(Centre(casemate, "tank-gun-75mm").Z, Is.LessThan(gun.Z - 0.4), "the gun is down among the crew");
        Assert.That(ClashRunner.SizeOf(GroundSceneBuilder.Build(casemate, _data)).TallM, Is.LessThan(ClashRunner.SizeOf(GroundSceneBuilder.Build(tank, _data)).TallM));

        var carrier = Draft(new GroundCustomHullSpec(), PartsOf("troop-carrier"));
        Assert.That(Centre(carrier, "troop-bench").X, Is.LessThan(Centre(carrier, "carrier-engine").X), "they get out at the back");
    }

    /// <summary>The slow way, which looks at every corner of every face for every cell, is what the figures of all designs were made with.</summary>
    [Test]
    public void WhatAHullShows_IsTheSame_AsWithEveryCellLookedAtFromAllCorners([Values("tank", "supply-truck", "fighter-jet", "attack-rotorcraft")] string vehicle)
    {
        var skin = GroundFlight.IsAircraft(_data.GroundDesigns[vehicle], _data) ? new GroundCustomHullSpec { Material = "steel", FrontMm = 1.2, SidesMm = 1.2, RearMm = 1.2, RoofMm = 1.2, BellyMm = 1.2 } : new();
        var faces = GroundSceneBuilder.Build(Draft(skin, PartsOf(vehicle)), _data).Scene.Hull!.Faces!;
        Vec3d x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
        foreach (var (across, up) in new[] { (y, z), (x, z), (x, y), (new Vec3d(0.6, 0.8, 0), z) })
        {
            const int cells = 80;
            var seen = faces.Select(f => f.CornersM.Select(p => new Vec2d(p.Dot(across), p.Dot(up))).ToArray()).ToList();
            double minX = seen.Min(f => f.Min(p => p.X)), maxX = seen.Max(f => f.Max(p => p.X)), minY = seen.Min(f => f.Min(p => p.Y)), maxY = seen.Max(f => f.Max(p => p.Y));
            int shown = Enumerable.Range(0, cells * cells).Count(i => seen.Any(f =>
            {
                double atX = minX + (maxX - minX) * (i % cells + 0.5) / cells, atY = minY + (maxY - minY) * (i / cells + 0.5) / cells;
                var angles = f.Select(q => Math.Atan2(q.Y - atY, q.X - atX)).Order().ToList();
                return angles.Skip(1).Zip(angles, (a, b) => a - b).Append(angles[0] + 2 * Math.PI - angles[^1]).Max() <= Math.PI;
            }));
            Assert.That(GroundAim.ShownM2(faces, across, up), Is.EqualTo((maxX - minX) * (maxY - minY) * shown / (cells * cells)));
        }
    }

    [Test]
    public void AnAircraft_HasItsWingsAndStoresBelow_AndItsRotorOnTop()
    {
        var skin = new GroundCustomHullSpec { Material = "steel", FrontMm = 1.2, SidesMm = 1.2, RearMm = 1.2, RoofMm = 1.2, BellyMm = 1.2 };
        var jet = Draft(skin, PartsOf("attack-jet"));
        Assert.That(Centre(jet, "aircraft-wing", 1).Y, Is.EqualTo(-Centre(jet, "aircraft-wing", 2).Y).And.GreaterThan(2));
        foreach (string hung in new[] { "bomb-rack", "bomb-pair", "air-to-ground-missiles" })
            Assert.That(Centre(jet, hung).Z, Is.LessThan(Centre(jet, "aircraft-wing").Z), hung);
        Assert.That(Centre(jet, "aircraft-cannon-30mm").X, Is.GreaterThan(Centre(jet, "crewman").X));
        Assert.That(GroundFlight.Rate(jet, _data, FlightWorld.Earth).Problem, Is.Empty);
        // With a tank's armour it stays on the ground, and that is said.
        Assert.That(Problem(Draft(new GroundCustomHullSpec(), PartsOf("attack-jet"))), Does.Contain("too heavy"));
        Assert.That(jet.CustomHull!.Hull.Hull!.Blocks.Select(b => b.Name), Is.SupersetOf(new[] { "hull", "wing 1", "pylon 1", "fin", "tailplane" }));
        var rotorcraft = Draft(skin, PartsOf("attack-rotorcraft"));
        Assert.That(rotorcraft.CustomHull!.Hull.Hull!.Blocks.Select(b => b.Name), Is.SupersetOf(new[] { "hull", "mast 1", "pylon 1", "pylon 2", "tail boom", "rotor blade 1" }));
        Assert.That(Draft(skin, PartsOf("lift-gunship")).CustomHull!.Hull.Hull!.Blocks.Select(b => b.Name), Is.SupersetOf(new[] { "hull", "thrusters 1", "thrusters 2" }));
        Assert.That(Centre(rotorcraft, "main-rotor").Z, Is.GreaterThan(rotorcraft.CustomHull!.Spec.Places.Where(p => p.Component != "main-rotor").Max(p => p.ZM)));
    }

    [Test]
    public void APartIsMoved_TheHullFollows_AndTheRestStays()
    {
        var spec = new GroundCustomHullSpec();
        var before = Draft(spec, PartsOf("tank"));
        var at = Centre(before, "tank-engine");
        // The fuel tank behind the engine makes room for it, and the tracks go outside of that.
        static bool Rests(GroundPartPlace p) => p.Component is not ("tank-engine" or "large-fuel-tank" or "tank-track");
        var after = Draft(spec with { Places = new[] { new GroundPartPlace("tank-engine", 1, at.X - 1, at.Y + 0.2, at.Z + 0.3) } }, PartsOf("tank"));
        Assert.That(Centre(after, "tank-engine"), Is.EqualTo(new Vec3d(Math.Round(at.X - 1, 3), Math.Round(at.Y + 0.2, 3), Math.Round(at.Z + 0.3, 3))));
        Assert.That(after.CustomHull!.Spec.Places.Where(Rests), Is.EqualTo(before.CustomHull!.Spec.Places.Where(Rests)));
        IsWhole(after, "moved");
        Assert.That(Problem(after), Is.Null);
        Assert.That(after.CustomHull.Hull.MassKg, Is.GreaterThan(before.CustomHull.Hull.MassKg), "a longer hull");
        var view = GroundCustomHull.ViewOf(after.CustomHull, spec with { Places = new[] { new GroundPartPlace("tank-engine", 1, 0, 0, 0) } }, after.PartsIn(_data));
        Assert.That(view.Parts.Where(p => p.Moved).Select(p => p.SlotId), Is.EqualTo(new[] { "tank-engine.1" }));
    }

    [Test]
    public void TwoPartsInOnePlace_AreFlagged_AndCannotBeSaved()
    {
        var tank = Draft(new GroundCustomHullSpec(), PartsOf("tank"));
        // On the driver's lap, by hand: everything stands where it was put.
        var by = Centre(tank, "crewman", 1) - Centre(tank, "crewman", 2);
        var both = Draft(Put(tank, "crewman", 2, by), PartsOf("tank"));
        Assert.That(Problem(both), Is.EqualTo("Crew member 1 and Crew member 2 are in the same place. Move one of them."));
        Assert.That(GroundCustomHull.ViewOf(both.CustomHull!, both.CustomHull!.Spec, both.PartsIn(_data)).Parts.Where(p => p.Overlaps).Select(p => p.SlotId), Is.EqualTo(new[] { "crewman.1", "crewman.2" }));
        // It is still there to be looked at.
        Assert.That(GroundSceneBuilder.Build(both, _data).Scene.Geometry3D!.Modules, Is.Not.Empty);
        // What nobody put anywhere makes room instead.
        var driver = Centre(tank, "crewman", 1);
        var made = Draft(new GroundCustomHullSpec { Places = new[] { new GroundPartPlace("crewman", 2, driver.X, driver.Y, driver.Z) } }, PartsOf("tank"));
        Assert.That(Problem(made), Is.Null);
        Assert.That(Centre(made, "crewman", 2), Is.EqualTo(driver));
        Assert.That(Centre(made, "crewman", 1), Is.Not.EqualTo(driver));
        IsWhole(made, "made room");
    }

    /// <summary>Wherever a player puts them: the hull is whole round any heap of parts.</summary>
    [Test]
    public void PartsPutAnywhere_AreWrappedAllTheSame([ValueSource(nameof(_vehicles))] string vehicle)
    {
        var random = new Random(7);
        double Any(double most) => (2 * random.NextDouble() - 1) * most;
        for (int n = 0; n < 12; n++)
        {
            var spec = new GroundCustomHullSpec { Style = (GroundHullStyle)(n % 2), FrontSlopeDeg = random.Next(0, 66), FrontMm = random.Next(1, 300), SidesMm = random.Next(1, 200), ClearanceM = random.Next(0, 3) * 0.05 };
            var parts = PartsOf(vehicle);
            var from = Draft(spec, parts).CustomHull!.Spec.Places;
            var places = from.Where(_ => random.Next(3) == 0).Select(p => p with { XM = p.XM + Any(3), YM = p.YM + Any(1.5), ZM = p.ZM + Any(1) }).ToList();
            IsWhole(Draft(spec with { Places = places }, parts), $"{vehicle} {n}");
        }
    }

    [Test]
    public void TheHullWeighsWhatItsPlatesDo_AndThickerOnesMakeItLarger()
    {
        var spec = new GroundCustomHullSpec();
        var tank = Draft(spec, PartsOf("tank"));
        var hull = tank.CustomHull!;
        double Mm(HullZone zone) => zone switch { HullZone.Bow => spec.FrontMm, HullZone.Broadside => spec.SidesMm, HullZone.Stern => spec.RearMm, HullZone.Dorsal => spec.RoofMm, _ => spec.BellyMm };
        double density = GroundSceneBuilder.Build(tank, _data).Scene.Materials.Single(m => m.Key == "armour-steel").DensityKgM3;
        double plates = GroundHullShape.Faces(hull.Hull.Hull!.Blocks).Sum(f => Math.Sqrt(DoubleArea(f).Dot(DoubleArea(f))) / 2 * Mm(f.Zone) / 1000 * density);
        Assert.That(hull.PlatesKg, Is.EqualTo(plates).Within(1));
        Assert.That(hull.Hull.MassKg, Is.EqualTo(plates + 35 * hull.SurfaceM2 + hull.MountKg).Within(1));
        Assert.That(GroundCustomHull.ViewOf(hull, spec, tank.PartsIn(_data)).LengthM, Is.InRange(5, 8.5));

        double Kg(GroundCustomHullSpec of) => Draft(of, PartsOf("tank")).CustomHull!.Hull.MassKg;
        foreach (var thicker in new[] { spec with { FrontMm = 120 }, spec with { SidesMm = 60 }, spec with { RearMm = 60 }, spec with { RoofMm = 30 }, spec with { BellyMm = 30 } })
            Assert.That(Kg(thicker), Is.GreaterThan(hull.Hull.MassKg));
        var heavy = Draft(spec with { SidesMm = 230 }, PartsOf("tank"));
        Assert.That(GroundCustomHull.ViewOf(heavy.CustomHull!, spec, heavy.PartsIn(_data)).WidthM - GroundCustomHull.ViewOf(hull, spec, tank.PartsIn(_data)).WidthM, Is.EqualTo(0.4).Within(0.003));

        // It is paid for by its weight, and pulled by its engine.
        var cost = ArmyRaising.CostOf(tank, _data);
        var stock = ArmyRaising.CostOf(_data.GroundDesigns["tank"], _data);
        double stockKg = _data.GroundDesigns["tank"].CustomHull!.Hull.MassKg;
        Assert.That(stock.KitKg - cost.KitKg, Is.EqualTo(stockKg - hull.Hull.MassKg).Within(1e-6));
        Assert.That(cost.Goods["armour-steel"], Is.EqualTo(hull.PlatesKg).Within(1e-6), "the plates");
        var stockHull = _data.GroundDesigns["tank"].CustomHull!;
        Assert.That(stock.Goods["structural-steel"] - cost.Goods["structural-steel"], Is.EqualTo(stockKg - stockHull.PlatesKg - (hull.Hull.MassKg - hull.PlatesKg)).Within(1e-6), "the frame and the gun mount");
        Assert.That(stock.Goods["iron"], Is.EqualTo(cost.Goods["iron"]).Within(1e-6), "iron is for the ammunition only");
        double Speed(GroundDesignBlueprint of) => ClashRunner.SpeedOf(of.PartsIn(_data).ToList(), false, _data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!);
        var block = Draft(spec with { FrontMm = 400, SidesMm = 400, RearMm = 400 }, PartsOf("tank"));
        Assert.That(Speed(tank), Is.EqualTo(Speed(_data.GroundDesigns["tank"])));
        Assert.That(Speed(block), Is.LessThan(Speed(tank)));

        // Nonsense from a client becomes something that can be built.
        var odd = Draft(new GroundCustomHullSpec { Material = "cheese", FrontMm = double.NaN, SidesMm = -5, RoofMm = 1e9, FrontSlopeDeg = 89, ClearanceM = -1, Places = new[] { new GroundPartPlace("crewman", 1, 1e30, double.NaN, 0), new GroundPartPlace("nobody", 9, 0, 0, 0) } }, PartsOf("tank"));
        IsWhole(odd, "odd");
        Assert.That((odd.CustomHull!.Spec.Material, odd.CustomHull.Spec.FrontMm, odd.CustomHull.Spec.RoofMm), Is.EqualTo(("armour-steel", 1.0, 400.0)));
    }

    [Test]
    public void ACustomHull_NeedsWhatAnyVehicleNeeds()
    {
        string? Of(params string[] parts) => Problem(Draft(new GroundCustomHullSpec(), parts));
        Assert.That(Of("tank-engine", "tank-track", "tank-track", "tank-gun-75mm"), Is.EqualTo("It needs a crew."));
        Assert.That(Of("crewman", "tank-engine", "tank-gun-75mm"), Is.EqualTo("It has an engine and no tracks, wheels or legs."));
        Assert.That(Of("crewman", "tank-engine", "tank-track", "tank-track", "tank-gun-75mm"), Is.EqualTo("The Tank engine has no fuel. Add a Fuel tank."));
        Assert.That(Of("crewman", "tank-engine", "large-fuel-tank", "tank-track", "tank-track"), Does.StartWith("It needs a gun, supplies"));
        Assert.That(Of("crewman", "tank-engine", "tank-track", "aircraft-wing"), Does.Contain("not for both"));
        Assert.That(Of("crewman", "tank-engine", "large-fuel-tank", "tank-track", "tank-track", "tank-gun-75mm"), Is.Null, "the shells come with the gun");
        var empty = new GroundDesignSpec("Test", "", Array.Empty<string>(), 1) { CustomHull = new() };
        Assert.That(GroundDesigner.Problem(GroundDesigner.Draft(empty, _data, "test", 1), 1, _data, empty), Does.StartWith("Pick its components"));
    }

    DuelTableSampler Sampler()
    {
        var registry = new DamageEngineRegistry();
        DamageEnginePluginLoader.Shared.RegisterInto(registry);
        if (!(registry.TryGet(DamageEngineRegistry.DamageSim3DEngineId, out var factory) && factory.Info.Has(DamageCaps.GroundTargets)))
            Assert.Ignore("The DamageSim3D package here has no GroundTargets.");
        return new(_data, registry, DamageEngineRegistry.DamageSim3DEngineId, DamageEngineContext.Default with { ThreadCount = DuelTableSampler.MostThreads });
    }

    /// <summary>What the player does to it is met by the shots: a thicker side stops them, and shells in their way go off.</summary>
    [Test]
    public void AThickerPlate_AndMovedAmmunition_ChangeWhatAShotDoes()
    {
        var (tables, sampler) = (new DuelTables(), Sampler());
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        DuelTable Of(GroundDesignBlueprint design) => tables.Get(_data.GroundRounds["round-75mm-ap"], design, sampler);
        double Share(DuelTable table, GroundCondition of) => table.Row(GroundAspect.Side, GroundExposure.Open, 1, rules).ShareWithAny(of);

        var spec = new GroundCustomHullSpec { SidesMm = 40 };
        var tank = Draft(spec, PartsOf("tank"));
        var plain = Of(tank);
        Assert.That(plain.Coarse, Is.False, plain.Note);
        Assert.That(Of(Draft(spec, PartsOf("tank"))), Is.SameAs(plain), "made once");
        var thick = Of(Draft(spec with { SidesMm = 250 }, PartsOf("tank")));
        TestContext.Out.WriteLine($"out from the side: {Share(plain, GroundCondition.Out):P1}, with 250 mm {Share(thick, GroundCondition.Out):P1}");
        // Of 200 shots, so give or take 2 points. The tank's layout has moved it from 11 % to 8 %: its gun mount, the sight and the periscope.
        Assert.That(Share(plain, GroundCondition.Out), Is.GreaterThan(0.05));
        Assert.That(Share(thick, GroundCondition.Out), Is.LessThan(Share(plain, GroundCondition.Out) / 2));

        // All the shells up in the turret's sides and back, a metre over where they lay.
        var racks = tank.CustomHull!.Spec.Places.Where(p => p.Component.StartsWith("shell-rack")).ToList();
        var high = Draft(tank.CustomHull.Spec with
        {
            Places = tank.CustomHull.Spec.Places.Select(p => racks.IndexOf(p) is var n and >= 0 ? p with { XM = -2.2 - 0.9 * (n / 2), YM = n % 2 == 0 ? 0.4 : -0.4, ZM = 1.5 } : p).ToList(),
        }, PartsOf("tank"));
        Assert.That(Problem(high), Is.Null);
        var moved = Of(high);
        Assert.That(moved.Key, Is.Not.EqualTo(plain.Key));
        TestContext.Out.WriteLine($"catastrophic from the side: {Share(plain, GroundCondition.Catastrophic):P1}, with the shells in the turret {Share(moved, GroundCondition.Catastrophic):P1}");
        Assert.That(moved.Rows.Select(r => string.Join(" ", r.Counts)), Is.Not.EqualTo(plain.Rows.Select(r => string.Join(" ", r.Counts))));
        Assert.That(Share(moved, GroundCondition.Catastrophic), Is.Not.EqualTo(Share(plain, GroundCondition.Catastrophic)));
    }

    /// <summary>Custom hulls have rules of their own, and those must not make anybody's tables anew.</summary>
    [Test]
    public void TheRulesOfCustomHulls_AreInNoTablesKey()
    {
        var sampler = Sampler();
        var target = GroundSceneBuilder.Build(_data.GroundDesigns["tank"], _data);
        string key = sampler.KeyOf(_data.GroundRounds["round-75mm-ap"], target);
        _data.GroundCombatRules[CoreIds.GroundCombatRules].CustomHull.FrameKgPerM2 = 1;
        Assert.That(sampler.KeyOf(_data.GroundRounds["round-75mm-ap"], target), Is.EqualTo(key));
    }

    [Test]
    public void OnAWorld_AircraftAndVehicles_AreToldWhatTheyCanDo()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        Dictionary<string, string> On(string design, FlightWorld world) => GroundWorlds.Stats(new GroundWorlds.World("x", "X", world), _data.GroundDesigns[design].PartsIn(_data).ToList(), false, rules).ToDictionary(s => s.Name, s => s.Value);
        FlightWorld moon = new(0, GroundWorlds.LowGravityMs2, 0), mars = new(0.02, 3.71, 0.001);

        var jet = On("attack-jet", FlightWorld.Earth);
        Assert.That(jet["Flies there"], Is.EqualTo("yes"));
        Assert.That(jet["Munitions there"], Does.StartWith("100 %"));
        foreach (var world in new[] { moon, mars })
            Assert.That(On("attack-jet", world)["Flies there"], Does.StartWith("NO. "));
        var gunship = On("lift-gunship", moon);
        Assert.That(gunship["Flies there"], Is.EqualTo("yes"));
        Assert.That(gunship["Radius there"], Is.Not.EqualTo(On("lift-gunship", mars)["Radius there"]));
        Assert.That(gunship["Lifts there"].Split(' ')[0], Is.EqualTo($"{GroundFlight.LiftedKg(_data.GroundDesigns["lift-gunship"].PartsIn(_data), FlightWorld.Earth) * 9.81 / 1.62 / 1000:0.0}"), "six times what it lifts on Earth");

        double kg = _data.GroundDesigns["tank"].PartsIn(_data).Sum(c => c.MassKg);
        var (home, low) = (On("tank", FlightWorld.Earth), On("tank", moon));
        Assert.That(home["Weighs there"], Does.StartWith($"{kg * 9.81 / 1000:0.0#} kN"));
        Assert.That(home["Ground pressure there"], Does.StartWith($"{kg * 9.81 / 1000 / 3.8:0} kPa on about 3.8 m²"));
        Assert.That(low["Ground pressure there"], Does.StartWith($"{kg * 1.62 / 1000 / 3.8:0} kPa"));
        Assert.That(low["Power to weight there"], Does.StartWith(home["Power to weight there"].Split(',')[0]));
        Assert.That((home["Engine there"], low["Engine there"]), Is.EqualTo(("runs: it needs no air", "runs: it needs no air")), "as its data say");
        // A jet engine in the same tank.
        Dictionary<string, string> Breathing(FlightWorld world) => GroundWorlds.Stats(new GroundWorlds.World("x", "X", world),
            _data.GroundDesigns["tank"].PartsIn(_data).Select(p => p.Kind == GroundComponentKind.Engine ? _data.GroundComponents["turboshaft-engine"] : p).ToList(), false, rules).ToDictionary(s => s.Name, s => s.Value);
        Assert.That((Breathing(FlightWorld.Earth)["Engine there"], Breathing(moon)["Engine there"][..12], Breathing(moon)["Speed there"][..3]), Is.EqualTo(("runs", "DOES NOT RUN", "0.0")));
    }

    /// <summary>Plates are paid for in the good that they are made of. Hard steel is no good of its own, and iron never stands in.</summary>
    [TestCase("steel", "structural-steel")]
    [TestCase("armour-steel", "armour-steel")]
    [TestCase("hard-steel", "armour-steel")]
    [TestCase("aluminium", "aluminium")]
    [TestCase("carbon-fibre", "carbon-fibre")]
    [TestCase("ceramic", "ceramic")]
    public void PlatesArePaidForInWhatTheyAreMadeOf(string material, string good)
    {
        GroundDesignBlueprint Tank(double mm) => Draft(new GroundCustomHullSpec { Material = material, SidesMm = mm }, PartsOf("tank"));
        var (thin, thick) = (Tank(30), Tank(60));
        double Kg(GroundDesignBlueprint of, string what) => ArmyRaising.CostOf(of, _data).Goods[what];
        double plates = thick.CustomHull!.PlatesKg - thin.CustomHull!.PlatesKg, frame = thick.CustomHull.Hull.MassKg - thin.CustomHull.Hull.MassKg - plates;
        Assert.That(plates, Is.Positive);
        Assert.That(Kg(thick, good) - Kg(thin, good), Is.EqualTo(plates + (good == "structural-steel" ? frame : 0)).Within(1e-6));
        Assert.That(Kg(thick, "iron"), Is.EqualTo(Kg(thin, "iron")).Within(1e-6));
    }

    /// <summary>Whatever weighs something costs something, and the window for raising has the name of every good.</summary>
    [Test]
    public void EveryPartHasAPrice_AndEveryGoodAName()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        var names = ArmyRaising.GoodNames(rules.Raising!, _data);
        foreach (var part in _data.GroundComponents.Values.Where(p => p.Kind != GroundComponentKind.Crew && p.MassKg > 0))
            Assert.That(ArmyRaising.GoodsOf(part, rules.Raising).Values.Sum(), Is.Positive, part.UniqueID);
        Assert.That(rules.Raising!.PlateGoodsPerKg.Keys, Is.EquivalentTo(rules.CustomHull.Materials));
        foreach (var design in _data.GroundDesigns.Values)
            Assert.That(ArmyRaising.CostOf(design, _data).Goods.Keys, Is.SubsetOf(names.Keys), design.UniqueID);
        Assert.That((names["armour-steel"], names["fluid-system"], names["aluminium"]), Is.EqualTo(("Armour Steel", "Fluid System", "Aluminium")));
    }
}
