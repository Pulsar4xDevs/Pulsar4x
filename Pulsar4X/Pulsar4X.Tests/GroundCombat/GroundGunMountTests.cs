using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The gun mounts of vehicles: who and what is on them, the hull round them, and what they weigh.</summary>
[TestFixture]
public class GroundGunMountTests
{
    ModDataStore _data = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
    }

    GroundCustomHullRulesBlueprint Rules => _data.GroundCombatRules[CoreIds.GroundCombatRules].CustomHull;
    List<string> PartsOf(string design) => _data.GroundDesigns[design].Components.ToList();
    GroundDesignBlueprint Draft(GroundCustomHullSpec hull, IEnumerable<string> parts) => GroundDesigner.Draft(new GroundDesignSpec("Test", "", parts.ToList(), 1) { CustomHull = hull }, _data, "test", 1);
    static GroundCustomHullSpec Arc(double degrees, params GroundMountCrew[] crew) => new() { Mounts = new[] { new GroundGunMount { ArcDeg = degrees, Crew = crew.Length == 0 ? null : crew } } };
    GroundMountView Mount(GroundDesignBlueprint design) => GroundCustomHull.MountOf(design.CustomHull!, design.PartsIn(_data), Rules)!;
    static List<GroundBlockBlueprint> Blocks(GroundDesignBlueprint design) => design.CustomHull!.Hull.Hull!.Blocks;
    static IEnumerable<string> Names(GroundDesignBlueprint design) => Blocks(design).Select(b => b.Name);
    static string Shape(GroundBlockBlueprint block) => JsonConvert.SerializeObject(block);

    /// <summary>The hull with some of its parts moved, and all others held where they are.</summary>
    static GroundCustomHullSpec Moved(GroundDesignBlueprint design, Func<GroundPartPlace, bool> which, double x = 0, double y = 0, double z = 0) => design.CustomHull!.Spec with
    {
        Places = design.CustomHull.Spec.Places.Select(p => which(p) ? p with { XM = p.XM + x, YM = p.YM + y, ZM = p.ZM + z } : p).ToList(),
    };

    Func<GroundPartPlace, bool> OnMount(GroundDesignBlueprint design) => Mount(design).SlotIds.ToHashSet() is var on ? p => on.Contains($"{p.Component}.{p.Number}") : null!;

    Dictionary<string, string> Jobs(GroundCustomHullSpec hull, List<string> components)
    {
        var design = Draft(hull, components);
        var parts = design.PartsIn(_data).ToList();
        return GroundCrewWork.WithJobs(GroundCustomHull.ViewOf(design.CustomHull!, hull, parts) with { Mount = Mount(design) }, parts, _data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!.Crew)
            .Parts.Where(p => p.Job != "").ToDictionary(p => p.SlotId, p => p.Job);
    }

    [Test]
    public void AWideArcIsATurret_AndANarrowOneIsBuiltIntoTheHull()
    {
        var tank = PartsOf("tank");
        foreach (var (arc, casemate) in new[] { (360.0, false), (90, false), (31, false), (30, true), (10, true) })
        {
            var design = Draft(Arc(arc), tank);
            Assert.That((Mount(design).ArcDeg, Mount(design).Casemate), Is.EqualTo((arc, casemate)));
            Assert.That(Names(design), casemate ? Has.None.EqualTo("turret") : Is.EqualTo(new[] { "hull", "turret" }), $"{arc}");
            Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, $"{arc}");
        }
        // From a turret with a limited arc to one that turns all round only the ring changes.
        Assert.That(Blocks(Draft(Arc(60), tank)).Select(Shape), Is.EqualTo(Blocks(Draft(Arc(360), tank)).Select(Shape)));
        Assert.That(Mount(Draft(Arc(1), tank)).ArcDeg, Is.EqualTo(10));
        Assert.That(Mount(Draft(Arc(900), tank)).ArcDeg, Is.EqualTo(360));
    }

    [Test]
    public void AWiderArcWeighsAndCostsMore_AndTheMoreTheLargerTheGun()
    {
        var tank = PartsOf("tank");
        double gunsKg = tank.Select(c => _data.GroundComponents[c]).Where(c => c.Kind == GroundComponentKind.Gun).Sum(c => c.MassKg);
        var (limited, full) = (Draft(Arc(90), tank), Draft(Arc(360), tank));
        Assert.That(full.CustomHull!.MountKg, Is.EqualTo(0.45 * gunsKg).Within(1e-6));
        Assert.That(limited.CustomHull!.MountKg, Is.EqualTo((0.1 + 0.35 / 4) * gunsKg).Within(1e-6));
        Assert.That(full.CustomHull.Hull.MassKg - limited.CustomHull.Hull.MassKg, Is.EqualTo(0.35 * 0.75 * gunsKg).Within(1));
        Assert.That(ArmyRaising.CostOf(full, _data).Goods["structural-steel"], Is.GreaterThan(ArmyRaising.CostOf(limited, _data).Goods["structural-steel"]));
        Assert.That(Draft(Arc(360), PartsOf("troop-carrier")).CustomHull!.MountKg, Is.LessThan(full.CustomHull.MountKg / 3), "a small gun");
    }

    /// <summary>The report: a gun a hand lower, and all of the hull became one high block.</summary>
    [Test]
    public void AGunThatIsMovedALittle_DoesNotChangeTheShapeOfTheHull([Values("troop-carrier", "tank", "anti-air-vehicle", "amphibious-carrier")] string vehicle)
    {
        var parts = PartsOf(vehicle);
        var start = Draft(Arc(360), parts);
        var guns = parts.Where(c => _data.GroundComponents[c].Kind == GroundComponentKind.Gun).ToHashSet();
        // Over the floor from which the places are counted.
        static double Deck(GroundDesignBlueprint of) => Blocks(of)[0].Levels[^1].ZM + of.CustomHull!.MiddleM[2];
        double Inside(GroundDesignBlueprint of) => of.CustomHull!.InsideM3;
        foreach (var (name, which) in new (string, Func<GroundPartPlace, bool>)[] { ("gun", p => guns.Contains(p.Component)), ("mount", OnMount(start)) })
            foreach (var (axis, x, y, z) in new[] { ("up", 0.0, 0.0, 1.0), ("along", 1, 0, 0), ("across", 0, 1, 0) })
            {
                double before = double.NaN, most = 0, at = 0;
                // Lower than that the crew would go through the floor.
                for (int n = -20; n <= 30; n++)
                {
                    var moved = Draft(Moved(start, which, x * n * 0.02, y * n * 0.02, z * n * 0.02), parts);
                    Assert.That(Names(moved).Count(b => b == "turret"), Is.EqualTo(1), $"{name} {axis} {n}");
                    Assert.That(Deck(moved), Is.EqualTo(Deck(start)).Within(0.002), $"{name} {axis} {n}: the deck stays");
                    if (Math.Abs(Inside(moved) - before) is var jump && jump > most)
                        (most, at) = (jump, n * 0.02);
                    before = Inside(moved);
                }
                TestContext.Out.WriteLine(FormattableString.Invariant($"{vehicle}, {name} {axis}: at most {most:0.00} m3 of {Inside(start):0.0} for 2 cm, at {at:0.00} m; {string.Join(", ", Names(start))}"));
                Assert.That(most, Is.LessThan(0.03 * Inside(start)), $"{name} {axis}");
            }
    }

    [Test]
    public void TheHullStaysAsItIs_WhenTheMountMovesOverIt()
    {
        var tank = PartsOf("tank");
        var start = Draft(Arc(360), tank);
        // Out of the hull first, where nothing of it is under the deck.
        var high = Draft(Moved(start, OnMount(start), z: 1), tank);
        var further = Draft(Moved(high, OnMount(high), x: 0.3, y: 0.1, z: 0.2), tank);
        double Long(GroundDesignBlueprint of) => Blocks(of)[0].Levels.Max(l => l.FrontM) - Blocks(of)[0].Levels.Min(l => l.RearM);
        Assert.That(Long(further), Is.EqualTo(Long(high)).Within(0.001));
        Assert.That(Blocks(further)[0].Levels[0].HalfWidthM, Is.EqualTo(Blocks(high)[0].Levels[0].HalfWidthM));
    }

    [Test]
    public void WhoLooksOutOverTheDeck_HasAHood_AndIsNotInTheTurret()
    {
        var tank = PartsOf("tank");
        var start = Draft(Arc(360), tank);
        bool IsDriver(GroundPartPlace p) => p.Component == "crewman" && p.Number == 1;
        var driver = start.CustomHull!.Spec.Places.Single(IsDriver);
        var ahead = Draft(Moved(start, IsDriver, x: 1.5, z: 0.5), tank);
        Assert.That(Names(ahead), Is.EqualTo(new[] { "hull", "hood", "turret" }));
        Assert.That(Blocks(ahead).Single(b => b.Name == "turret").Levels[^1].HalfWidthM, Is.EqualTo(Blocks(start).Single(b => b.Name == "turret").Levels[^1].HalfWidthM));
        // In the way of the turret: both on a low storey, and the turret is still there.
        var close = Draft(Moved(start, IsDriver, z: 0.5), tank);
        Assert.That(Names(close).Last(), Is.EqualTo("turret"));
        Assert.That(GroundDesigner.Problem(close, 1, _data), Is.Null.Or.Contains("same place"));
        Assert.That(driver.ZM, Is.LessThan(1));
    }

    [Test]
    public void ThePlayerChoosesWhoIsAtTheGun_AndTheJobsFollow()
    {
        var tank = PartsOf("tank");
        GroundMountCrew Crewman(int n) => new("crewman", n);
        Assert.That(Mount(Draft(Arc(360), tank)).SlotIds, Is.SupersetOf(new[] { "crewman.2", "crewman.3", "crewman.4", "tank-gun-75mm.1" }).And.No.Member("crewman.1"));
        Assert.That(Jobs(Arc(360), tank)["crewman.1"], Is.EqualTo("Driver"));
        var chosen = Arc(360, Crewman(1), Crewman(2), Crewman(4));
        var jobs = Jobs(chosen, tank);
        Assert.That((jobs["crewman.3"], jobs["crewman.1"], jobs["crewman.2"], jobs["crewman.4"]), Is.EqualTo(("Driver", "Gunner", "Loader", "Commander")));
        var places = Draft(chosen, tank).CustomHull!.Spec.Places.Where(p => p.Component == "crewman").ToDictionary(p => p.Number, p => p.ZM);
        Assert.That(places[3], Is.LessThan(places[1] - 0.4), "the driver sits in the hull");
        // Nobody at it, and somebody who is not in the design.
        var unmanned = Draft(new() { Mounts = new[] { new GroundGunMount { Crew = new[] { Crewman(9) } } } }, tank);
        Assert.That(Mount(unmanned).SlotIds.Any(s => s.StartsWith("crewman")), Is.False);
        Assert.That(GroundDesigner.Problem(unmanned, 1, _data), Is.Null);
    }

    [Test]
    public void ADesignFromBeforeThereWereMounts_HasTheOneOfItsStyle()
    {
        var tank = PartsOf("tank");
        // As in a save: no word of a mount.
        var old = JsonConvert.DeserializeObject<GroundCustomHullSpec>("{\"Style\":1,\"FrontMm\":60.0,\"Places\":[]}")!;
        Assert.That((old.Mounts, Mount(Draft(old, tank)).ArcDeg, Mount(Draft(old with { Style = GroundHullStyle.Turreted }, tank)).ArcDeg), Is.EqualTo(((IReadOnlyList<GroundGunMount>?)null, 30.0, 360.0)));
        Assert.That(GroundCustomHullSpec.Same(old, old with { Mounts = new[] { new GroundGunMount() } }), Is.False);
        Assert.That(GroundCustomHullSpec.Same(Arc(90, new GroundMountCrew("crewman", 2)), JsonConvert.DeserializeObject<GroundCustomHullSpec>(JsonConvert.SerializeObject(Arc(90, new GroundMountCrew("crewman", 2))))), Is.True);
        // A gun put on what had none brings a mount, and one that is taken out takes it with it.
        var truck = PartsOf("supply-truck");
        Assert.That(GroundCustomHull.MountOf(Draft(new(), truck).CustomHull!, Draft(new(), truck).PartsIn(_data), Rules), Is.Null);
        Assert.That(Mount(Draft(new(), truck.Append("tank-gun-75mm"))).ArcDeg, Is.EqualTo(360));
        foreach (var design in _data.GroundDesigns.Values.Where(d => d.CustomHull != null))
        {
            var parts = design.GearIn(_data).ToList();
            bool land = parts.All(p => p.Lift == GroundLiftKind.None) && !GroundFloating.HasDeck(parts) && parts.Any(p => p.Kind == GroundComponentKind.Gun);
            Assert.That(GroundCustomHull.MountOf(design.CustomHull!, parts, Rules)?.ArcDeg, Is.EqualTo(land ? 360 : (double?)null), design.UniqueID);
            Assert.That(design.CustomHull!.MountKg > 0, Is.EqualTo(land), design.UniqueID);
        }
    }
}
