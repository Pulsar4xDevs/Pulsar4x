using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Shapes;

/// <summary>
/// Material physics profiles and parametric component shapes for the damage engine: every basemod component template
/// loads with known resources and a 0..1 destruction fraction, every resource it costs has a PartMat profile, zone
/// masses add up exactly to the ResourceCost, and composite blends are sane and keyed independently of input order.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class ComponentShapeTests
{
    static readonly string[] HandShaped =
        { "conventional-engine", "fuel-tank", "solarArray", "passive-sensor", "laser-weapon", "crew-quarters" };

    ModDataStore _store = null!;
    FactionDataStore _data = null!;
    FactionTechDB _techs = null!;
    Dictionary<string, (Dictionary<string, long> Cost, float DestructionPercent)> _designs = null!;

    [OneTimeSetUp]
    public void LoadBasemod()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        var faction = FactionFactory.CreateBasicFaction(game, "Shapes", "SH", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        _techs = factionTechDB;
        foreach (var id in _store.ProcessedMaterials.Keys)
            _data.Unlock(id);

        _designs = new();
        foreach (var template in _store.ComponentTemplates.Values)
        {
            _data.Unlock(template.UniqueID);
            var designer = DesignerInputs.Build(_data, _techs, _data.ComponentTemplates[template.UniqueID], Array.Empty<DesignerInput>());
            _designs[template.UniqueID] = (new Dictionary<string, long>(designer.ResourceCostValues), designer.DestructionPercentValue);
        }
    }

    bool IsResource(string id) => _store.Minerals.ContainsKey(id) || _store.ProcessedMaterials.ContainsKey(id);

    [Test]
    public void AllTemplatesLoadWithKnownResources()
    {
        Assert.That(_store.ComponentTemplates.Count, Is.GreaterThanOrEqualTo(65));
        foreach (var template in _store.ComponentTemplates.Values)
        {
            foreach (var id in template.ResourceCost.Keys)
                Assert.That(IsResource(id), $"{template.UniqueID} costs unknown resource '{id}'");
            foreach (var id in _designs[template.UniqueID].Cost.Keys)
                Assert.That(IsResource(id), $"{template.UniqueID} design costs unknown resource '{id}'");
        }
    }

    [Test]
    public void DestructionPercentIsAFraction()
    {
        foreach (var template in _store.ComponentTemplates.Values)
        {
            float evaluated = _designs[template.UniqueID].DestructionPercent;
            Assert.That(evaluated, Is.InRange(0f, 1f), $"{template.UniqueID} HTK '{template.Formulas["HTK"]}'");
            if (double.TryParse(template.Formulas["HTK"], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double constant))
                Assert.That(constant, Is.InRange(0, 1), template.UniqueID);
        }
    }

    [Test]
    public void EveryTemplateResourceHasAPhysicsProfile()
    {
        var table = new MaterialTable(_store);
        foreach (var template in _store.ComponentTemplates.Values)
        {
            foreach (var id in template.ResourceCost.Keys)
            {
                Assert.That(MaterialTable.PartMatIdOf(_store, id), Is.Not.Null, $"{template.UniqueID}: '{id}' has no PartMat");
                var profile = table.ProfileOf(id);
                Assert.That(profile.Density, Is.GreaterThan(0), id);
                Assert.That(profile.SpecificHeat, Is.GreaterThan(0), id);
                Assert.That(profile.ThermalConductivity, Is.GreaterThan(0), id);
                Assert.That(profile.MeltingPoint, Is.GreaterThan(0), id);
                Assert.That(profile.YieldStrength, Is.GreaterThan(0), $"{id} is structural, it needs a yield strength");
            }
        }
    }

    [Test]
    public void PartMatProfilesHaveThePhysicsFields()
    {
        string[] expected =
        {
            "steel", "aluminum", "titanium", "copper", "tungsten", "hdpe", "ceramic", "rock",
            "water", "lh2", "lox", "methane", "kerosene", "air",
        };
        foreach (var id in expected)
            Assert.That(_store.ParticleMaterials.ContainsKey(id), id);
        var partMatIds = new HashSet<uint>();
        foreach (var (id, partMat) in _store.ParticleMaterials)
        {
            Assert.That(partMatIds.Add(partMat.PartMatID), $"{id} repeats PartMatID {partMat.PartMatID}");
            Assert.That(partMat.Density, Is.GreaterThan(0), id);
            Assert.That(partMat.ThermalCapacity, Is.GreaterThan(0), id);
            Assert.That(partMat.ThermalConductivity, Is.GreaterThan(0), id);
            Assert.That(partMat.MeltingPoint, Is.GreaterThan(0), id);
            Assert.That(partMat.YieldStrength, Is.GreaterThanOrEqualTo(0), id);
        }
        foreach (var fluid in new[] { "water", "lh2", "lox", "methane", "kerosene", "air" })
            Assert.That(_store.ParticleMaterials[fluid].YieldStrength, Is.EqualTo(0), fluid);
    }

    [Test]
    public void HandWrittenShapesLoadAndAreValid()
    {
        foreach (var id in HandShaped)
        {
            var shape = _store.ComponentTemplates[id].Shape;
            Assert.That(shape, Is.Not.Null, id);
            Assert.That(ComponentShapes.Validate(shape!), Is.Empty, id);
        }
        var engine = _store.ComponentTemplates["conventional-engine"].Shape!;
        Assert.That(engine.Placement.Exposure, Is.EqualTo(ShapeExposure.External));
        Assert.That(engine.Placement.Faces, Is.EqualTo(ShapeFaces.Aft));
        Assert.That(engine.Zones[0].Op, Is.EqualTo(ZoneOp.Bell));
        Assert.That(_store.ComponentTemplates["solarArray"].Shape!.Placement.Faces, Is.EqualTo(ShapeFaces.Port | ShapeFaces.Starboard));
        Assert.That(_store.ComponentTemplates["fuel-tank"].Shape!.Zones[1].Contents, Is.EqualTo("fuel"));
    }

    [Test]
    public void ZoneMassesMatchResourceCostForEveryTemplate()
    {
        foreach (var template in _store.ComponentTemplates.Values)
        {
            var cost = _designs[template.UniqueID].Cost;
            var shape = ComponentShapes.For(template, cost);
            Assert.That(ComponentShapes.Validate(shape), Is.Empty, template.UniqueID);
            var result = ZoneMassNormalizer.Normalize(shape, cost);
            AssertConserved(template.UniqueID, cost, result);
            if (template.Shape != null)
                Assert.That(result.Unclaimed, Is.Empty, $"{template.UniqueID} shape leaves resources unclaimed");
        }
    }

    [Test]
    public void ZoneMassesMatchResourceCostForBigDesigns()
    {
        var cost = new Dictionary<string, long> { ["stainless-steel"] = 1_000_003, ["aluminium"] = 7, ["carbon-fibre"] = 999_999_999_999 };
        foreach (var id in HandShaped)
        {
            var shape = _store.ComponentTemplates[id].Shape!;
            AssertConserved(id, cost, ZoneMassNormalizer.Normalize(shape, cost));
        }
    }

    [Test]
    public void NormalizationRoundsDeterministically()
    {
        var shape = new ComponentShapeSpec
        {
            Zones =
            {
                new ShapeZone { Id = "a", Resources = { ["copper"] = 1 } },
                new ShapeZone { Id = "b", Resources = { ["copper"] = 1 } },
                new ShapeZone { Id = "c", Resources = { ["copper"] = 1 } },
            }
        };
        var cost = new Dictionary<string, long> { ["copper"] = 100 };
        var result = ZoneMassNormalizer.Normalize(shape, cost);
        // 33.33 each: the spare kilogram goes to the first zone on the tie.
        Assert.That(result.Zones.Select(z => z.Masses["copper"]), Is.EqualTo(new long[] { 34, 33, 33 }));
        Assert.That(ZoneMassNormalizer.Normalize(shape, cost).Zones.Select(z => z.Masses["copper"]), Is.EqualTo(new long[] { 34, 33, 33 }));
    }

    [Test]
    public void UnclaimedResourceGoesToTheFirstStructuralZone()
    {
        var shape = new ComponentShapeSpec
        {
            Zones =
            {
                new ShapeZone { Id = "fuel", Contents = "fuel" },
                new ShapeZone { Id = "wall", Op = ZoneOp.Shell, Thickness = 0.1, Resources = { ["stainless-steel"] = 1 } },
            }
        };
        var cost = new Dictionary<string, long> { ["stainless-steel"] = 50, ["copper"] = 5 };
        var result = ZoneMassNormalizer.Normalize(shape, cost);
        Assert.That(result.Unclaimed, Is.EqualTo(new[] { "copper" }));
        Assert.That(result.Zones[1].Masses["copper"], Is.EqualTo(5));
        Assert.That(result.Zones[0].Masses, Is.Empty);
    }

    [Test]
    public void DefaultShapeIsOneInternalZoneInProportionToTheCost()
    {
        var cost = new Dictionary<string, long> { ["stainless-steel"] = 300, ["copper"] = 100 };
        var shape = ComponentShapes.Default(cost);
        Assert.That(shape.Zones, Has.Count.EqualTo(1));
        Assert.That(shape.Placement.Exposure, Is.EqualTo(ShapeExposure.Internal));
        Assert.That(shape.Zones[0].Op, Is.EqualTo(ZoneOp.Rect));
        Assert.That(shape.Zones[0].Resources["stainless-steel"], Is.EqualTo(0.75).Within(1e-12));
        Assert.That(shape.Zones[0].Resources["copper"], Is.EqualTo(0.25).Within(1e-12));
    }

    [Test]
    public void CompositeBlendIsSane()
    {
        var table = new MaterialTable(_store);
        var masses = new Dictionary<string, double> { ["stainless-steel"] = 70, ["copper"] = 30 };
        var blend = CompositeMaterialBuilder.Blend(masses, table.ProfileOf);
        var steel = table.ProfileOf("stainless-steel");
        var copper = table.ProfileOf("copper");

        Assert.That(blend.Key, Is.EqualTo("composite:copper=0.300|stainless-steel=0.700"));
        Assert.That(blend.Density, Is.InRange(Math.Min(steel.Density, copper.Density), Math.Max(steel.Density, copper.Density)));
        Assert.That(blend.Density, Is.EqualTo(1 / (0.7 / steel.Density + 0.3 / copper.Density)).Within(1e-9));
        Assert.That(blend.SpecificHeat, Is.EqualTo(0.7 * steel.SpecificHeat + 0.3 * copper.SpecificHeat).Within(1e-9));
        Assert.That(blend.ThermalConductivity, Is.InRange(steel.ThermalConductivity, copper.ThermalConductivity));
        Assert.That(blend.YieldStrength, Is.InRange(copper.YieldStrength, steel.YieldStrength));
        Assert.That(blend.MeltingPoint, Is.EqualTo(Math.Min(steel.MeltingPoint, copper.MeltingPoint)));
    }

    [Test]
    public void CompositeKeyIgnoresInputOrderAndScale()
    {
        var table = new MaterialTable(_store);
        var a = new Dictionary<string, double> { ["titanium"] = 1, ["aluminium"] = 2, ["copper"] = 3 };
        var b = new Dictionary<string, double> { ["copper"] = 300, ["aluminium"] = 200, ["titanium"] = 100 };
        Assert.That(CompositeMaterialBuilder.Key(a), Is.EqualTo(CompositeMaterialBuilder.Key(b)));
        Assert.That(CompositeMaterialBuilder.Key(a), Is.EqualTo("composite:aluminium=0.333|copper=0.500|titanium=0.167"));
        Assert.That(CompositeMaterialBuilder.Blend(a, table.ProfileOf), Is.EqualTo(CompositeMaterialBuilder.Blend(b, table.ProfileOf)));
    }

    [Test]
    public void SingleResourceZoneKeepsThePlainProfile()
    {
        var table = new MaterialTable(_store);
        var blend = CompositeMaterialBuilder.Blend(new Dictionary<string, double> { ["tungsten"] = 5 }, table.ProfileOf);
        Assert.That(blend, Is.EqualTo(table.ProfileOf("tungsten")));
    }

    [Test]
    public void HandShapedZonesGetProfilesAndLayersStaySeparate()
    {
        var table = new MaterialTable(_store);
        var tank = _store.ComponentTemplates["fuel-tank"];
        var result = ZoneMassNormalizer.Normalize(tank.Shape!, _designs["fuel-tank"].Cost);
        Assert.That(result.Zones[1].Masses, Is.Empty, "fuel contents hold no structure");
        Assert.That(table.ForZone(result.Zones[0]).Density, Is.GreaterThan(0));

        foreach (var id in HandShaped)
        {
            var zones = ZoneMassNormalizer.Normalize(_store.ComponentTemplates[id].Shape!, _designs[id].Cost).Zones;
            foreach (var zone in zones.Where(z => z.Total > 0))
            {
                var profile = table.ForZone(zone);
                Assert.That(profile.Density, Is.GreaterThan(0), $"{id}/{zone.Zone.Id}");
                Assert.That(profile.MeltingPoint, Is.EqualTo(zone.Masses.Keys.Min(r => table.ProfileOf(r).MeltingPoint)).Within(1e-9),
                    $"{id}/{zone.Zone.Id}");
            }
        }
    }

    static void AssertConserved(string id, Dictionary<string, long> cost, ZoneMassResult result)
    {
        foreach (var (resource, amount) in cost)
        {
            long sum = result.Zones.Sum(z => z.Masses.GetValueOrDefault(resource));
            Assert.That(sum, Is.EqualTo(Math.Max(0, amount)), $"{id}: {resource}");
        }
        foreach (var zone in result.Zones)
        {
            foreach (var resource in zone.Masses.Keys)
                Assert.That(cost.ContainsKey(resource), $"{id}: zone {zone.Zone.Id} has '{resource}' outside the cost");
        }
    }
}
