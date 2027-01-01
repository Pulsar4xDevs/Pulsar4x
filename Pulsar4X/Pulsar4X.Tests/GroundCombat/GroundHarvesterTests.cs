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

/// <summary>The head of a harvester: it is in front of the hull, outside its armour and down on the ground, and is wrecked there without the rest.</summary>
[TestFixture]
public class GroundHarvesterTests
{
    const string Rig = "spice-harvester-rig", Head = GroundHullWrap.HeadBlock;
    readonly ModDataStore _data = new();

    [OneTimeSetUp]
    public void Basemod() => new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);

    GroundDesignBlueprint Stock => _data.GroundDesigns[SpiceHarvesting.HarvesterDesignId];

    /// <summary>Something with a harvester head, arranged by itself.</summary>
    GroundDesignBlueprint Draft(string[] others, Func<GroundCustomHullSpec, GroundCustomHullSpec>? hull = null, Dictionary<string, double>? set = null, int heads = 1)
        => GroundDesigner.Draft(new GroundDesignSpec("Test", "", others.Concat(Enumerable.Repeat(Rig, heads)).ToList(), 1)
        {
            CustomHull = (hull ?? (s => s))(new GroundCustomHullSpec { Material = "steel", FrontMm = 6, SidesMm = 6, RearMm = 6, RoofMm = 6, BellyMm = 8 }),
            Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { [Rig] = set ?? new() },
        }, _data, "test", 1);

    static readonly string[] _inside = { "crewman", "crewman", "combustion-engine", "fuel-tank" };
    static string[] On(params string[] gear) => _inside.Concat(gear).ToArray();

    static List<GroundBlockBlueprint> Blocks(GroundDesignBlueprint design) => design.CustomHull!.Hull.Hull!.Blocks;
    static (double Rear, double Front) Reach(IEnumerable<GroundBlockBlueprint> blocks) => (blocks.Min(b => b.Levels.Min(l => l.RearM)), blocks.Max(b => b.Levels.Max(l => l.FrontM)));

    /// <summary>It can be built, and its head is clear of all its other blocks, in front or behind.</summary>
    void IsSound(GroundDesignBlueprint design, string what, bool behind = false)
    {
        Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, what);
        var head = Blocks(design).Single(b => b.Name == Head);
        Assert.That(head.Open, Is.True, what);
        var (own, hull) = (Reach(new[] { head }), Reach(Blocks(design).Where(b => b != head)));
        Assert.That(behind ? hull.Rear - own.Front : own.Rear - hull.Front, Is.GreaterThanOrEqualTo(GroundHullWrap.HeadGapM - 0.002), what);
    }

    [Test]
    public void TheStockHarvester_IsLarge_OnThreeSetsOfTracksInLine_WithItsHeadInFront()
    {
        IsSound(Stock, "stock");
        var gear = Stock.GearIn(_data).ToList();
        var view = GroundCustomHull.ViewOf(Stock.CustomHull!, Stock.CustomHull!.Asked!, gear);
        double kg = Stock.PartsIn(_data).Sum(p => p.MassKg);
        TestContext.Out.WriteLine($"{view.LengthM:0.0} x {view.WidthM:0.0} x {view.HeightM:0.0} m, {kg / 1000:0.0} t, hull {view.MassKg / 1000:0.0} t, hauls {ClashRunner.HauledKg(gear) / 1000:0.0} t, {GroundGoing.PressureKPa(Stock.PartsIn(_data).ToList()):0} kPa, kit {ArmyRaising.CostOf(Stock, _data).KitKg / 1000:0.0} t");
        foreach (var block in Blocks(Stock))
            TestContext.Out.WriteLine($"{block.Name}: y {block.CentreYM}, " + string.Join("; ", block.Levels.Select(l => $"z {l.ZM} x {l.RearM}..{l.FrontM} half {l.HalfWidthM}")));
        Assert.That(view.LengthM, Is.GreaterThan(15));
        Assert.That(ClashRunner.HauledKg(gear), Is.GreaterThan(kg), "at full pace");
        Assert.That(gear.Sum(p => p.HarvestKgPerDay), Is.EqualTo(1000));
        var tracks = view.Parts.Where(p => p.Set > 0).ToList();
        Assert.That(tracks.Select(t => t.Set).Distinct().Count(), Is.EqualTo(3));
        Assert.That(tracks.Select(t => Math.Abs(t.Place.YM)).Distinct().Count(), Is.EqualTo(1), "in line");
        Assert.That(Blocks(Stock).Any(b => b.Name.StartsWith("track frame")), Is.False, "beside the hull");
    }

    [Test]
    public void TheHead_IsClearOfAnyHull_AndReachesTheGround()
    {
        foreach (var (what, parts, ground) in new[]
        {
            ("axles", On("truck-axle", "truck-axle"), GroundDesignPreview.OverGroundM), ("tracks beside it", On("tank-track"), GroundDesignPreview.OverGroundM), ("tracks under it", On("tank-track", "tank-track"), 0),
            ("legs", On("walker-legs"), _data.GroundComponents["walker-legs"].LegM), ("a gun", On("tank-track", "tank-gun-75mm", "shell-rack-75mm"), GroundDesignPreview.OverGroundM),
        })
            foreach (var (front, slope) in new[] { (6, 0), (6, 65), (200, 50) })
                foreach (var set in new[] { new Dictionary<string, double>(), new() { ["WidthPercent"] = 50, ["DrumPercent"] = 70 }, new() { ["WidthPercent"] = 150, ["DrumPercent"] = 150 } })
                {
                    var design = Draft(parts, s => s with { FrontMm = front, FrontSlopeDeg = slope }, set);
                    string which = $"{what}, {front} mm at {slope}, {string.Join(" ", set)}";
                    // Legs and engines have limits of their own, which are not meant here.
                    var head = Blocks(design).Single(b => b.Name == Head);
                    var others = Blocks(design).Where(b => b != head).ToList();
                    Assert.That(GroundCustomHull.Problem(design.CustomHull!, design.GearIn(_data)), Is.Null, which);
                    Assert.That(Reach(new[] { head }).Rear - Reach(others).Front, Is.EqualTo(GroundHullWrap.HeadGapM).Within(0.002), which);
                    Assert.That(others.Min(b => b.Levels[0].ZM) - head.Levels[0].ZM, Is.EqualTo(ground).Within(0.003), which);
                    Assert.DoesNotThrow(() => GroundSceneBuilder.Build(design, _data), which);
                }
    }

    /// <summary>The hull is what it would be without the head, and the armour is no thicker on it.</summary>
    [Test]
    public void TheHull_IsNotWrappedRoundTheHead()
    {
        var (narrow, wide) = (Draft(On("tank-track"), set: new() { ["WidthPercent"] = 50 }), Draft(On("tank-track"), set: new() { ["WidthPercent"] = 150, ["DrumPercent"] = 150 }));
        Assert.That(wide.CustomHull!.Hull.MassKg, Is.EqualTo(narrow.CustomHull!.Hull.MassKg));
        Assert.That(wide.CustomHull.SurfaceM2, Is.EqualTo(narrow.CustomHull.SurfaceM2).Within(1e-6));
        var plates = GroundSceneBuilder.Build(Draft(On("tank-track"), s => s with { FrontMm = 100, SidesMm = 80, RearMm = 60, RoofMm = 40, BellyMm = 30 }), _data).Scene.Geometry3D!.Plates;
        Assert.That(plates.Where(p => p.FromXM != null).Select(p => p.ThicknessM), Is.All.EqualTo(GroundHullWrap.HeadSheetMm / 1000));
        Assert.That(plates.Where(p => p.FromXM == null).Min(p => p.ThicknessM), Is.EqualTo(0.03).Within(1e-9));
    }

    [Test]
    public void AHeadThatIsMoved_GoesInFrontOrBehind_AndNeverIntoTheHull()
    {
        GroundDesignBlueprint At(double x, double y, double z) => Draft(On("tank-track"), s => s with { Places = new[] { new GroundPartPlace(Rig, 1, x, y, z) } });
        GroundPartPlace Place(GroundDesignBlueprint design) => design.CustomHull!.Spec.Places.Single(p => p.Component == Rig);
        // Places count from the floor and the middle of what is arranged, so the middle of the hull is not at 0.
        var plain = Draft(On("tank-track"));
        var (rear, front) = Reach(Blocks(plain).Where(b => b.Name != Head));
        double middle = (rear + front) / 2 + plain.CustomHull!.MiddleM[0];
        IsSound(At(middle + 0.2, 0, 1), "pushed out in front");
        IsSound(At(middle - 0.2, 0.4, 1), "pushed out behind", behind: true);
        IsSound(At(middle + 9, -0.5, 1.2), "further out");
        Assert.That(Place(At(9, -0.5, 1.2)) with { Number = 1 }, Is.EqualTo(new GroundPartPlace(Rig, 1, 9, -0.5, 1.2)));
    }

    [Test]
    public void OnlyAVehicleOnTheGround_HasOne_AndOnlyOne()
    {
        Assert.That(GroundDesigner.Problem(Draft(On("marine-propeller")), 1, _data), Does.Contain("digs in the ground"));
        Assert.That(GroundDesigner.Problem(Draft(new[] { "crewman", "jet-engine", "jet-exhaust", "aircraft-wing", "aircraft-wing" }), 1, _data), Is.Not.Null);
        Assert.That(GroundDesigner.Problem(Draft(On("tank-track"), heads: 2), 1, _data), Does.Contain("at most 1"));
        Assert.That(GroundDesigner.Problem(Draft(Array.Empty<string>()), 1, _data), Is.Not.Null, "a head alone");
    }

    [Test]
    public void AWiderHead_AndALargerDrum_HarvestMore_AndWeighMore()
    {
        GroundComponentBlueprint With(double width, double drum) => Draft(On("tank-track"), set: new() { ["WidthPercent"] = width, ["DrumPercent"] = drum }).GearIn(_data).Single(p => p.UniqueID == Rig);
        var usual = With(100, 100);
        Assert.That((usual.HarvestKgPerDay, usual.MassKg), Is.EqualTo((1000, _data.GroundComponents[Rig].MassKg)));
        Assert.That(With(150, 100).HarvestKgPerDay, Is.EqualTo(1500));
        Assert.That(With(100, 150).HarvestKgPerDay, Is.EqualTo(1500));
        Assert.That(With(50, 70).HarvestKgPerDay, Is.EqualTo(350));
        Assert.That(With(150, 100).SizeM[1], Is.EqualTo(1.5 * usual.SizeM[1]).Within(0.01));
        foreach (var more in new[] { With(150, 100), With(100, 150) })
            Assert.That((more.MassKg > usual.MassKg, more.HitPoints > usual.HitPoints), Is.EqualTo((true, true)));
    }

    [Test]
    public void AWreckedHead_IsNoLossOfTheVehicle_AndMechanicsPutItRight()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        var target = GroundSceneBuilder.Build(Stock, _data);
        Assert.That(target.Roles[Rig + ".1"], Is.EqualTo(GroundPartRole.Harvester));
        GroundCondition Of(float health) => GroundConditions.Classify(target, new[] { new ComponentDamage(Rig + ".1", 1, health, false) }, rules);
        Assert.That(Of(0.9f), Is.EqualTo(GroundCondition.NoEffect));
        Assert.That(Of(0.5f), Is.EqualTo(GroundCondition.HarvesterOut));
        Assert.That(GroundCondition.HarvesterOut & ~GroundConditions.Repairable, Is.EqualTo(GroundCondition.NoEffect));
        Assert.That(ClashLog.Words(GroundCondition.HarvesterOut, false), Does.Contain("harvester"));
        Assert.That((int)GroundCondition.HarvesterOut * 2, Is.EqualTo(GroundConditions.Combinations));
    }

    /// <summary>Armour that stops a round everywhere on the hull does nothing for the head, which is hit from the front and the sides, and from behind hardly.</summary>
    [Test]
    public void InAnyArmour_TheHeadIsWrecked_ByWhatTheHullStops()
    {
        const string engine = DamageEngineRegistry.DamageSim3DEngineId;
        var registry = new DamageEngineRegistry();
        DamageEnginePluginLoader.Shared.RegisterInto(registry);
        if (!(registry.TryGet(engine, out var factory) && factory.Info.Has(DamageCaps.GroundTargets)))
            Assert.Ignore("The DamageSim3D package here has no GroundTargets.");
        var sampler = new DuelTableSampler(_data, registry, engine, DamageEngineContext.Default with { ThreadCount = DuelTableSampler.MostThreads });
        var armoured = Draft(On("tank-track"), s => s with { FrontMm = 300, SidesMm = 300, RearMm = 300, RoofMm = 300, BellyMm = 300 });
        var table = sampler.Build(_data.GroundRounds["round-30mm-ap"], GroundSceneBuilder.Build(armoured, _data));
        Assert.That(table.Note, Is.Null);
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        double Share(GroundAspect aspect, GroundCondition what) => table.Row(aspect, GroundExposure.Open, 1, rules).ShareWithAny(what);
        const GroundCondition rest = GroundCondition.MobilityOut | GroundCondition.CrewHurt | GroundCondition.Out | GroundCondition.TankOut;
        foreach (var aspect in new[] { GroundAspect.Front, GroundAspect.Side, GroundAspect.Rear, GroundAspect.Roof })
            TestContext.Out.WriteLine($"{aspect}: head {Share(aspect, GroundCondition.HarvesterOut):0.00}, the rest {Share(aspect, rest):0.00}");
        Assert.That(Share(GroundAspect.Front, GroundCondition.HarvesterOut), Is.GreaterThan(0.3));
        Assert.That(Share(GroundAspect.Side, GroundCondition.HarvesterOut), Is.GreaterThan(0.1));
        Assert.That(Share(GroundAspect.Front, rest) + Share(GroundAspect.Rear, rest), Is.LessThan(0.05), "the hull keeps it out");
    }

    /// <summary>The flat plan of the Simple engine has its armour round the hull, and none beside the head.</summary>
    [Test]
    public void TheFlatPlan_HasNoArmourBesideTheHead()
    {
        var blocks = GroundSceneBuilder.Build(Stock, _data).Scene.Slices.Single().Blocks;
        var head = blocks.Single(b => b.SlotId == Rig + ".1").BoundsM;
        var armour = blocks.Where(b => b.SlotId.StartsWith(ShipSceneBuilder.ArmorPrefix)).ToList();
        Assert.That(armour, Has.Count.EqualTo(4));
        Assert.That(armour.Max(b => b.BoundsM.MaxX), Is.LessThan(head.X));
    }
}
