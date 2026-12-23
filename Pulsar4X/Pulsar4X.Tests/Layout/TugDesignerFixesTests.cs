using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job designer-fixes-1218: the Early Tech quickstart's Newton Tug in the ship designer. Its solar panel's mount end (the gimbal) joins
/// the hull; the solar panel and the passive sensor are held by supports, also with the panel moved aft beside the bridge or the fuel
/// tank; the nose tightens round the passive sensor moved aft; the plan (2D) and the 3D view colour each part alike; supports are
/// drawn on the plan as trusses.
/// </summary>
[TestFixture]
[NonParallelizable]
public class TugDesignerFixesTests
{
    Game _game = null!;
    FactionInfoDB _info = null!;
    ModDataStore _data = null!;

    [OneTimeSetUp]
    public void QuickstartEarlyTech()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        _game = created!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        _data = _game.StartingGameData;
        if (!created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
    }

    ShipDesign Tug()
    {
        var design = _info.ShipDesigns.Values.Single(d => d.Name == "Newton Tug").Clone(_info);
        design.Recalculate(_info);
        design.GetOrCreateLayout(_data);
        // Job solar-mounts-layout-1219: these fixes are to side-mounted panels; the panels stand on the hull's spine by default.
        design.SetSideMountSlots(ShipDesignLayout.SlotInputs(design, _data).Where(i => i.Category == CoreCategory.Solar).Select(i => i.SlotId).ToList(), _data);
        return design;
    }

    static SlotPlacement Slot(ShipDesign design, string part)
        => design.Layout!.Slots.First(s => s.ComponentDesignId.Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Item 3: the solar panel's gimbal (its mount) is at the end next to the hull, the panels reaching out from it, on the plan and in 3D.</summary>
    [Test]
    public void SolarPanel_ItsGimbalEnd_JoinsTheHull()
    {
        var design = Tug();
        var solar = Slot(design, "solar");
        var spec = ShipDesignLayout.ShapeOf(design.Components.First(c => c.design.UniqueID == solar.ComponentDesignId).design, _data);
        var gimbal = ShipLayoutShapes.Project(solar, spec).Single(p => p.Zone.Id == "gimbal").Bounds;
        var panels = ShipLayoutShapes.Project(solar, spec).Single(p => p.Zone.Id == "panels").Bounds;
        int outward = solar.RectM.Centre.Y >= 0 ? 1 : -1;
        double inboardEdge = outward > 0 ? solar.RectM.MinY : solar.RectM.MaxY;
        double gimbalInner = outward > 0 ? gimbal.MinY : gimbal.MaxY;
        Assert.That(Math.Abs(gimbalInner - inboardEdge), Is.LessThan(1e-6), "the plan: the gimbal sits on the panel's inboard edge, by the hull");
        Assert.That(Math.Abs(panels.Centre.Y), Is.GreaterThan(Math.Abs(gimbal.Centre.Y)), "the plan: the panels reach out from it");

        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == solar.SlotId).ToList();
        double Y(string zone) => solids.Where(v => v.ZoneId == zone).Average(v => Math.Abs(v.CenterM.Y));
        Assert.That(Y("gimbal"), Is.LessThan(Y("panels")), "3D: the gimbal is nearer the ship's axis than the panels");
        double innerMost = solids.Min(v => Math.Abs(v.CenterM.Y) - v.HalfExtentsM.Y);
        double gimbalInner3D = solids.Where(v => v.ZoneId == "gimbal").Min(v => Math.Abs(v.CenterM.Y) - v.HalfExtentsM.Y);
        Assert.That(gimbalInner3D, Is.EqualTo(innerMost).Within(1e-6), "3D: the gimbal is the panel's innermost solid");
    }

