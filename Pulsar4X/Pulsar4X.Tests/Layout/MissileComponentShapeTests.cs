using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Every missile component template in basemod's ordnance.json has its own Shape, and the Component Designer's detail preview
/// draws it: a real footprint from the live volume, every zone projected, every zone carrying a share of the live mass, and the
/// engines exposed aft with a nozzle across the armour line.
/// </summary>
[TestFixture]
public class MissileComponentShapeTests
{
    static readonly string[] MissileTemplates =
    {
        "missile-warhead-he", "missile-warhead-shaped", "missile-warhead-laser", "missile-warhead-submunitions",
        "missile-warhead-aphe", "missile-warhead-hesh", "missile-electronics-suite", "missile-srb", "missile-liquid-engine",
    };

    ModDataStore _store = null!;
    FactionDataStore _data = null!;
    FactionTechDB _techs = null!;

    [OneTimeSetUp]
    public void LoadBasemod()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        var faction = FactionFactory.CreateBasicFaction(game, "Missile Shapes", "MS", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        _techs = factionTechDB;
        foreach (var id in _store.ComponentTemplates.Keys)
            _data.Unlock(id);
    }

    [Test]
    public void TheListIsEveryMissileTemplate()
    {
        var missileOnly = _store.ComponentTemplates.Values
            .Where(t => t.MountType.HasFlag(ComponentMountType.Missile))
            .Select(t => t.UniqueID).OrderBy(id => id, StringComparer.Ordinal);
        Assert.That(missileOnly, Is.EqualTo(MissileTemplates.OrderBy(id => id, StringComparer.Ordinal)));
    }

    [TestCaseSource(nameof(MissileTemplates))]
    public void HasItsOwnValidShape_WithFootprintZonesAndMasses(string id)
    {
        var template = _store.ComponentTemplates[id];
        var designer = new ComponentDesigner(_data.ComponentTemplates[id], _data, _techs);
        // Big enough that the smallest zone's share is a whole kilogram.
        foreach (var slider in new[] { "Explosive Mass", "Engine Mass" })
            if (designer.ComponentDesignProperties.TryGetValue(slider, out var mass))
                mass.SetValueFromInput(50);

        var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out bool ownShape);
        Assert.That(ownShape, Is.True);
        Assert.That(ComponentShapeEditorLogic.Validate(template.Shape!, template.ResourceCost.Keys), Is.Empty,
            "valid, every costed resource named in a zone, no zone naming an uncosted one");
        Assert.That(ComponentShapes.Validate(spec), Is.Empty, "still valid once the design's sliders drive it");
        Assert.That(spec.Zones.Count, Is.GreaterThanOrEqualTo(3));

        var footprint = ComponentDetailPreviewMath.FootprintOf(designer, template);
        Assert.That(designer.VolumeM3Value, Is.GreaterThan(0));
        Assert.That(footprint.LengthM, Is.GreaterThan(ComponentDetailPreviewMath.MinSizeM));
        Assert.That(footprint.WidthM, Is.GreaterThan(ComponentDetailPreviewMath.MinSizeM));
        Assert.That(footprint.LengthM * footprint.WidthM * footprint.DepthM, Is.EqualTo(designer.VolumeM3Value).Within(1e-9 * Math.Max(1, designer.VolumeM3Value)));
        Assert.That(footprint.LengthM / footprint.WidthM, Is.EqualTo(spec.Envelope.Aspect).Within(1e-9));

        var pieces = ShipLayoutShapes.Project(ComponentDetailPreviewMath.PlacementFor(footprint), spec);
        Assert.That(pieces.Count, Is.EqualTo(spec.Zones.Count), "every zone is drawn");

        var masses = ComponentDetailPreviewMath.ZoneMasses(spec, designer.ResourceCostValues, designer.MassValue);
        Assert.That(masses.Count, Is.EqualTo(spec.Zones.Count));
        foreach (var share in masses)
            Assert.That(share.MassKg, Is.GreaterThan(0), $"zone '{spec.Zones[share.Index].Id}' has mass");
        Assert.That(masses.Sum(m => m.MassKg), Is.EqualTo(designer.MassValue).Within(1e-6 * Math.Max(1, designer.MassValue)));
        Assert.That(ComponentDetailPreviewMath.ExposureLabel(spec, ownShape), Does.Not.Contain("no shape spec"));
    }

    [TestCase("missile-srb")]
    [TestCase("missile-liquid-engine")]
    public void EnginesAreExposedAftThroughABell(string id)
    {
        var template = _store.ComponentTemplates[id];
        var designer = new ComponentDesigner(_data.ComponentTemplates[id], _data, _techs);
        var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out _);

        Assert.That(spec.Placement.Exposure, Is.EqualTo(ShapeExposure.External));
        Assert.That(spec.Placement.Faces, Is.EqualTo(ShapeFaces.Aft));
        Assert.That(ComponentDetailPreviewMath.ExposedAft(spec), Is.True);
        Assert.That(ComponentDetailPreviewMath.ArmorLineOf(spec), Is.Not.Null);
        var bell = spec.Zones.Single(z => z.Op == ZoneOp.Bell);
        Assert.That(bell.X, Is.EqualTo(0), "the nozzle is at the aft end");
    }
}
