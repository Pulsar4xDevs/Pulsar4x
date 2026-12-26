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
    public void EveryGroundInstallation_StandsUpSideOn_InsideItsLength_EveryZoneShown()
    {
        foreach (var template in GroundOnlyTemplates())
        {
            string id = template.UniqueID;
            var shape = template.Shape!;
            Assert.That(shape.Zones.All(z => z.Rise != null), $"{id}: every basemod zone has a hand-set Rise");
            var footprint = FacilityFootprints.Of(1000, shape, _ => null);
            var elevation = FacilityElevation.Of(shape, footprint);
            double half = footprint.LengthM / 2;
            for (int z = 0; z < shape.Zones.Count; z++)
                Assert.That(elevation.Pieces.Any(p => p.Zone == z), $"{id}.{shape.Zones[z].Id} has no piece");
            foreach (var piece in elevation.Pieces)
            {
                string at = $"{id}.{shape.Zones[piece.Zone].Id}";
                Assert.That(piece.RectM.X, Is.GreaterThanOrEqualTo(-half - 1e-9), at);
                Assert.That(piece.RectM.MaxX, Is.LessThanOrEqualTo(half + 1e-9), at);
                Assert.That(piece.RectM.Width, Is.GreaterThan(0), at);
                Assert.That(piece.RectM.Height, Is.GreaterThan(0), at);
                var rise = shape.Zones[piece.Zone].Rise!;
                Assert.That(piece.RectM.MaxY, Is.LessThanOrEqualTo(Math.Max(rise.Top * footprint.HeightM, rise.Base * footprint.HeightM + FacilityElevations.MinPieceM) + 1e-9), at);
                Assert.That(piece.RectM.Y, Is.GreaterThanOrEqualTo(Math.Min(rise.Base * footprint.HeightM, 0) - 1e-9), at);
                if (piece.RectM.Y < 0)
                    Assert.That(elevation.Cuts.Any(c => c.X <= piece.RectM.X + 1e-9 && c.MaxX >= piece.RectM.MaxX - 1e-9 && c.Y <= piece.RectM.Y + 1e-9),
                        $"{at}: a piece below the ground stands in a dug hole");
            }
            Assert.That(elevation.TopM, Is.GreaterThan(0), id);
        }
        // The mines dig, the cooling towers are hollow towers, the factory has a sawtooth roof.
        var mine = _store.ComponentTemplates["dedicated-mine"].Shape!;
        var mineSide = FacilityElevation.Of(mine, FacilityFootprints.Of(1000, mine, _ => 1e6));
        Assert.That(mineSide.BottomM, Is.EqualTo(-1.5 * mine.Site!.HeightM).Within(1e-9));
        Assert.That(mineSide.Cuts, Has.Count.GreaterThanOrEqualTo(FacilityElevations.Steps));
        var cuts = mineSide.Cuts.OrderByDescending(c => c.MaxY).ToList();
        for (int i = 1; i < cuts.Count; i++)
            Assert.That(cuts[i].Width, Is.LessThanOrEqualTo(cuts[i - 1].Width + 1e-9), "benched: narrower going down");
        // The mantle mine is a headframe over a deep, narrow, straight shaft, whatever the mine's area.
        var mantle = _store.ComponentTemplates["mantle-mine"].Shape!;
        int shaftZone = mantle.Zones.FindIndex(z => z.Id == "shaft-collar");
        int frameZone = mantle.Zones.FindIndex(z => z.Id == "headframe-tower");
        var shaftRise = mantle.Zones[shaftZone].Rise!;
        Assert.That(shaftRise.Form, Is.EqualTo(RiseForm.Shaft));
        foreach (double area in new[] { 1e4, 1e6, 1e8 })
        {
            var mantleSide = FacilityElevation.Of(mantle, FacilityFootprints.Of(1000, mantle, _ => area));
            var shaft = mantleSide.Cuts.Single(c => c.Y < -1e-9 && Math.Abs(c.Width - shaftRise.WidthM!.Value) < 1e-9);
            Assert.That(shaft.Y, Is.EqualTo(shaftRise.Base * mantle.Site!.HeightM).Within(1e-9), $"{area}: as deep as its Base");
            Assert.That(shaft.MaxY, Is.EqualTo(0).Within(1e-9), $"{area}: straight from the surface");
            Assert.That(mantleSide.BottomM, Is.EqualTo(shaft.Y).Within(1e-9));
            Assert.That(mantleSide.Pieces.Count(p => p.Zone == shaftZone), Is.EqualTo(3), "lined both sides, a sump plug");
            var frame = mantleSide.Pieces.Where(p => p.Zone == frameZone).ToList();
            Assert.That(frame.Min(p => p.RectM.X), Is.LessThan(shaft.X), $"{area}: the headframe straddles the shaft");
            Assert.That(frame.Max(p => p.RectM.MaxX), Is.GreaterThan(shaft.MaxX), $"{area}: the headframe straddles the shaft");
        }
        Assert.That(_store.ComponentTemplates["thermal-plant"].Shape!.Zones.Count(z => z.Rise!.Form == RiseForm.Tower), Is.EqualTo(2));
        Assert.That(_store.ComponentTemplates["factory"].Shape!.Zones.Single(z => z.Id == "assembly-hall").Rise!.Form, Is.EqualTo(RiseForm.Sawtooth));
    }

    [Test]
    public void ZoneWithoutARise_IsDerivedFromItsPlan_AndARise_SurvivesTheShapeEditorJson()
    {
        Assert.That(FacilityElevations.RiseOf(new ShapeZone { Op = ZoneOp.Rect }).Form, Is.EqualTo(RiseForm.Block));
        Assert.That(FacilityElevations.RiseOf(new ShapeZone { Op = ZoneOp.Shell, W = 0.5, H = 0.5 }).Form, Is.EqualTo(RiseForm.Hall));
        var perimeter = FacilityElevations.RiseOf(new ShapeZone { Op = ZoneOp.Shell, W = 1, H = 1 });
        Assert.That((perimeter.Form, perimeter.Top), Is.EqualTo((RiseForm.Wall, FacilityElevations.PerimeterTop)));
        Assert.That(FacilityElevations.RiseOf(new ShapeZone { Op = ZoneOp.Disc }).Form, Is.EqualTo(RiseForm.Dome));
        Assert.That(FacilityElevations.RiseOf(new ShapeZone { Op = ZoneOp.Rect, Contents = "cargo" }).Top, Is.EqualTo(FacilityElevations.ContentsTop));

        // A mod facility with no Rise anywhere still stands up: the fallback building in its wall.
        var fallback = ComponentShapes.Facility(new Dictionary<string, long> { ["space-crete"] = 100 });
        var side = FacilityElevation.Of(fallback, new FacilityFootprint(40, 20, 10));
        Assert.That(side.Pieces, Is.Not.Empty);
        Assert.That(side.TopM, Is.EqualTo(10).Within(1e-9));
        Assert.That(side.BottomM, Is.EqualTo(0));

        var shape = _store.ComponentTemplates["dedicated-mine"].Shape!;
        var back = ComponentShapeEditorLogic.FromJson(ComponentShapeEditorLogic.ToJson(shape));
        var pit = back.Zones.Single(z => z.Id == "open-pit").Rise!;
        Assert.That((pit.Form, pit.Base, pit.Top), Is.EqualTo((RiseForm.Pit, -1.5, 0.0)));
        Assert.That(ComponentShapeEditorLogic.DeepCopy(shape).Zones.Single(z => z.Id == "open-pit").Rise!.Base, Is.EqualTo(-1.5));
        var mantle = _store.ComponentTemplates["mantle-mine"].Shape!;
        var shaft = mantle.Zones.Single(z => z.Id == "shaft-collar").Rise!;
        foreach (var copy in new[] { ComponentShapeEditorLogic.FromJson(ComponentShapeEditorLogic.ToJson(mantle)), ComponentShapeEditorLogic.DeepCopy(mantle) })
        {
            var r = copy.Zones.Single(z => z.Id == "shaft-collar").Rise!;
            Assert.That((r.Form, r.Base, r.WallM, r.WidthM), Is.EqualTo((shaft.Form, shaft.Base, shaft.WallM, shaft.WidthM)));
        }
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

    /// <summary>
    /// A fuel tank installed on a colony lies on the ground at the length-over-diameter its design's aspect slider sets (ship designer
    /// 1222b), the same volume either way: from the design, and from the template's own shape read through the design's numbers.
    /// </summary>
    [Test]
    public void Footprint_OfAFuelTank_FollowsItsAspectSlider()
    {
        const string template = "fuel-tank";
        var game = new Pulsar4X.Engine.Game(new Pulsar4X.Engine.NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        var faction = Pulsar4X.Factions.FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(template);
        Pulsar4X.Components.ComponentDesign Tank(double aspect)
        {
            var blueprint = new ComponentDesignBlueprint
            {
                UniqueID = "colony-tank-aspect-" + aspect, Name = "tank " + aspect, TemplateId = template,
                Properties = new()
                {
                    new ComponentDesignBlueprint.Property { Key = "Tank Volume", Value = new Newtonsoft.Json.Linq.JValue(2500.0) },
                    new ComponentDesignBlueprint.Property { Key = "Tank Aspect Ratio", Value = new Newtonsoft.Json.Linq.JValue(aspect) },
                },
            };
            Pulsar4X.Components.ComponentDesigner.StartResearched = true;
            try { return Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(faction, data, blueprint); }
            finally { Pulsar4X.Components.ComponentDesigner.StartResearched = false; }
        }

        var written = _store.ComponentTemplates[template].Shape!;
        Assert.That(written.Envelope.Aspect, Is.EqualTo(1.5), "the template's written aspect");
        double lastLength = 0, lastWidth = double.MaxValue;
        foreach (double aspect in new[] { 0.5, 1.5, 3, 6 })
        {
            var tank = Tank(aspect);
            var footprint = FacilityFootprints.Of(tank, _store);
            Assert.That(footprint.LengthM / footprint.WidthM, Is.EqualTo(aspect).Within(1e-6), $"aspect {aspect}: the tank on the ground");
            Assert.That(footprint.HeightM, Is.EqualTo(footprint.WidthM).Within(1e-9), "a round tank is as tall as it is wide");
            Assert.That(footprint.AreaM2 * footprint.HeightM, Is.EqualTo(tank.VolumePerUnit).Within(1e-6 * tank.VolumePerUnit), "the same room");
            Assert.That(footprint.LengthM, Is.GreaterThan(lastLength), "longer");
            Assert.That(footprint.WidthM, Is.LessThan(lastWidth), "and narrower");
            (lastLength, lastWidth) = (footprint.LengthM, footprint.WidthM);

            var fromTemplate = FacilityFootprints.Of(tank.VolumePerUnit, written, ShapeDrives.LookupOf(tank));
            Assert.That(fromTemplate, Is.EqualTo(footprint), "the template's shape read through the design's slider gives the same footprint");
        }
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
