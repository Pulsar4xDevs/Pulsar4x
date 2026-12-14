using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.DataStructures;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Colonies;

/// <summary>
/// The Shape blocks of the basemod ground installations: each has a Site (kind, height, ground area) and a silhouette of
/// several zones inside its envelope made of its own resources, and the Site survives the shape editor's JSON round trip.
/// Also the footprint rule (<see cref="FacilityFootprints"/>) and the facility fallback shape.
/// </summary>
[TestFixture]
public class ColonyFacilityShapesTests
{
    ModDataStore _store = null!;

    [OneTimeSetUp]
    public void LoadMods()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        _store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
    }

    IEnumerable<ComponentTemplateBlueprint> GroundOnlyTemplates()
        => _store.ComponentTemplates.Values
            .Where(t => t.MountType.HasFlag(ComponentMountType.PlanetInstallation) && !t.MountType.HasFlag(ComponentMountType.ShipComponent))
            .OrderBy(t => t.UniqueID, StringComparer.Ordinal);

    [Test]
    public void EveryGroundInstallation_HasASiteShape_OfItsOwnResources()
    {
        var templates = GroundOnlyTemplates().ToList();
        Assert.That(templates, Has.Count.GreaterThanOrEqualTo(30));
        foreach (var template in templates)
        {
            string id = template.UniqueID;
            var shape = template.Shape;
            Assert.That(shape, Is.Not.Null, $"{id} has no Shape block");
            Assert.That(ComponentShapes.Validate(shape!), Is.Empty, id);
            Assert.That(shape!.Site, Is.Not.Null, $"{id} has no Site");
            Assert.That(shape.Site!.Kind, Is.Not.Empty, id);
            Assert.That(shape.Site.HeightM, Is.InRange(1, 100), id);
            Assert.That(shape.Zones, Has.Count.GreaterThanOrEqualTo(3), id);
            Assert.That(shape.Zones.Select(z => z.Id), Is.Unique, id);
            if (shape.Site.AreaProperty is { } property)
                Assert.That(template.Properties.Any(p => p.Name == property), $"{id}: AreaProperty '{property}' is not one of its properties");
            foreach (var zone in shape.Zones)
            {
                string at = $"{id}.{zone.Id}";
                Assert.That(zone.Id, Does.Match("^[a-z0-9]+(-[a-z0-9]+)*$"), at);
                if (zone.Contents == null)
                    Assert.That(zone.Resources, Is.Not.Empty, at + " has no material");
                foreach (var resource in zone.Resources.Keys)
                    Assert.That(template.ResourceCost.ContainsKey(resource), $"{at} names '{resource}', which the template does not cost");
            }
            if (template.Properties.Any(p => p.AttributeType?.EndsWith(".CargoStorageAtb", StringComparison.Ordinal) == true))
                Assert.That(shape.Zones.Any(z => z.Contents != null), $"{id} stores goods but has no contents zone");
        }
    }

    [Test]
    public void FacilityKinds_CoverTheMainTypes()
    {
        var kinds = GroundOnlyTemplates().Select(t => t.Shape!.Site!.Kind).ToHashSet();
        Assert.That(kinds, Is.SupersetOf(new[] { "mine", "industry", "refinery", "research", "power", "storage", "habitat", "admin", "spaceport", "shipyard" }));
    }

    [Test]
    public void Site_SurvivesTheShapeEditorJson()
    {
        var shape = _store.ComponentTemplates["dedicated-mine"].Shape!;
        var back = ComponentShapeEditorLogic.FromJson(ComponentShapeEditorLogic.ToJson(shape));
        Assert.That(back.Site, Is.Not.Null);
        Assert.That(back.Site!.Kind, Is.EqualTo("mine"));
        Assert.That(back.Site.HeightM, Is.EqualTo(shape.Site!.HeightM));
        Assert.That(back.Site.AreaProperty, Is.EqualTo("Area"));
        Assert.That(ComponentShapeEditorLogic.DeepCopy(shape).Site!.AreaProperty, Is.EqualTo("Area"));
    }

    [Test]
    public void Footprint_UsesTheAreaProperty_ElseVolumeOverHeight_ElseACube()
    {
        var shape = new ComponentShapeSpec { Envelope = { Aspect = 2 }, Site = new ShapeSite { HeightM = 10, AreaProperty = "Ground Area" } };
        var byArea = FacilityFootprints.Of(500, shape, name => name == "Ground Area" ? 800 : null);
        Assert.That(byArea.AreaM2, Is.EqualTo(800).Within(1e-9));
        Assert.That(byArea.LengthM / byArea.WidthM, Is.EqualTo(2).Within(1e-9));
        Assert.That(byArea.HeightM, Is.EqualTo(10));

        var byVolume = FacilityFootprints.Of(500, shape, _ => null);
        Assert.That(byVolume.AreaM2, Is.EqualTo(50).Within(1e-9), "no area property value: volume / height");

        var cube = FacilityFootprints.Of(8, new ComponentShapeSpec(), null);
        Assert.That(cube.LengthM, Is.EqualTo(2).Within(1e-9));
        Assert.That(cube.WidthM, Is.EqualTo(2).Within(1e-9));
        Assert.That(cube.HeightM, Is.EqualTo(2).Within(1e-9));
    }

    [Test]
    public void FacilityFallback_IsAValidBuildingInAWall_TakingTheWholeCost()
    {
        var cost = new Dictionary<string, long> { ["iron"] = 700, ["copper"] = 300 };
        var shape = ComponentShapes.Facility(cost);
        Assert.That(ComponentShapes.Validate(shape), Is.Empty);
        Assert.That(shape.Site, Is.Not.Null);
        Assert.That(shape.Zones.Select(z => z.Op), Is.EqualTo(new[] { ZoneOp.Shell, ZoneOp.Rect }));
        var masses = ZoneMassNormalizer.Normalize(shape, cost);
        Assert.That(masses.Zones.Sum(z => z.Total), Is.EqualTo(1000));
        Assert.That(masses.Zones[1].Total, Is.GreaterThan(masses.Zones[0].Total), "the building is heavier than its wall");
    }
}
