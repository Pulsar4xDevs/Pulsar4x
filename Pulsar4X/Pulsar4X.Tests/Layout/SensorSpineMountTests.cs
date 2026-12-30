using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job dorsal-ventral-sensors-1219: a sensor or survey scanner outside the armour may be mounted dorsal (on top of the hull) or
/// ventral (under it) as well as at its usual mount, which stays the default. On the spine it sits on the centreline (not turned
/// into a fin), pitched so its sensing face looks straight up or down (job mount-roll-thirds-1220), its root just off the hull, clear of the other parts in the plan and in 3D, with no layout error; the choice
/// keeps through a re-layout, Reset Pins, a recalculation and a game save. Internal parts (the gravitational surveyor, fire
/// control) have no such mount.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorSpineMountTests
{
    const double Tol = 1e-6;

    readonly Dictionary<string, Game> _games = new();

    Game GameOf(string scenario)
    {
        if (!_games.TryGetValue(scenario, out var game))
        {
            game = GameSetup.NewFromScenario("Data", scenario, 503).Game;
            game.Settings.EnforceSingleThread = true;
            _games[scenario] = game;
        }
        return game;
    }

    static FactionInfoDB InfoOf(Game game) => game.Factions[game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    (ShipDesign Design, ModDataStore Data) Starter(string scenario, string name)
    {
        var game = GameOf(scenario);
        var info = InfoOf(game);
        // The Early Tech Starship's scenario data pins its parts and mounts its sensor ventral: these tests cycle from the
        // usual mounts of an unpinned layout, so they use the Starship they were written on.
        var design = scenario == "Pulsar4x.Scenario.EarlyTech" && name == "Starship"
            ? ArmouredStarshipFixture.Create(info) : info.ShipDesigns.Values.Single(d => d.Name == name).Clone(info);
        design.Recalculate(info);
        design.GetOrCreateLayout(game.StartingGameData);
        return (design, game.StartingGameData);
    }

    static List<LayoutSlotInput> Scanners(ShipDesign design, ModDataStore data)
        => ShipDesignLayout.SlotInputs(design, data).Where(i => i.Scanner).ToList();

    /// <summary>The spine part stands on the centreline over the hull, on its own side of the plan, its root just off the hull, pitched (not a fin).</summary>
    static void AssertOnTheSpine(ShipDesign design, ModDataStore data, string slotId, SpineMount side, string label)
    {
        var layout = design.Layout!;
        var p = layout.Find(slotId)!;
        var input = ShipDesignLayout.SlotInputs(design, data).Single(i => i.SlotId == slotId);
        var (length, width, height) = LayoutRules.OwnSize(input);
        Assert.That(p.Spine, Is.EqualTo(side), $"{label}: {slotId} {side}");
        Assert.That(p.Side, Is.EqualTo(SlotSide.Outside), $"{label}: outside the armour");
        Assert.That(p.RectM.Centre.Y, Is.EqualTo(0).Within(Tol), $"{label}: on the centreline");
        // Job mount-roll-thirds-1220: pitched so its sensing face (its fore end) looks straight out of the hull: its own height
        // along the ship, its width across, its length up (no longer lying as it does on the bow).
        Assert.That((p.RectM.Length, p.RectM.Width, p.HeightM), Is.EqualTo((height, width, length)), $"{label}: pitched, its length standing out of the hull");
        Assert.That(Math.Sign(p.ZM), Is.EqualTo(side == SpineMount.Dorsal ? 1 : -1), $"{label}: on its side of the hull");
        double root = Math.Abs(p.ZM) - p.HeightM / 2;
        Assert.That(SpineMounts.IntoHull(layout, p, ShipDesignLayout.StyleFor(design).BulkheadGapM), Is.False, $"{label}: clear of the hull");
        Assert.That(root, Is.GreaterThan(0), $"{label}: its root off the centre plane");
        Assert.That(SpineMounts.OverHull(layout.ArmorOutlineM, p.RectM), Is.True, $"{label}: over the hull");
        foreach (var o in layout.Slots.Where(o => o.SlotId != slotId))
            Assert.That(o.RectM.OverlapArea(p.RectM) > 1e-6 && o.SharesHeightWith(p), Is.False, $"{label}: {slotId} meets {o.SlotId}");
        var result = design.ValidateLayout(data);
        Assert.That(result.Errors.Where(e => e.SlotId == slotId), Is.Empty, $"{label}: " + string.Join("\n", design.LayoutProblems(data)));
    }

    /// <summary>In 3D the part's solids stand clear of the hull on its side, its root just off it, and meet no other part's.</summary>
    static void AssertClearIn3D(ShipDesign design, ModDataStore data, string slotId, string label)
    {
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        var p = design.Layout!.Find(slotId)!;
        int sign = p.Spine == SpineMount.Dorsal ? 1 : -1;
        var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == slotId).ToList();
        Assert.That(solids, Is.Not.Empty);
        double hull = ShipSceneBuilder.HullTopAt(scene.Hull!, p.RectM.MinX, p.RectM.MaxX);
        double root = sign > 0 ? solids.Min(v => v.CenterM.Z - v.HalfExtentsM.Z) : -solids.Max(v => v.CenterM.Z + v.HalfExtentsM.Z);
        Assert.That(root - hull, Is.GreaterThanOrEqualTo(SpineMounts.ClearanceM - 1e-6), $"{label}: 3D root off the hull");
        Assert.That(root - hull, Is.LessThan(SpineMounts.ClearanceM + 0.5 * p.HeightM), $"{label}: 3D root on the hull, not floating");
        foreach (var v in solids)
        {
            Assert.That(Math.Abs(v.CenterM.Y), Is.LessThan(p.RectM.Width / 2 + 1e-6), $"{label}: 3D on the centreline");
            foreach (var o in scene.Geometry3D.Modules.Where(o => o.SlotId != slotId))
            {
                bool meets = Math.Abs(v.CenterM.X - o.CenterM.X) < v.HalfExtentsM.X + o.HalfExtentsM.X - 1e-6
                             && Math.Abs(v.CenterM.Y - o.CenterM.Y) < v.HalfExtentsM.Y + o.HalfExtentsM.Y - 1e-6
                             && Math.Abs(v.CenterM.Z - o.CenterM.Z) < v.HalfExtentsM.Z + o.HalfExtentsM.Z - 1e-6;
                Assert.That(meets, Is.False, $"{label}: 3D {slotId}'s {v.ZoneId} meets {o.SlotId}'s {o.ZoneId}");
            }
        }
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Surveyor", null)]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Surveyor", "default-design-crust-surveyor")]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Sanctum Adroit Gunship", null)]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "Starship", null)]
    public void EachScanner_GoesDorsal_ThenVentral_ThenBack(string scenario, string name, string? added)
    {
        using var scope = GameOf(scenario).EnterScope();
        var (design, data) = Starter(scenario, name);
        if (added != null)
        {
            var info = InfoOf(GameOf(scenario));
            design.Components.Add((info.ComponentDesigns[added], 1));
            design.Recalculate(info);
            design.GetOrCreateLayout(data);
            Assert.That(Scanners(design, data).Any(i => i.ComponentDesignId == added && LayoutRules.CanMountOnSpine(i)), Is.True);
        }
        var before = design.Layout!;
        var mountable = Scanners(design, data).Where(LayoutRules.CanMountOnSpine).ToList();
        Assert.That(mountable, Is.Not.Empty, "the design has a sensor or scanner outside the armour");
        foreach (var input in mountable)
        {
            string id = input.SlotId;
            Assert.That(ShipDesignLayout.SetSpineMount(design, id, SpineMount.Dorsal, data, mirror: false), Is.True);
            AssertOnTheSpine(design, data, id, SpineMount.Dorsal, $"{name} {id} dorsal");
            AssertClearIn3D(design, data, id, $"{name} {id} dorsal");
            Assert.That(ShipExternalParts.Of(design, data).Count(e => e.SlotId == id), Is.GreaterThan(0), "a dorsal scanner shows from above");
            Assert.That(ShipDesignLayout.SetSpineMount(design, id, SpineMount.Dorsal, data, mirror: false), Is.False, "already dorsal");

            Assert.That(ShipDesignLayout.SetSpineMount(design, id, ShipDesignLayout.NextScannerMount(SpineMount.Dorsal), data, mirror: false), Is.True);
            AssertOnTheSpine(design, data, id, SpineMount.Ventral, $"{name} {id} ventral");
            AssertClearIn3D(design, data, id, $"{name} {id} ventral");
            Assert.That(ShipExternalParts.Of(design, data).Any(e => e.SlotId == id), Is.False, "a ventral scanner is under the hull, hidden from above");

            Assert.That(ShipDesignLayout.SetSpineMount(design, id, ShipDesignLayout.NextScannerMount(SpineMount.Ventral), data, mirror: false), Is.True);
            var back = design.Layout!.Find(id)!;
            Assert.That(back.OnSpine, Is.False, $"{name} {id} back at its usual mount");
            Assert.That(back.RectM, Is.EqualTo(before.Find(id)!.RectM), $"{name} {id} back where it was");
        }
        Assert.That(design.Layout!.Slots.Select(s => (s.SlotId, s.RectM, s.ZM, s.Spine)), Is.EqualTo(before.Slots.Select(s => (s.SlotId, s.RectM, s.ZM, s.Spine))),
            "the whole layout as it was");
    }

    /// <summary>
    /// The Sensor Sat's spine is taken end to end by its four solar fins (a probe shorter than its panels): a sensor mounted dorsal
    /// has no clear spot, and the validator says so rather than hiding it.
    /// </summary>
    [Test]
    public void ASpineFullOfPanels_ReportsTheSensorInTheirWay()
    {
        using var scope = GameOf("Pulsar4x.Scenario.WarpTechStart").EnterScope();
        var (design, data) = Starter("Pulsar4x.Scenario.WarpTechStart", "Sensor Sat");
        var sensor = Scanners(design, data).First(LayoutRules.CanMountOnSpine).SlotId;
        Assert.That(ShipDesignLayout.SetSpineMount(design, sensor, SpineMount.Dorsal, data, mirror: false), Is.True);
        var p = design.Layout!.Find(sensor)!;
        Assert.That(p.Spine, Is.EqualTo(SpineMount.Dorsal));
        Assert.That(SpineMounts.IntoHull(design.Layout, p, ShipDesignLayout.StyleFor(design).BulkheadGapM), Is.False, "still clear of the hull");
        Assert.That(design.ValidateLayout(data).Has(LayoutIssueCode.OverlappingSlots), Is.True);
        Assert.That(ShipSceneBuilder.BuildForDesign(design, data), Is.Not.Null, "the 3D model still builds");
        Assert.That(ShipDesignLayout.SetSpineMount(design, sensor, SpineMount.None, data, mirror: false), Is.True);
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, "back at its usual mount, clean again");
    }

    [Test]
    public void InternalParts_HaveNoSpineMount_NorDoesFireControl()
    {
        using var scope = GameOf("Pulsar4x.Scenario.WarpTechStart").EnterScope();
        var (surveyor, data) = Starter("Pulsar4x.Scenario.WarpTechStart", "Surveyor");
        var grav = Scanners(surveyor, data).Single(i => i.ComponentDesignId == "default-design-gravitational-surveyor");
        Assert.That(LayoutRules.CanMountOnSpine(grav), Is.False, "a gravitational surveyor is inside the armour");
        Assert.That(ShipDesignLayout.SetSpineMount(surveyor, grav.SlotId, SpineMount.Dorsal, data), Is.False);
        Assert.That(surveyor.Layout!.Find(grav.SlotId)!.OnSpine, Is.False);

        var (gunship, _) = Starter("Pulsar4x.Scenario.WarpTechStart", "Sanctum Adroit Gunship");
        var fc = ShipDesignLayout.SlotInputs(gunship, data).Single(i => i.ComponentDesignId == "default-design-beam-fire-control");
        Assert.That(fc.Scanner, Is.False, "fire control is targeting electronics, not a scanner");
        Assert.That(ShipDesignLayout.SetSpineMount(gunship, fc.SlotId, SpineMount.Dorsal, data), Is.False);
        var solar = ShipDesignLayout.SlotInputs(gunship, data).First(i => i.Category == CoreCategory.Solar);
        Assert.That(ShipDesignLayout.SetSpineMount(gunship, solar.SlotId, SpineMount.Ventral, data), Is.False, "a solar panel has its own mount switch");
        Assert.That(ShipDesignLayout.MountOnSpine(gunship, Scanners(gunship, data).First(LayoutRules.CanMountOnSpine).SlotId, true, data), Is.False,
            "a scanner has its own mount switch");

        // The solar panels' side mounts leave the scanners where they are.
        gunship.SetSideMountSlots(new[] { solar.SlotId }, data);
        var scanners = Scanners(gunship, data).Select(i => i.SlotId).ToHashSet();
        Assert.That(gunship.Layout!.Slots.Any(s => s.OnSpine && scanners.Contains(s.SlotId)), Is.False);
        gunship.SetSideMountSlots(Array.Empty<string>(), data);
        Assert.That(gunship.Layout!.Slots.Any(s => s.OnSpine && scanners.Contains(s.SlotId)), Is.False);
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void StockDesigns_KeepTheirScannersAtTheirUsualMounts(string scenario)
    {
        var game = GameOf(scenario);
        using var scope = game.EnterScope();
        var info = InfoOf(game);
        foreach (var stored in info.ShipDesigns.Values)
        {
            var design = stored.Clone(info);
            design.Recalculate(info);
            var layout = design.GetOrCreateLayout(game.StartingGameData);
            // Only the mounts a scenario's ship data names (the Early Tech Starship's ventral sensor) are on the spine.
            var named = game.StartingGameData.ShipDesigns.TryGetValue(stored.UniqueID, out var blueprint) && blueprint.SpineMountSlots != null
                ? blueprint.SpineMountSlots.Select(m => m.SlotId).ToHashSet() : new HashSet<string>();
            var scanners = Scanners(design, game.StartingGameData).Select(i => i.SlotId).Where(id => !named.Contains(id)).ToHashSet();
            Assert.That(layout.Slots.Where(s => scanners.Contains(s.SlotId)).Any(s => s.OnSpine), Is.False, $"{design.Name}: no scanner on the spine by default");
            Assert.That(layout.Slots.Where(s => s.OnSpine).All(s => !scanners.Contains(s.SlotId)), Is.True);
        }
    }

    /// <summary>
    /// Two of one sensor mounted with the mirror on: the one clicked goes dorsal and its twin ventral at the same spot along the
    /// ship; the next step swaps them, and the last puts both back.
    /// </summary>
    [Test]
    public void APairOfOneSensor_BalancesDorsalAndVentral()
    {
        using var scope = GameOf("Pulsar4x.Scenario.WarpTechStart").EnterScope();
        var game = GameOf("Pulsar4x.Scenario.WarpTechStart");
        var info = InfoOf(game);
        var data = game.StartingGameData;
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Surveyor").Clone(info);
        int row = design.Components.FindIndex(c => c.design.UniqueID == "default-design-passive-sensor-s50");
        design.Components[row] = (design.Components[row].design, 2);
        design.Recalculate(info);
        design.GetOrCreateLayout(data);
        var ids = ShipDesignLayout.SlotInputs(design, data).Where(i => i.ComponentDesignId == "default-design-passive-sensor-s50").Select(i => i.SlotId).ToList();
        Assert.That(ids, Has.Count.EqualTo(2));

        // Named one dorsal and one ventral, they pair off at one spot.
        design.SetSpineMountSlots(new Dictionary<string, SpineMount> { [ids[0]] = SpineMount.Dorsal, [ids[1]] = SpineMount.Ventral }, data);
        var a = design.Layout!.Find(ids[0])!;
        var b = design.Layout.Find(ids[1])!;
        AssertOnTheSpine(design, data, ids[0], SpineMount.Dorsal, "pair dorsal");
        AssertOnTheSpine(design, data, ids[1], SpineMount.Ventral, "pair ventral");
        Assert.That(b.RectM, Is.EqualTo(a.RectM), "the pair at one spot along the ship");
        Assert.That(b.ZM, Is.EqualTo(-a.ZM).Within(1e-6), "mirrored across the plan");
        Assert.That(ShipDesignLayout.MirrorTwinOf(design.Layout, ids[0]), Is.EqualTo(ids[1]));

        // The mount button with the mirror on: dorsal to ventral swaps the pair; ventral back to the usual mount takes both.
        Assert.That(ShipDesignLayout.SetSpineMount(design, ids[0], SpineMount.Ventral, data), Is.True);
        Assert.That((design.Layout!.Find(ids[0])!.Spine, design.Layout.Find(ids[1])!.Spine), Is.EqualTo((SpineMount.Ventral, SpineMount.Dorsal)));
        Assert.That(ShipDesignLayout.SetSpineMount(design, ids[0], SpineMount.None, data), Is.True);
        Assert.That(ids.Any(id => design.Layout!.Find(id)!.OnSpine), Is.False, "both back at their usual mount");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));
    }

    [Test]
    public void TheMount_KeepsThroughRelayout_ResetPins_Recalculation_AndASave()
    {
        // Its own game: this edits the faction's stored design.
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 503).Game;
        game.Settings.EnforceSingleThread = true;
        using var scope = game.EnterScope();
        var info = InfoOf(game);
        var data = game.StartingGameData;
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Surveyor");
        design.GetOrCreateLayout(data);
        var mountable = Scanners(design, data).Where(LayoutRules.CanMountOnSpine).ToList();
        var passive = mountable.Single(i => i.ComponentDesignId == "default-design-passive-sensor-s50").SlotId;
        var geo = mountable.Single(i => i.ComponentDesignId == "default-design-geo-surveyor").SlotId;
        design.SetSpineMountSlots(new Dictionary<string, SpineMount> { [passive] = SpineMount.Dorsal, [geo] = SpineMount.Ventral }, data);

        void Check(string label)
        {
            Assert.That(design.Layout!.Find(passive)!.Spine, Is.EqualTo(SpineMount.Dorsal), label);
            Assert.That(design.Layout.Find(geo)!.Spine, Is.EqualTo(SpineMount.Ventral), label);
            Assert.That(design.Layout.Slots.Count(s => s.OnSpine), Is.EqualTo(2), label + ": nothing else moved onto the spine");
        }
        Check("set");
        design.Relayout(data);
        Check("Auto-Layout");
        design.UnpinAllSlots();
        design.RefreshLayout(data);
        Check("Reset Pins");
        design.Recalculate(info);
        Check("a recalculation");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));

        // Dragged aft it stays on the spine, on the centreline.
        var before = design.Layout!.Find(passive)!;
        ShipDesignLayout.NudgeSlot(design, passive, -0.5, 0.5, data);
        var moved = design.Layout!.Find(passive)!;
        Assert.That(moved.Spine, Is.EqualTo(SpineMount.Dorsal));
        Assert.That(moved.RectM.Centre.Y, Is.EqualTo(0).Within(Tol));
        Assert.That(moved.RectM.Centre.X, Is.EqualTo(before.RectM.Centre.X - 0.5).Within(1e-6));

        var loaded = Game.Load(Game.Save(game));
        var loadedDesign = InfoOf(loaded).ShipDesigns[design.UniqueID];
        Assert.That(loadedDesign.Layout!.Find(passive)!.Spine, Is.EqualTo(SpineMount.Dorsal), "the save keeps the dorsal mount");
        Assert.That(loadedDesign.Layout.Find(geo)!.Spine, Is.EqualTo(SpineMount.Ventral), "the save keeps the ventral mount");
    }

    [Test]
    public void TheValidator_ReportsAScannerSunkIntoTheHull_OrOffItsEnd()
    {
        using var scope = GameOf("Pulsar4x.Scenario.WarpTechStart").EnterScope();
        var (design, data) = Starter("Pulsar4x.Scenario.WarpTechStart", "Surveyor");
        var inputs = ShipDesignLayout.SlotInputs(design, data);
        var passive = inputs.Single(i => i.ComponentDesignId == "default-design-passive-sensor-s50").SlotId;
        var geo = inputs.Single(i => i.ComponentDesignId == "default-design-geo-surveyor").SlotId;
        design.SetSpineMountSlots(new Dictionary<string, SpineMount> { [passive] = SpineMount.Dorsal, [geo] = SpineMount.Dorsal }, data);
        var layout = design.Layout!;
        var style = ShipDesignLayout.StyleFor(design);
        var validator = new LayoutValidator();
        Assert.That(validator.Validate(layout, inputs, style).Errors, Is.Empty);

        var sunk = layout with { Slots = layout.Slots.Select(s => s.SlotId == passive ? s with { ZM = s.HeightM / 2 } : s).ToList() };
        Assert.That(validator.Validate(sunk, inputs, style).Has(LayoutIssueCode.BuriedSensor, passive), Is.True);
        var sunkGeo = layout with { Slots = layout.Slots.Select(s => s.SlotId == geo ? s with { ZM = s.HeightM / 2 } : s).ToList() };
        Assert.That(validator.Validate(sunkGeo, inputs, style).Has(LayoutIssueCode.BuriedMount, geo), Is.True);
        double fore = layout.ArmorOutlineM.Bounds.MaxX + 5;
        var off = layout with { Slots = layout.Slots.Select(s => s.SlotId == passive ? s with { RectM = s.RectM with { Centre = new Vec2(fore, 0) } } : s).ToList() };
        Assert.That(validator.Validate(off, inputs, style).Has(LayoutIssueCode.OffTheHull, passive), Is.True);
    }
}

