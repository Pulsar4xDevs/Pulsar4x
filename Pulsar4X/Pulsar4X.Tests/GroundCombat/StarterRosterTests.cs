using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The units, groups and formations of the game data: a handful, all sound, with nothing that names what is not there.</summary>
[TestFixture]
public class StarterRosterTests
{
    ModDataStore _data = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
    }

    [Test]
    public void TheRoster_IsAHandful_ThatCoversEveryRole()
    {
        Assert.That(_data.GroundDesigns.Keys, Is.EquivalentTo(new[] { "rifle-soldier", "supply-truck", "fuel-truck", "troop-carrier", "tank", "self-propelled-howitzer", "anti-air-vehicle", "fighter-jet", "attack-jet",
            "patrol-boat", "gunboat", "landing-ship", "hovercraft", "amphibious-carrier", "light-exoskeleton", "sealed-power-armour" }));
        Assert.That(_data.GroundDesigns.Values.Select(d => d.Name), Is.All.StartsWith("Basic "));
        List<GroundComponentBlueprint> Of(string id) => _data.GroundDesigns[id].PartsIn(_data).ToList();
        Assert.That(Of("supply-truck").Sum(ClashRunner.SuppliesOf), Is.GreaterThan(0));
        Assert.That(GroundPropulsion.FuelOf(Of("fuel-truck"), 0).ForOthersKg, Is.EqualTo(2000));
        Assert.That(Of("troop-carrier").Sum(p => p.Seats), Is.EqualTo(10), "a rifle section");
        Assert.That(Of("self-propelled-howitzer").Any(p => p.Indirect), Is.True);
        Assert.That(Of("anti-air-vehicle").Any(p => p.AirRangeM > 0), Is.True);
        Assert.That((GroundFlight.RoleOf(Of("fighter-jet")), GroundFlight.RoleOf(Of("attack-jet"))), Is.EqualTo((GroundAirRole.Fighter, GroundAirRole.Strike)));
        Assert.That(Of("fighter-jet").Any(p => p.Observer), Is.True, "it scouts too");
    }

    /// <summary>What the units weighed when they had a chassis from the data: near that, their fights, marches and prices are about the same.</summary>
    static readonly Dictionary<string, double> WeighedKg = new()
    {
        ["supply-truck"] = 6970, ["troop-carrier"] = 13000, ["tank"] = 32940, ["self-propelled-howitzer"] = 22390, ["anti-air-vehicle"] = 6650, ["fighter-jet"] = 5785, ["attack-jet"] = 6945,
        // Never had one: what they weighed when they were made.
        ["patrol-boat"] = 8180, ["gunboat"] = 35810, ["landing-ship"] = 24530, ["hovercraft"] = 9120, ["amphibious-carrier"] = 8950, ["fuel-truck"] = 5670,
    };

    [Test]
    public void EveryDesign_CanBeRaised_WithItsHullWrapped_AndNothingInTheWayOfAnything() => Assert.Multiple(() =>
    {
        foreach (var design in _data.GroundDesigns.Values)
        {
            Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null, design.Name);
            if (design.Species != "")
            {
                Assert.That(design.CustomHull, Is.Null);
                continue;
            }
            var hull = design.CustomHull!;
            var parts = design.PartsIn(_data).ToList();
            Assert.That(hull.Asked!.Places, Is.Empty, "a copy arranges itself anew when it is changed");
            var view = GroundCustomHull.ViewOf(hull, hull.Asked, parts);
            Assert.That(view.Parts.Any(p => p.Overlaps), Is.False, design.Name);
            double kg = parts.Sum(p => p.MassKg);
            var clash = _data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
            TestContext.Out.WriteLine(FormattableString.Invariant($"{design.Name}: {kg:0} kg (was {WeighedKg[design.UniqueID]:0}), hull {view.MassKg:0} kg, {view.LengthM:0.0} x {view.WidthM:0.0} x {view.HeightM:0.0} m, hauls {parts.Sum(p => p.HaulsKg):0} kg"));
            Assert.That(kg, Is.EqualTo(WeighedKg[design.UniqueID]).Within(15).Percent, design.Name);
            if (GroundFlight.IsAircraft(design, _data))
                Assert.That(GroundFlight.Rate(design, _data, FlightWorld.Earth).Load, Is.EqualTo(1), design.Name);
            else if (!GroundFloating.IsBoat(parts))
                Assert.That(ClashRunner.SpeedOf(parts, false, clash), Is.EqualTo(ClashRunner.FullSpeedOf(parts, clash)), $"{design.Name} is not too heavy for its engine");
        }
    });

    [Test]
    public void NothingNamesWhatIsNotThere()
    {
        Assert.That(_data.GroundComponents.Values.Where(c => c.Kind == GroundComponentKind.Hull), Is.Empty);
        foreach (var design in _data.GroundDesigns.Values)
            Assert.That(design.Components.Distinct(), Is.SubsetOf(_data.GroundComponents.Keys), design.Name);
        foreach (var group in _data.GroundGroups.Values)
            Assert.That(group.Members.Keys, Is.SubsetOf(_data.GroundDesigns.Keys).And.Not.Empty, group.Name);
        foreach (var formation in _data.GroundFormations.Values)
        {
            Assert.That(formation.Groups.Keys, Is.SubsetOf(_data.GroundGroups.Keys), formation.Name);
            Assert.That(formation.Formations.Keys, Is.SubsetOf(_data.GroundFormations.Keys), formation.Name);
        }
        Assert.That(_data.GroundGroups.Values.SelectMany(g => g.Members.Keys).Distinct(), Is.EquivalentTo(_data.GroundDesigns.Keys), "each is in a group");
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        Assert.That(new[] { rules.Assault!.MilitiaGroup, rules.Boarding!.MilitiaGroup }.Distinct(), Is.SubsetOf(_data.GroundGroups.Keys));
    }

    /// <summary>A later mod that gives a part another size gets a hull that fits it.</summary>
    [Test]
    public void AfterAChangeOfAPart_TheStockHullsAreWrappedAnew()
    {
        double before = _data.GroundDesigns["tank"].CustomHull!.Hull.MassKg;
        _data.GroundComponents["tank-engine"].SizeM = new[] { 2.5, 1.1, 0.9 };
        GroundCustomHull.MakeStock(_data);
        Assert.That(_data.GroundDesigns["tank"].CustomHull!.Hull.MassKg, Is.GreaterThan(before));
        Assert.That(GroundDesigner.Problem(_data.GroundDesigns["tank"], 1, _data), Is.Null);
    }

    /// <summary>An old design with a chassis, from a saved game: on the table its parts get a hull of their own.</summary>
    [Test]
    public void AChassisOfAnOldGame_IsLeftOutOfANewDesign_AndStillFights()
    {
        _data.GroundComponents["old-hull"] = new GroundComponentBlueprint
        {
            UniqueID = "old-hull", Name = "Old hull", Kind = GroundComponentKind.Hull, MassKg = 1000,
            Hull = new GroundHullBlueprint
            {
                Blocks = { new() { Name = "hull", Levels = { new() { ZM = -1, RearM = -3, FrontM = 3, HalfWidthM = 1.5 }, new() { ZM = 1, RearM = -3, FrontM = 3, HalfWidthM = 1.5 } } } },
                Layers = { new() { Zones = Enum.GetValues<Pulsar4X.Damage.Abstractions.HullZone>().ToList(), Material = "steel", ThicknessMm = 10 } },
                Bays = { new() { Id = "all", Accepts = Enum.GetValues<GroundComponentKind>().ToList(), CentreM = new[] { 0.0, 0, 0 }, SizeM = new[] { 5.8, 2.8, 1.8 } } },
            },
        };
        var parts = new List<string> { "old-hull", "crewman", "truck-engine", "truck-axle", "truck-axle", "ammunition-crate", "small-fuel-tank" };
        _data.GroundDesigns["old"] = new GroundDesignBlueprint { UniqueID = "old", Name = "Old", Components = parts, CustomHull = null };
        GroundCustomHull.MakeStock(_data);
        Assert.That(_data.GroundDesigns["old"].CustomHull, Is.Null, "it stays as it was");
        Assert.That(GroundSceneBuilder.Build(_data.GroundDesigns["old"], _data).Scene.Geometry3D!.Modules.Count, Is.EqualTo(6));

        var made = GroundDesigner.Draft(new GroundDesignSpec("New", "", parts, 0), _data, "new", 1);
        Assert.That(made.Components, Does.Not.Contain("old-hull"));
        Assert.That(made.CustomHull, Is.Not.Null);
        Assert.That(GroundDesigner.Problem(made, 0, _data), Is.Null);
    }
}