    /// <summary>Item 4: the passive sensor on the nose rests on the part aft of it; the solar panel is held in toward the centreline.</summary>
    [Test]
    public void AsDesigned_TheSensorAndTheSolarPanel_HaveSupports()
    {
        var design = Tug();
        var supports = ShipSupports.Of(design, design.Layout, _info.Data, _data);
        var sensor = Slot(design, "sensor");
        var solar = Slot(design, "solar");
        Assert.That(sensor.Side, Is.EqualTo(SlotSide.Outside), "the sensor sits outside the armour, on the nose");
        var held = supports.SingleOrDefault(s => s.ForeSlotId == sensor.SlotId);
        Assert.That(held, Is.Not.Null, "the passive sensor has a support");
        Assert.That(held!.Radial, Is.False, "held along the ship");
        Assert.That(held.PlanRect.MaxX, Is.EqualTo(sensor.RectM.MinX).Within(1e-6), "the support meets the sensor's aft face");
        Assert.That(design.Layout!.Find(held.AftSlotId!)!.Side, Is.Not.EqualTo(SlotSide.Outside), "it rests on a part of the ship");
        AssertRadial(supports, solar);
    }

    /// <summary>Item 4: the solar panel moved aft, beside the bridge or beside the fuel tank, is still held, in toward the ship.</summary>
    [TestCase("Cockpit")]
    [TestCase("fuel-tank")]
    public void SolarPanelMovedAft_BesideThe_IsStillHeld(string beside)
    {
        var design = Tug();
        TugMoves.SolarBeside(design, _data, beside);
        var solar = Slot(design, "solar");
        var by = Slot(design, beside);
        Assert.That(Math.Min(solar.RectM.MaxX, by.RectM.MaxX) - Math.Max(solar.RectM.MinX, by.RectM.MinX), Is.GreaterThan(0), "the panel is beside " + beside);
        var supports = ShipSupports.Of(design, design.Layout, _info.Data, _data);
        var support = AssertRadial(supports, solar);
        Assert.That(support.AftSlotId, Is.Not.Null.And.Not.EqualTo(solar.SlotId), "it rests on the part inboard of it");
        // In 3D: the support's struts are in the model, between the panel and the hull's centreline.
        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, _data)!);
        Assert.That(model.Modules.Any(m => m.SlotId == support.Id && m.Solids is { Count: >= ShipSupports.StrutsPerSupport }), Is.True, "the 3D view draws it");
    }

    /// <summary>The panel's support runs in from its inboard edge, along the panel's length.</summary>
    static SupportStrut AssertRadial(System.Collections.Generic.List<SupportStrut> supports, SlotPlacement solar)
    {
        var support = supports.SingleOrDefault(s => s.ForeSlotId == solar.SlotId);
        Assert.That(support, Is.Not.Null, "the solar panel has a support");
        Assert.That(support!.Radial, Is.True, "held in toward the centreline");
        int outward = solar.RectM.Centre.Y >= 0 ? 1 : -1;
        double inboardEdge = outward > 0 ? solar.RectM.MinY : solar.RectM.MaxY;
        Assert.That(outward > 0 ? support.PlanRect.MaxY : support.PlanRect.MinY, Is.EqualTo(inboardEdge).Within(1e-6), "from the panel's inboard edge");
        Assert.That(support.PlanRect.MinX, Is.GreaterThanOrEqualTo(solar.RectM.MinX - 1e-6));
        Assert.That(support.PlanRect.MaxX, Is.LessThanOrEqualTo(solar.RectM.MaxX + 1e-6));
        return support;
    }

    /// <summary>Item 5: the passive sensor moved aft, still in front of the bridge: the nose shortens to it; the sensor keeps its support.</summary>
    [TestCase(1.0)]
    [TestCase(3.0)]
    [TestCase(5.0)]
    public void SensorMovedAft_TheNoseTightensRoundIt(double metres)
    {
        var design = Tug();
        double noseBefore = design.Layout!.ArmorOutlineM.Bounds.MaxX;
        TugMoves.SensorAft(design, _data, metres);
        var layout = design.Layout!;
        var sensor = Slot(design, "sensor");
        var bridge = Slot(design, "Cockpit");
        Assert.That(sensor.RectM.MinX, Is.GreaterThan(bridge.RectM.MaxX), "still in front of the bridge");
        double nose = layout.ArmorOutlineM.Bounds.MaxX;
        Assert.That(nose, Is.LessThanOrEqualTo(sensor.RectM.MinX + 1e-6), "the nose ends at the sensor, not past it");
        Assert.That(nose, Is.LessThan(noseBefore - metres + 0.25), "the nose shortened with the sensor");
        Assert.That(sensor.Side, Is.EqualTo(SlotSide.Outside), "the sensor still sits on the tip, outside the armour");
        // No layout error: the hull no longer reaches past it into its arc (before the fix the snap moved it onto the flank of the
        // long nose, its arc blocked by the hull and the panel), and the solar panel the shorter nose left in front of the hull is
        // placed again beside it (the drop settles against the layout from before the drag).
        Assert.That(design.ValidateLayout(_data).Errors, Is.Empty, "no layout error");
        var solar = Slot(design, "solar");
        Assert.That(solar.RectM.MinX, Is.LessThan(nose), "the panel is beside the hull, not wholly in front of the nose");
        Assert.That(sensor.RectM.Centre.Y, Is.EqualTo(0).Within(1e-6), "it stays on the centreline");
        var supports = ShipSupports.Of(design, layout, _info.Data, _data);
        Assert.That(supports.Any(s => s.ForeSlotId == sensor.SlotId), Is.True, "the sensor keeps its support");
    }

    /// <summary>Item 5: the nose cap of the stock Tug is unchanged by the fix (the sensor already sits on its tip).</summary>
    /// <summary>
    /// Job bay-doors-1218: the Tug has no bay, so nothing opens: its plan outline is drawn as one closed loop, its 3D skin has no
    /// opening and its armour no gap, and its outer parts are under no door rule (also with the panel moved aft).
    /// </summary>
    [Test]
    public void WithNoBay_TheOutlineAndTheSkinStayWhole()
    {
        var design = Tug();
        TugMoves.SolarBeside(design, _data, "fuel-tank");
        var doors = BayDoorSpans.Of(design.Layout!, ShipDesignLayout.SlotInputs(design, _data), ShipDesignLayout.StyleFor(design).BulkheadGapM);
        Assert.That(doors, Is.Empty);
        Assert.That(ShipLayoutView.OutlineStrokes(design.Layout!.ArmorOutlineM, doors).Single().Closed, Is.True, "one closed outline");
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        Assert.That(scene.Hull!.Openings, Is.Null.Or.Empty, "no opening in the skin");
        Assert.That(scene.Geometry3D!.Modules.Any(m => m.Solid?.Section != null), Is.False, "no lozenge");
        Assert.That(design.ValidateLayout(_data).Has(LayoutIssueCode.BlocksBayDoor), Is.False);
    }

    [Test]
    public void AsDesigned_TheSensorSitsOnTheNoseTip()
    {
        var design = Tug();
        var sensor = Slot(design, "sensor");
        Assert.That(design.Layout!.ArmorOutlineM.Bounds.MaxX, Is.EqualTo(sensor.RectM.MinX).Within(0.05));
    }

    /// <summary>Item 2: every part of the Tug has the same colour on the plan (2D) as in the 3D view, and every damage role does.</summary>
    [Test]
    public void EveryPart_HasTheSameColour_OnThePlanAndIn3D()
    {
        // Structure is the supports' role (no component): the plan draws them in the 3D view's Structure colour, checked below.
        foreach (var role in Enum.GetValues<ModuleRole>().Where(r => r != ModuleRole.Structure))
        {
            var plan = ShipLayoutView.ColourOf(ShipLayoutView.GroupOf(role));
            var view3D = XRayRenderer.CategoryColour(DesignModel3D.CategoryOf(role));
            Assert.That(new System.Numerics.Vector3(plan.X, plan.Y, plan.Z), Is.EqualTo(view3D), role.ToString());
        }
        var design = Tug();
        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, _data)!);
        foreach (var slot in design.Layout!.Slots)
        {
            var component = design.Components.First(c => c.design.UniqueID == slot.ComponentDesignId).design;
            var plan = ShipLayoutView.ColourOf(ShipLayoutView.GroupOf(DamageRoles.Of(component)));
            var module = model.Modules.Single(m => m.SlotId == slot.SlotId);
            Assert.That(new System.Numerics.Vector3(plan.X, plan.Y, plan.Z), Is.EqualTo(XRayRenderer.CategoryColour(module.Category)), slot.SlotId);
        }
        // The supports: the plan's support colour is the 3D view's Structure colour; the fuel in a tank is the same paler green.
        Assert.That(PartColours.Of("Structure"), Is.EqualTo(XRayRenderer.CategoryColour("Structure")));
        var fuel = ShipLayoutShapes.ContentsColour("fuel")!.Value;
        Assert.That(new System.Numerics.Vector3(fuel.X, fuel.Y, fuel.Z), Is.EqualTo(XRayRenderer.ContentsColour(XRayRenderer.CategoryColour("FuelTank"), 1)));
        var groups = Enum.GetValues<LayoutColourGroup>().Select(ShipLayoutView.ColourOf).ToList();
        Assert.That(groups.Distinct().Count(), Is.EqualTo(groups.Count), "every group its own colour");
        Assert.That(groups, Does.Not.Contain(new System.Numerics.Vector4(PartColours.Of("Structure")!.Value, 1f)), "supports stand out from every part");
    }

    /// <summary>Item 1: a support on the plan is a truss: two chords, a rung at each bay's end, a diagonal across each bay turned each bay, the 3D truss's bays.</summary>
    [Test]
    public void ASupport_OnThePlan_IsDrawnAsATruss()
    {
        var design = Tug();
        TugMoves.SolarBeside(design, _data, "fuel-tank");
        var supports = ShipSupports.Of(design, design.Layout, _info.Data, _data);
        Assert.That(supports, Has.Some.Matches<SupportStrut>(s => s.Radial).And.Some.Matches<SupportStrut>(s => !s.Radial));
        foreach (var support in supports)
        {
            var lines = ShipLayoutShapes.Truss(support);
            var r = support.PlanRect;
            double spread = support.Radial ? r.Length : r.Width, length = support.Radial ? r.Width : r.Length;
            double d = Math.Min(support.StrutDiameterM, spread / 2);
            int bays = DesignModel3D.TrussBays(length, Math.Max(0, spread / 2 - d / 2));
            Assert.That(lines.Count(l => l.Member == TrussMember.Chord), Is.EqualTo(2), support.Id);
            Assert.That(lines.Count(l => l.Member == TrussMember.Rung), Is.EqualTo(bays + 1), support.Id);
            var diagonals = lines.Where(l => l.Member == TrussMember.Diagonal).ToList();
            Assert.That(diagonals, Has.Count.EqualTo(bays), support.Id);
            foreach (var line in lines)
                foreach (var p in new[] { line.A, line.B })
                {
                    Assert.That(p.X, Is.InRange(r.MinX - 1e-6, r.MaxX + 1e-6), support.Id);
                    Assert.That(p.Y, Is.InRange(r.MinY - 1e-6, r.MaxY + 1e-6), support.Id);
                }
            // Turned the other way each bay: consecutive diagonals cross the truss in opposite senses.
            for (int k = 1; k < diagonals.Count; k++)
            {
                var a = diagonals[k - 1].B - diagonals[k - 1].A;
                var b = diagonals[k].B - diagonals[k].A;
                double across(Vec2 v) => support.Radial ? v.X : v.Y;
                Assert.That(Math.Sign(across(a)), Is.EqualTo(-Math.Sign(across(b))), support.Id);
            }
        }
    }
}