/// <summary>Job dorsal-ventral-sensors-1219: the save command carries the sensors and scanners mounted dorsal or ventral.</summary>
[TestFixture]
public class SensorSpineMountSaveTests : ApiTestBase
{
    FactionInfoDB Info(PlayerSession session) => _game.Factions[session.FactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    [Test]
    public void Save_StoresTheSpineMountedScanners_NullKeepsThem_EmptyPutsThemBack_AndRefusesOtherParts()
    {
        var session = Connect();
        var info = Info(session);
        var data = info.Data;
        foreach (var id in data.LockedComponentTemplates.Keys.ToList())
            data.Unlock(id);
        foreach (var uniqueId in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            data.Unlock(uniqueId);
        foreach (var id in data.LockedArmor.Keys.ToList())
            data.Unlock(id);
        string armorId = data.Armor.ContainsKey("plastic-armor") ? "plastic-armor" : data.Armor.Keys.First();
        string Make(string template, string name)
        {
            var made = _server.SubmitCommand(session, new CreateComponentDesignCommand(session.FactionId, template, name, Array.Empty<DesignerInput>()));
            if (!made.Accepted)
                Assert.Inconclusive($"the test mod data has no {template} template: " + made.RejectionReason);
            return info.ComponentDesigns.Values.First(d => d.Name == name).UniqueID;
        }
        string sensorId = Make("passive-sensor", "Spine Eye");
        string hullId = Make("general-cargo-hold", "Spine Hold");
        var parts = new[] { new ShipComponentCount(hullId, 2), new ShipComponentCount(sensorId, 2) };

        var create = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, null, "Eye Class", parts, armorId, 3, false));
        Assert.That(create.Accepted, Is.True, create.RejectionReason);
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Eye Class");
        var sensors = design.Layout!.Slots.Where(s => s.ComponentDesignId == sensorId).Select(s => s.SlotId).OrderBy(s => s, StringComparer.Ordinal).ToList();
        Assert.That(sensors, Has.Count.EqualTo(2));
        Assert.That(design.Layout.Slots.Any(s => s.OnSpine), Is.False, "sensors start at their usual mount");

        var spine = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Eye Class", parts, armorId, 3, false,
            SpineMountSlots: new[] { new ShipSpineMount(sensors[0], false), new ShipSpineMount(sensors[1], true) }));
        Assert.That(spine.Accepted, Is.True, spine.RejectionReason);
        design = info.ShipDesigns.Values.Single(d => d.Name == "Eye Class");
        Assert.That(design.Layout!.Find(sensors[0])!.Spine, Is.EqualTo(SpineMount.Dorsal));
        Assert.That(design.Layout.Find(sensors[1])!.Spine, Is.EqualTo(SpineMount.Ventral));

        var keep = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Eye Class", parts, armorId, 3, false));
        Assert.That(keep.Accepted, Is.True, keep.RejectionReason);
        Assert.That(sensors.All(id => info.ShipDesigns[design.UniqueID].Layout!.Find(id)!.OnSpine), Is.True, "null keeps them");

        string hold = design.Layout.Slots.First(s => s.ComponentDesignId == hullId).SlotId;
        var bad = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Eye Class", parts, armorId, 3, false,
            SpineMountSlots: new[] { new ShipSpineMount(hold, false) }));
        Assert.That(bad.Accepted, Is.False, "a cargo hold has no dorsal mount");
        var twice = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Eye Class", parts, armorId, 3, false,
            SpineMountSlots: new[] { new ShipSpineMount(sensors[0], false), new ShipSpineMount(sensors[0], true) }));
        Assert.That(twice.Accepted, Is.False, "one slot named twice");

        var back = _server.SubmitCommand(session, new SaveShipDesignCommand(session.FactionId, design.UniqueID, "Eye Class", parts, armorId, 3, false,
            SpineMountSlots: Array.Empty<ShipSpineMount>()));
        Assert.That(back.Accepted, Is.True, back.RejectionReason);
        Assert.That(info.ShipDesigns[design.UniqueID].Layout!.Slots.Any(s => s.OnSpine), Is.False, "empty puts them back");
    }
}
