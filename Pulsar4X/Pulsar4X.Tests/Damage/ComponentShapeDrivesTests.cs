using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// Sub-blocks that follow a tweakable: a barrel as wide as its calibre asks, a magazine as long as its rounds ask (ShapeDrive).
/// The pure resolve maths, then every drive in the basemod templates, the weapons in particular, in the Component Designer's
/// live preview and on built designs.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ComponentShapeDrivesTests
{
    // ---- pure maths ----

    static ShapeDrive Drive(string property, double reference, double exponent = 1, double min = 0.25, double max = 4, double? floor = null, double? ceiling = null)
        => new() { Property = property, Ref = reference, Exponent = exponent, Min = min, Max = max, Floor = floor, Ceiling = ceiling };

    /// <summary>Aft to fore: a magazine, a nested loader inside a housing, a barrel. The housing spans the first two.</summary>
    static ComponentShapeSpec Gun()
    {
        var spec = new ComponentShapeSpec { Envelope = new ShapeEnvelope { Aspect = 4 } };
        spec.Placement.Exposure = ShapeExposure.External;
        spec.Zones.Add(new ShapeZone { Id = "housing", Op = ZoneOp.Shell, X = 0.0, W = 0.6, H = 0.9, Thickness = 0.1, Resources = { ["steel"] = 1 } });
        spec.Zones.Add(new ShapeZone { Id = "magazine", X = 0.05, W = 0.3, H = 0.6, Resources = { ["steel"] = 1 }, DriveW = Drive("Magazine", 100, 1, 0.3, 2), DriveH = Drive("Magazine", 100, 0.25, 0.7, 1.4, null, 0.8) });
        spec.Zones.Add(new ShapeZone { Id = "loader", X = 0.4, W = 0.15, H = 0.5, Resources = { ["steel"] = 1 }, ArmorLineX = 0.45 });
        spec.Zones.Add(new ShapeZone { Id = "barrel", X = 0.6, W = 0.4, H = 0.2, Resources = { ["steel"] = 1 }, DriveH = Drive("Calibre", 30, 0.5, 0.4, 2.5, 0.05, 0.6) });
        spec.Hardpoints.Add(new ShapeHardpoint { Id = "muzzle", X = 1.0, Y = 0.5 });
        return spec;
    }

    static Func<string, double?> Values(params (string, double)[] values)
        => name => values.Where(v => v.Item1 == name).Select(v => (double?)v.Item2).FirstOrDefault();

    static ShapeZone Zone(ComponentShapeSpec spec, string id) => spec.Zones.Single(z => z.Id == id);

    [Test]
    public void ASpecWithoutDrives_OrWithoutValues_IsReturnedAsItIs()
    {
        var plain = new ComponentShapeSpec();
        plain.Zones.Add(new ShapeZone { Id = "body" });
        Assert.That(ShapeDrives.Resolve(plain, Values(("Calibre", 50))), Is.SameAs(plain));
        var gun = Gun();
        Assert.That(ShapeDrives.Resolve(gun, null), Is.SameAs(gun));
        // The design lacks the property: the zone stays as written (and the drives are still resolved away).
        var resolved = ShapeDrives.Resolve(gun, Values(("Unrelated", 5)));
        Assert.That(Zone(resolved, "barrel").H, Is.EqualTo(0.2));
        Assert.That(Zone(resolved, "magazine").W, Is.EqualTo(0.3));
        Assert.That(Zone(gun, "barrel").DriveH, Is.Not.Null, "the template's own spec is never edited");
    }

    [Test]
    public void AResolvedSpec_HasNoDrivesLeft_SoResolvingAgainChangesNothing()
    {
        var once = ShapeDrives.Resolve(Gun(), Values(("Calibre", 60), ("Magazine", 300)));
        Assert.That(ShapeDrives.HasDrives(once), Is.False);
        Assert.That(ShapeDrives.Resolve(once, Values(("Calibre", 6), ("Magazine", 3))), Is.SameAs(once));
    }

    [Test]
    public void Multiplier_IsAPowerOfTheRatio_HeldInsideItsLimits()
    {
        var d = Drive("P", 10, 0.5, 0.5, 2);
        Assert.That(ShapeDrives.Multiplier(d, 10), Is.EqualTo(1).Within(1e-12));
        Assert.That(ShapeDrives.Multiplier(d, 40), Is.EqualTo(2).Within(1e-12));
        Assert.That(ShapeDrives.Multiplier(d, 1e9), Is.EqualTo(2));
        Assert.That(ShapeDrives.Multiplier(d, 1e-9), Is.EqualTo(0.5));
        Assert.That(ShapeDrives.Multiplier(d, 0), Is.EqualTo(0.5), "none of it: the smallest");
        Assert.That(ShapeDrives.Multiplier(d, -3), Is.EqualTo(0.5));
        Assert.That(ShapeDrives.Multiplier(d, double.NaN), Is.EqualTo(1));
        var tradeOff = Drive("P", 10, -1, 0.5, 2);
        Assert.That(ShapeDrives.Multiplier(tradeOff, 20), Is.EqualTo(0.5));
        Assert.That(ShapeDrives.Multiplier(tradeOff, 0), Is.EqualTo(2));
    }

    [Test]
    public void AWidthFollowsItsProperty_AndStaysBetweenFloorAndCeiling()
    {
        double previous = 0;
        foreach (double calibre in new[] { 0.001, 1, 5, 15, 30, 60, 120, 1000, 1e6 })
        {
            double h = Zone(ShapeDrives.Resolve(Gun(), Values(("Calibre", calibre))), "barrel").H;
            Assert.That(h, Is.InRange(0.05, 0.6), "calibre " + calibre);
            Assert.That(h, Is.GreaterThanOrEqualTo(previous), "calibre " + calibre);
            previous = h;
        }
        Assert.That(Zone(ShapeDrives.Resolve(Gun(), Values(("Calibre", 30))), "barrel").H, Is.EqualTo(0.2).Within(1e-12), "at Ref it is as written");
        Assert.That(Zone(ShapeDrives.Resolve(Gun(), Values(("Calibre", 1e6))), "barrel").H, Is.EqualTo(0.5).Within(1e-12).Or.EqualTo(0.6), "ceiling or Max, whichever is first");
        Assert.That(Zone(ShapeDrives.Resolve(Gun(), Values(("Calibre", 0.001))), "barrel").H, Is.EqualTo(0.08).Within(1e-12), "0.4 x 0.2");
    }

    [Test]
    public void AStretchedLength_KeepsTheOrder_TheNesting_AndTheWholeEnvelope()
    {
        double previous = 0;
        foreach (double rounds in new[] { 1, 10, 50, 100, 200, 500, 5000 })
        {
            var spec = ShapeDrives.Resolve(Gun(), Values(("Magazine", rounds)));
            Assert.That(ComponentShapes.Validate(spec), Is.Empty, "rounds " + rounds);
            var housing = Zone(spec, "housing");
            var magazine = Zone(spec, "magazine");
            var loader = Zone(spec, "loader");
            var barrel = Zone(spec, "barrel");
            Assert.That(magazine.W, Is.GreaterThanOrEqualTo(previous), "rounds " + rounds);
            previous = magazine.W;
            // The magazine is still inside the housing, the loader after the magazine, the barrel after the housing, the barrel's tip on the end.
            Assert.That(magazine.X, Is.GreaterThanOrEqualTo(housing.X - 1e-9));
            Assert.That(magazine.X + magazine.W, Is.LessThanOrEqualTo(housing.X + housing.W + 1e-9));
            Assert.That(loader.X, Is.GreaterThanOrEqualTo(magazine.X + magazine.W - 1e-9));
            Assert.That(barrel.X, Is.GreaterThanOrEqualTo(housing.X + housing.W - 1e-9));
            Assert.That(barrel.X + barrel.W, Is.EqualTo(1).Within(1e-9));
            Assert.That(loader.ArmorLineX!.Value, Is.InRange(loader.X, loader.X + loader.W));
            Assert.That(spec.Hardpoints.Single().X, Is.EqualTo(1).Within(1e-9));
            Assert.That(spec.Zones.All(z => z.W >= 0.001), Is.True);
        }
        Assert.That(Zone(ShapeDrives.Resolve(Gun(), Values(("Magazine", 100))), "magazine").W, Is.EqualTo(0.3).Within(1e-12));
        Assert.That(Zone(ShapeDrives.Resolve(Gun(), Values(("Magazine", 5000))), "magazine").W, Is.GreaterThan(Zone(ShapeDrives.Resolve(Gun(), Values(("Magazine", 1))), "magazine").W * 3));
    }

    // ---- the basemod templates ----

    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    FactionInfoDB _info = null!;
    ModDataStore _store = null!;
    int _designs;

    FactionDataStore Data => _info.Data;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _store = _game.StartingGameData;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        foreach (var id in _store.ProcessedMaterials.Keys)
            Data.Unlock(id);
        foreach (var id in _store.ComponentTemplates.Keys)
            Data.Unlock(id);
    }

    /// <summary>Every template whose Shape has at least one drive, with its zones' drives as (zone, dimension, drive).</summary>
    IEnumerable<(ComponentTemplateBlueprint Template, ShapeZone Zone, string Dim, ShapeDrive Drive)> AllDrives()
    {
        foreach (var template in _store.ComponentTemplates.Values.OrderBy(t => t.UniqueID, StringComparer.Ordinal))
        {
            if (template.Shape == null)
                continue;
            foreach (var zone in template.Shape.Zones)
            {
                if (zone.DriveW != null) yield return (template, zone, "W", zone.DriveW);
                if (zone.DriveH != null) yield return (template, zone, "H", zone.DriveH);
                if (zone.DriveThickness != null) yield return (template, zone, "Thickness", zone.DriveThickness);
            }
        }
    }

    static double Dimension(ShapeZone zone, string dim) => dim switch { "W" => zone.W, "H" => zone.H, _ => zone.Thickness };

    ComponentDesigner NewDesigner(string templateId, params (string, double)[] inputs)
        => DesignerInputs.Build(Data, _faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB) ? factionTechDB : throw new KeyNotFoundException(nameof(FactionTechDB)), Data.ComponentTemplates[templateId],
            inputs.Select(i => new DesignerInput(i.Item1, i.Item2)).ToList());

    [Test]
    public void TheWeaponsAndSeveralOtherPartsHaveDrives()
    {
        var driven = AllDrives().Select(d => d.Template.UniqueID).Distinct().ToList();
        Assert.That(driven, Is.SupersetOf(new[]
        {
            "railgun", "autocannon", "laser-weapon", "missile-launcher", "ciws-turret", "point-defence-mount", "beam-fire-control",
            "passive-sensor", "alcubierre-warp-drive", "reactor", "steam-turbine-reactor",
        }));
        // Barrel and launcher width follow the calibre, a magazine's length its rounds.
        bool Has(string template, string zone, string dim, string property)
            => AllDrives().Any(d => d.Template.UniqueID == template && d.Zone.Id == zone && d.Dim == dim && d.Drive.Property == property);
        Assert.That(Has("railgun", "rails", "H", "Calibre"));
        Assert.That(Has("autocannon", "barrel", "H", "Calibre"));
        Assert.That(Has("missile-launcher", "launch-tube", "H", "Max Calibre"));
        Assert.That(Has("railgun", "magazine", "W", "Magazine"));
        Assert.That(Has("autocannon", "magazine", "W", "Magazine"));
    }

    [Test]
    public void EveryDrive_NamesANumericPropertyOfItsTemplate_AndEveryShapeStillValidates()
    {
        foreach (var (template, zone, dim, drive) in AllDrives())
        {
            string at = $"{template.UniqueID}.{zone.Id} Drive{dim} ({drive.Property})";
            var property = template.Properties.SingleOrDefault(p => p.Name == drive.Property);
            Assert.That(property, Is.Not.Null, at + " names no property of the template");
            Assert.That(property!.GuiHint, Is.EqualTo(GuiHint.GuiSelectionMaxMin).Or.EqualTo(GuiHint.GuiSelectionMaxMinInt).Or.EqualTo(GuiHint.GuiTextDisplay), at + " is not a number the designer shows");
            Assert.That(drive.Min, Is.LessThan(drive.Max), at + " cannot move");
            if (dim == "Thickness")
                Assert.That(zone.Op, Is.EqualTo(ZoneOp.Shell), at);
        }
        foreach (var template in _store.ComponentTemplates.Values.Where(t => t.Shape != null))
            Assert.That(ComponentShapes.Validate(template.Shape!), Is.Empty, template.UniqueID);
    }

    [Test]
    public void EveryDrive_MovesItsZoneMonotonically_WithValidGeometry_AcrossTheWholeRange()
    {
        foreach (var group in AllDrives().GroupBy(d => (d.Template.UniqueID, d.Zone.Id, d.Dim, d.Drive.Property)))
        {
            var (template, zone, dim, drive) = group.First();
            string at = $"{template.UniqueID}.{zone.Id} Drive{dim} ({drive.Property})";
            double previous = double.NaN;
            var sizes = new List<double>();
            foreach (double factor in new[] { 1e-6, 0.01, 0.1, 0.5, 1, 2, 10, 100, 1e6 })
            {
                var resolved = ShapeDrives.Resolve(template.Shape!, Values((drive.Property, drive.Ref * factor)));
                Assert.That(ComponentShapes.Validate(resolved), Is.Empty, $"{at} at x{factor}");
                var z = resolved.Zones.Single(r => r.Id == zone.Id);
                double size = Dimension(z, dim);
                Assert.That(double.IsFinite(size) && size > 0, Is.True, $"{at} at x{factor}");
                if (!double.IsNaN(previous))
                {
                    if (drive.Exponent >= 0)
                        Assert.That(size, Is.GreaterThanOrEqualTo(previous - 1e-9), $"{at} at x{factor}");
                    else
                        Assert.That(size, Is.LessThanOrEqualTo(previous + 1e-9), $"{at} at x{factor}");
                }
                previous = size;
                sizes.Add(size);
            }
            Assert.That(Math.Abs(sizes[^1] - sizes[0]), Is.GreaterThan(0.01 * Math.Max(sizes[0], sizes[^1])), at + ": the zone does not visibly change over the range");
            // At Ref the zone is as written.
            var atRef = ShapeDrives.Resolve(template.Shape!, Values((drive.Property, drive.Ref))).Zones.Single(r => r.Id == zone.Id);
            double written = Dimension(zone, dim);
            double expected = Math.Min(drive.Ceiling ?? double.MaxValue, Math.Max(drive.Floor ?? 0, written));
            Assert.That(Dimension(atRef, dim), Is.EqualTo(expected).Within(1e-9), at + " at Ref");
        }
    }

    [Test]
    public void AtTheDefaultSliders_EveryDrive_IsNearItsWrittenSize()
    {
        foreach (var templateId in AllDrives().Select(d => d.Template.UniqueID).Distinct())
        {
            var designer = NewDesigner(templateId);
            var lookup = ShapeDrives.LookupOf(designer);
            foreach (var (template, zone, dim, drive) in AllDrives().Where(d => d.Template.UniqueID == templateId))
            {
                double? value = lookup(drive.Property);
                Assert.That(value, Is.Not.Null, $"{templateId} {drive.Property} has no value in the designer");
                double multiplier = ShapeDrives.Multiplier(drive, value!.Value);
                Assert.That(multiplier, Is.InRange(0.7, 1.45), $"{templateId}.{zone.Id} Drive{dim}: Ref {drive.Ref} is far from the default {value}");
            }
        }
    }

    [Test]
    public void TheDesignerPreview_FollowsTheCalibreAndMagazineSliders()
    {
        double Width(string templateId, string zoneId, string slider, double value, string dim = "H", params (string, double)[] others)
        {
            var template = Data.ComponentTemplates[templateId];
            var designer = NewDesigner(templateId, others.Append((slider, value)).ToArray());
            var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out _);
            Assert.That(ComponentShapes.Validate(spec), Is.Empty, $"{templateId} {slider}={value}");
            return Dimension(spec.Zones.Single(z => z.Id == zoneId), dim);
        }

        // Calibre sets the width of the barrel, the rails, the launch tube.
        Assert.That(Width("railgun", "rails", "Calibre", 100), Is.GreaterThan(Width("railgun", "rails", "Calibre", 15)));
        Assert.That(Width("railgun", "rails", "Calibre", 15), Is.GreaterThan(Width("railgun", "rails", "Calibre", 5)));
        Assert.That(Width("autocannon", "barrel", "Calibre", 60), Is.GreaterThan(Width("autocannon", "barrel", "Calibre", 30)));
        Assert.That(Width("autocannon", "barrel", "Calibre", 30), Is.GreaterThan(Width("autocannon", "barrel", "Calibre", 10)));
        Assert.That(Width("missile-launcher", "launch-tube", "Max Calibre", 1000), Is.GreaterThan(Width("missile-launcher", "launch-tube", "Max Calibre", 250)));
        Assert.That(Width("missile-launcher", "launch-tube", "Max Calibre", 250), Is.GreaterThan(Width("missile-launcher", "launch-tube", "Max Calibre", 30)));
        // The launcher tube lengthens with the longest missile it takes.
        Assert.That(Width("missile-launcher", "launch-tube", "Max Length", 4, "W"), Is.GreaterThan(Width("missile-launcher", "launch-tube", "Max Length", 1, "W")));
        // Magazine size sets the length of the magazine.
        Assert.That(Width("railgun", "magazine", "Magazine", 400, "W"), Is.GreaterThan(Width("railgun", "magazine", "Magazine", 50, "W")));
        Assert.That(Width("railgun", "magazine", "Magazine", 50, "W"), Is.GreaterThan(Width("railgun", "magazine", "Magazine", 5, "W")));
        Assert.That(Width("autocannon", "magazine", "Magazine", 1500, "W"), Is.GreaterThan(Width("autocannon", "magazine", "Magazine", 200, "W")));
        Assert.That(Width("autocannon", "magazine", "Magazine", 200, "W"), Is.GreaterThan(Width("autocannon", "magazine", "Magazine", 20, "W")));
        // Others: aperture, recharge (radiator and gain medium), pulse energy (capacitors), rate of fire, tracking, antenna, efficiency trade-off.
        Assert.That(Width("laser-weapon", "turret", "Aperture", 3), Is.GreaterThan(Width("laser-weapon", "turret", "Aperture", 0.1)));
        Assert.That(Width("laser-weapon", "heat-sink", "Recharge", 1, "W"), Is.GreaterThan(Width("laser-weapon", "heat-sink", "Recharge", 30, "W")));
        Assert.That(Width("laser-weapon", "cavity", "Recharge", 1), Is.GreaterThan(Width("laser-weapon", "cavity", "Recharge", 30)));
        Assert.That(Width("laser-weapon", "capacitors", "Pulse Energy", 10, "W"), Is.GreaterThan(Width("laser-weapon", "capacitors", "Pulse Energy", 0.1, "W")));
        Assert.That(Width("ciws-turret", "barrels", "Rate of Fire", 100), Is.GreaterThan(Width("ciws-turret", "barrels", "Rate of Fire", 10)));
        Assert.That(Width("ciws-turret", "barrels", "Range", 10, "W"), Is.GreaterThan(Width("ciws-turret", "barrels", "Range", 1, "W")));
        Assert.That(Width("point-defence-mount", "barrel", "Rate of Fire", 20), Is.GreaterThan(Width("point-defence-mount", "barrel", "Rate of Fire", 1)));
        Assert.That(Width("passive-sensor", "aperture", "Antenna Size", 5000), Is.GreaterThan(Width("passive-sensor", "aperture", "Antenna Size", 2)));
        Assert.That(Width("steam-turbine-reactor", "core", "Output vs Efficiency", 70, "W"), Is.GreaterThan(Width("steam-turbine-reactor", "core", "Output vs Efficiency", 30, "W")));
        Assert.That(Width("steam-turbine-reactor", "turbine", "Output vs Efficiency", 70, "W"), Is.LessThan(Width("steam-turbine-reactor", "turbine", "Output vs Efficiency", 30, "W")));
    }

    [Test]
    public void TheDesignerPreview_StaysValid_WithEveryDrivenSliderAtItsEnds()
    {
        foreach (var templateId in AllDrives().Select(d => d.Template.UniqueID).Distinct())
        {
            var template = Data.ComponentTemplates[templateId];
            var props = AllDrives().Where(d => d.Template.UniqueID == templateId).Select(d => d.Drive.Property).Distinct()
                .Where(p => template.Properties.Single(x => x.Name == p).GuiHint != GuiHint.GuiTextDisplay).ToList();
            foreach (double end in new[] { -1e12, 1e12 })
            {
                var designer = NewDesigner(templateId, props.Select(p => (p, end)).ToArray());
                var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out bool own);
                Assert.That(own, Is.True, templateId);
                Assert.That(ComponentShapes.Validate(spec), Is.Empty, $"{templateId} sliders at {end}");
                Assert.That(spec.Zones.All(z => double.IsFinite(z.X) && double.IsFinite(z.W) && double.IsFinite(z.H) && double.IsFinite(z.Thickness)), Is.True, templateId);
                var footprint = ComponentDetailPreviewMath.FootprintOf(designer, template);
                Assert.That(footprint.LengthM, Is.GreaterThan(0).And.Not.NaN);
                Assert.That(footprint.WidthM, Is.GreaterThan(0).And.Not.NaN);
                var masses = ComponentDetailPreviewMath.ZoneMasses(spec, designer.ResourceCostValues, designer.MassValue);
                // (A part so small its resource costs round to nothing has no mass to split.)
                if (designer.ResourceCostValues.Values.Sum() > 0)
                    Assert.That(masses.Sum(m => m.MassKg), Is.EqualTo(designer.MassValue).Within(1e-6 * Math.Max(1, designer.MassValue)), templateId);
            }
        }
    }

    [Test]
    public void ABuiltDesign_ShowsItsCalibreAndMagazine_OnTheMapAndInTheScene()
    {
        var small = Design("railgun", ("Calibre", 6), ("Magazine", 10));
        var big = Design("railgun", ("Calibre", 90), ("Magazine", 400));
        var smallShape = ShipDesignLayout.ShapeOf(small, _store);
        var bigShape = ShipDesignLayout.ShapeOf(big, _store);
        Assert.That(Zone(bigShape, "rails").H, Is.GreaterThan(Zone(smallShape, "rails").H));
        Assert.That(Zone(bigShape, "magazine").W, Is.GreaterThan(Zone(smallShape, "magazine").W));
        Assert.That(ShipDesignLayout.ShapeOf(big, _store), Is.SameAs(bigShape), "kept per design");
        Assert.That(ShapeDrives.HasDrives(bigShape), Is.False);
        Assert.That(ComponentShapes.Validate(bigShape), Is.Empty);

        var cannon = Design("autocannon", ("Calibre", 55), ("Magazine", 1800));
        var launcher = Design("missile-launcher", ("Max Calibre", 2000), ("Max Length", 60));
        var parts = new[] { big, cannon, launcher, Design("laser-weapon"), Design("ciws-turret"), Design("point-defence-mount"), Design("reactor"), Design("ship-command") };
        var armour = _info.ShipDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal).First(d => d.Armor.type != null).Armor;
        var design = new ShipDesign(_info, "Drive Test", parts.Select(p => (p, 1)).ToList(), armour, "drive-test-" + Guid.NewGuid().ToString("N"));
        var ship = ShipFactory.CreateShip(design, _faction, _planet, "Drive Test");
        var scene = ShipSceneBuilder.Build(ship);
        var layout = design.Layout!;
        var blocks = scene.Slices.Single().Blocks;
        foreach (var (slotId, instance) in (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot)
        {
            var r = layout.Find(slotId)!.RectM;
            var mine = blocks.Where(b => b.SlotId == slotId).ToList();
            Assert.That(mine, Has.Count.GreaterThanOrEqualTo(2), instance.Design.TemplateID);
            foreach (var b in mine)
            {
                Assert.That(b.BoundsM.Width, Is.GreaterThan(0), instance.Design.TemplateID);
                Assert.That(b.BoundsM.Height, Is.GreaterThan(0), instance.Design.TemplateID);
                Assert.That(b.BoundsM.X, Is.GreaterThanOrEqualTo(r.MinX - 1e-9), instance.Design.TemplateID);
                Assert.That(b.BoundsM.MaxX, Is.LessThanOrEqualTo(r.MaxX + 1e-9), instance.Design.TemplateID);
                Assert.That(b.BoundsM.Y, Is.GreaterThanOrEqualTo(r.MinY - 1e-9), instance.Design.TemplateID);
                Assert.That(b.BoundsM.MaxY, Is.LessThanOrEqualTo(r.MaxY + 1e-9), instance.Design.TemplateID);
            }
        }
        // The map's external parts take the same resolved shapes.
        Assert.That(ShipExternalParts.Of(design, _store), Is.Not.Null);
    }

    [Test]
    public void TheShapeEditor_KeepsTheDrives_WhenItCopiesAndWritesAShape()
    {
        var spec = Gun();
        var copy = ComponentShapeEditorLogic.DeepCopy(spec);
        Assert.That(Zone(copy, "barrel").DriveH, Is.Not.Null.And.Not.SameAs(Zone(spec, "barrel").DriveH));
        Assert.That(Zone(copy, "magazine").DriveW!.Property, Is.EqualTo("Magazine"));
        string json = ComponentShapeEditorLogic.ToJson(spec);
        StringAssert.Contains("\"DriveH\"", json);
        var back = ComponentShapeEditorLogic.FromJson(json);
        Assert.That(ComponentShapeEditorLogic.ToJson(back), Is.EqualTo(json));
        Assert.That(Zone(back, "barrel").DriveH!.Ceiling, Is.EqualTo(0.6));
        Assert.That(Zone(back, "barrel").DriveH!.Floor, Is.EqualTo(0.05));
        Assert.That(Zone(back, "housing").DriveW, Is.Null);
    }

    ComponentDesign Design(string templateId, params (string, double)[] values)
    {
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-drive-" + (++_designs),
            Name = templateId,
            TemplateId = templateId,
            Properties = values.Select(v => new ComponentDesignBlueprint.Property { Key = v.Item1, Value = new JValue(v.Item2) }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }
}
