using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job facility-3d-view-1219: the Component Designer's detail preview offers a 3D view for colony facilities (Plan / Side / 3D),
/// built from the live draft as one installation on a patch of ground, the way the colony's 3D layout view builds its site.
/// </summary>
[TestFixture]
[NonParallelizable]
public class Facility3DPreviewTests
{
    Entity _faction = null!;
    FactionInfoDB _info = null!;
    ModDataStore _store = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var game = created!.Value.game;
        _faction = created.Value.faction;
        game.Settings.EnforceSingleThread = true;
        _store = game.StartingGameData;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
    }

    (ComponentDesigner Designer, ComponentTemplateBlueprint Template, ComponentShapeSpec Spec, ComponentFootprint Footprint) Open(string templateId)
    {
        var template = _info.Data.ComponentTemplates[templateId];
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(template, _info.Data, factionTechDB);
        var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out _);
        return (designer, template, spec, ComponentDetailPreviewMath.FootprintOf(designer, template));
    }

    [TestCase("dedicated-mine")]
    [TestCase("research-lab")]
    [TestCase("thermal-plant")]
    [TestCase("spaceport")]
    [TestCase("infrastructure")]
    public void AFacility_BecomesA3DModel_OnItsGround_WithinItsFootprint(string templateId)
    {
        var (designer, _, spec, footprint) = Open(templateId);
        Assert.That(spec.Site, Is.Not.Null);
        Assert.That(spec.Zones.All(z => z.Rise != null), Is.True, "the mod's facility gives each zone a Rise");

        var model = FacilityModel3D.Build(designer.Draft, spec, footprint, _store);

        Assert.That(model.Modules, Is.Not.Empty);
        Assert.That(model.Plates, Has.Count.EqualTo(2), "a square of ground");
        Assert.That(model.Plates.SelectMany(p => new[] { p.A, p.B, p.C }).All(i => model.Vertices[i].Z == 0), Is.True, "the ground is at Z = 0");
        Assert.That(model.LengthM, Is.GreaterThan(footprint.LengthM).And.GreaterThan(footprint.WidthM), "the ground patch is wider than the facility");

        const double eps = 1e-6;
        foreach (var m in model.Modules)
        {
            Assert.That(m.Min.X, Is.GreaterThanOrEqualTo(-footprint.LengthM / 2 - eps), m.Name);
            Assert.That(m.Max.X, Is.LessThanOrEqualTo(footprint.LengthM / 2 + eps), m.Name);
            Assert.That(m.Min.Y, Is.GreaterThanOrEqualTo(-footprint.WidthM / 2 - eps), m.Name);
            Assert.That(m.Max.Y, Is.LessThanOrEqualTo(footprint.WidthM / 2 + eps), m.Name);
            Assert.That(m.Max.Z, Is.GreaterThan(m.Min.Z), m.Name);
        }

        // Each zone stands from Base to Top of the facility's height, as its Rise says (a pit or shaft goes down into the ground).
        double height = footprint.DepthM;
        double expectedTop = spec.Zones.Select(FacilityElevations.RiseOf)
            .Where(r => r.Form is not (RiseForm.Pit or RiseForm.Shaft)).Max(r => r.Top) * height;
        Assert.That(model.Modules.Max(m => m.Max.Z), Is.EqualTo(expectedTop).Within(1e-6 * height + 1e-6), "the tallest piece is as tall as its Rise");
        Assert.That(model.HeightM, Is.EqualTo(System.Math.Max(expectedTop, 1)).Within(1e-6 * height + 1e-6));
        bool dug = spec.Zones.Any(z => FacilityElevations.RiseOf(z).Form is RiseForm.Pit or RiseForm.Shaft);
        Assert.That(model.Modules.Any(m => m.Min.Z < 0), Is.EqualTo(dug), "a pit or shaft is below the ground");
    }

    [Test]
    public void AFacilityWithoutRises_StandsAsBlocks_FromTheGroundUp()
    {
        var (designer, _, spec, footprint) = Open("admin-complex");
        var plain = ComponentShapeEditorLogic.DeepCopy(spec);
        foreach (var zone in plain.Zones)
            zone.Rise = null;

        var model = FacilityModel3D.Build(designer.Draft, plain, footprint, _store);

        Assert.That(model.Modules, Is.Not.Empty);
        Assert.That(model.Modules.All(m => m.Min.Z >= 0 && m.Max.Z <= footprint.DepthM + 1e-6), Is.True, "nothing buried, nothing taller than the facility");
        Assert.That(model.Modules.Max(m => m.Max.Z), Is.EqualTo(footprint.DepthM).Within(1e-6 * footprint.DepthM), "a default Block is full height");
    }

    [Test]
    public void AFacilityWithNoPieces_IsOnePlainBox_OfItsFootprintAndHeight()
    {
        var (designer, _, spec, footprint) = Open("admin-complex");
        var empty = ComponentShapeEditorLogic.DeepCopy(spec);
        empty.Zones = new List<ShapeZone>();

        var model = FacilityModel3D.Build(designer.Draft, empty, footprint, _store);

        var box = model.Modules.Single();
        Assert.That(box.Max.X - box.Min.X, Is.EqualTo(footprint.LengthM).Within(1e-9));
        Assert.That(box.Max.Y - box.Min.Y, Is.EqualTo(footprint.WidthM).Within(1e-9));
        Assert.That(box.Min.Z, Is.EqualTo(0));
        Assert.That(box.Max.Z, Is.EqualTo(footprint.DepthM).Within(1e-9));
        Assert.That(model.Plates, Has.Count.EqualTo(2), "still on its ground");
    }

    [Test]
    public void ViewModes_FacilitiesGetPlanSideAnd3D_ShipPartsKeep2DAnd3D()
    {
        var facility = Open("dedicated-mine").Spec;
        var shipPart = Open("conventional-engine").Spec;
        Assert.That(shipPart.Site, Is.Null);

        Assert.That(ComponentDetailPreviewMath.ViewModes(facility, true), Is.EqualTo(new[] { "Plan", "Side", "3D" }));
        Assert.That(ComponentDetailPreviewMath.ViewModes(facility, false), Is.EqualTo(new[] { "Plan", "Side" }));
        Assert.That(ComponentDetailPreviewMath.ViewModes(shipPart, true), Is.EqualTo(new[] { "2D", "3D" }));
        Assert.That(ComponentDetailPreviewMath.ViewModes(shipPart, false), Is.Empty);
    }
}
