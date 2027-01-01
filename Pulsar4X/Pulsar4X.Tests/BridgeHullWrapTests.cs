using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Factions;
using Pulsar4X.Engine;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests;

/// <summary>Item 47 R5: the shared hull wraps every Command Room's lower block; only its raised cab stands proud.</summary>
[TestFixture]
public class BridgeHullWrapTests
{
    static List<string> Bridges(ShipDesign d, string template = "ship-command")
    {
        var ids = d.Components.Where(c => c.design.TemplateID == template).Select(c => c.design.UniqueID).ToHashSet();
        return d.Layout!.Slots.Where(s => ids.Contains(s.ComponentDesignId)).Select(s => s.SlotId).ToList();
    }

    static void Check(ShipDesign d, Modding.ModDataStore data, string label, bool dorsal = false)
    {
        var layout = d.GetOrCreateLayout(data);
        var scene = ShipSceneBuilder.BuildForDesign(d, data)!;
        var hull = scene.Hull!;
        Assert.That(hull, Is.Not.Null, label);
        for (int i = 1; i < hull.Stations.Count; i++)
            Assert.That(hull.Stations[i].XM, Is.GreaterThan(hull.Stations[i - 1].XM), label + ": stations in order");
        foreach (string slot in Bridges(d))
        {
            var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == slot && v.Solid != null).Select(v => v.Solid!).Distinct().ToList();
            var room = solids.FirstOrDefault(s => s.ZoneId == "pressure-hull");
            if (room == null || !solids.Any(s => s.ZoneId == "observation-deck")) continue;
            if (dorsal)
                Assert.That(layout.Find(slot)!.Spine, Is.EqualTo(SpineMount.Dorsal), label);
            double bottom = room.CenterM.Z - room.HeightM / 2;
            double roof = bottom + ShipSceneBuilder.BridgeRoomShare * room.HeightM;
            double worst = 0;
            Vec3d at = default;
            var sampled = new Dictionary<double, (double Y, double Z)[]>();
            foreach (var z in solids)
            {
                var (axis, across, up) = ZoneSolids.Frame(z);
                for (int i = 0; i <= 4; i++)
                    for (int j = 0; j <= 2; j++)
                    {
                        var p = z.CenterM + axis * (z.LengthM * (i / 4.0 - 0.5)) + across * (z.WidthM * (j / 2.0 - 0.5));
                        if (p.X < hull.Stations[0].XM || p.X > hull.Stations[^1].XM)
                        {
                            double beyond = Math.Max(hull.Stations[0].XM - p.X, p.X - hull.Stations[^1].XM);
                            if (beyond > worst) { worst = beyond; at = p; }
                            continue;
                        }
                        if (!sampled.TryGetValue(p.X, out var ring))
                            sampled[p.X] = ring = HullSection.Ring(hull, p.X);
                        for (int k = 0; k <= 2; k++)
                        {
                            var q = new Vec3d(p.X, p.Y, bottom + (roof - bottom) * k / 2);
                            double g = HullSection.Gauge(ring, q.Y, q.Z);
                            double depth = g <= 1 ? 0 : double.IsPositiveInfinity(g) ? 1000 : Math.Sqrt(q.Y * q.Y + q.Z * q.Z) * (1 - 1 / g);
                            if (depth > worst) { worst = depth; at = q; }
                        }
                    }
            }
            var cab = solids.FirstOrDefault(s => s.ZoneId == "bridge") ?? room;
            var cabTop = new Vec3d(cab.CenterM.X, cab.CenterM.Y, bottom + 0.95 * room.HeightM);
            double cabOut = HullPokeThrough.Outside(hull, cabTop);
            var deck = solids.First(s => s.ZoneId == "observation-deck");
            string face = layout.Find(slot)!.Spine == SpineMount.Dorsal ? "dorsal"
                : Math.Abs(deck.CenterM.Y - room.CenterM.Y) > Math.Abs(deck.CenterM.X - room.CenterM.X)
                    ? (deck.CenterM.Y > room.CenterM.Y ? "port" : "starboard") : "fore";
            Assert.That(worst, Is.LessThanOrEqualTo(HullPokeThrough.ToleranceM), $"{label} ({face}): the bridge's lower block is outside the hull at {at}");
            Assert.That(cabOut, Is.GreaterThan(HullPokeThrough.ToleranceM), $"{label} ({face}): the raised cab should stand above the hull");
        }
    }

    [TestCase("Pulsar4x.Scenario.EarlyTech", false)]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", false)]
    [TestCase("Pulsar4x.Scenario.ExpanseFlashpoint", false)]
    [TestCase("Pulsar4x.Scenario.EarlyTech", true)]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", true)]
    [TestCase("Pulsar4x.Scenario.ExpanseFlashpoint", true)]
    public void EveryStockBridge_WrapsItsLowerBlock_AsDesignedAndDorsal(string scenario, bool dorsal)
    {
        var created = GameSetup.NewFromScenario("Data", scenario, 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        int count = 0;
        Assert.Multiple(() =>
        {
            foreach (var stock in info.ShipDesigns.Values.Where(d => d.IsValid && !d.Station && d.Hull == null).OrderBy(d => d.Name))
            {
                stock.GetOrCreateLayout(data);
                var slots = Bridges(stock);
                if (slots.Count == 0) continue;
                var design = stock;
                if (dorsal)
                {
                    design = new ShipDesign(info, stock.Name + " dorsal", stock.Components, stock.Armor);
                    design.GetOrCreateLayout(data);
                    bool moved = false;
                    foreach (var slot in Bridges(design))
                        moved |= ShipDesignLayout.SetSpineMount(design, slot, SpineMount.Dorsal, data);
                    if (!moved) continue;
                }
                count++;
                Check(design, data, design.Name, dorsal);
            }
        });
        Assert.That(count, Is.GreaterThan(0));
    }

    [TestCase(90)]
    [TestCase(270)]
    public void ASideBridge_WrapsItsLowerBlock(int rotation)
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        var stock = info.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        var design = new ShipDesign(info, "side bridge", stock.Components, stock.Armor);
        var layout = design.GetOrCreateLayout(data);
        string slot = Bridges(design).Single();
        var s = layout.Find(slot)!;
        double sign = rotation == 90 ? 1 : -1;
        double y = sign * (layout.ArmorOutlineM.Bounds.MaxY > 0 ? layout.ArmorOutlineM.Bounds.MaxY : 4);
        Assert.That(design.PinSlot(slot, s.RectM.Centre.X - 8, y, rotation), Is.True);
        ShipDesignLayout.Settle(design, layout, new[] { slot }, data);
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == slot && v.Solid != null).Select(v => v.Solid!).ToList();
        var room = solids.First(z => z.ZoneId == "pressure-hull");
        var deck = solids.First(z => z.ZoneId == "observation-deck");
        Assert.That(sign * (deck.CenterM.Y - room.CenterM.Y), Is.GreaterThan(0.1), "the observation deck faces the chosen side");
        Check(design, data, "side bridge " + rotation);
    }

    [Test]
    public void AHardenedBridge_StaysWhollyInsideTheHull()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        var stock = info.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        info.Data.Unlock("ship-command-hardened");
        var hardened = Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(created.Faction, info.Data, new Blueprints.ComponentDesignBlueprint
        {
            UniqueID = "wrapped-hardened", Name = "ship-command-hardened", TemplateId = "ship-command-hardened",
            Properties = new List<Blueprints.ComponentDesignBlueprint.Property> { new() { Key = "Flag Deck", Value = new Newtonsoft.Json.Linq.JValue(0) } },
        });
        var design = new ShipDesign(info, "hardened bridge", stock.Components.Select(c => c.design.TemplateID == "ship-command" ? (hardened, c.count) : c).ToList(), stock.Armor);
        design.GetOrCreateLayout(data);
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        var slots = Bridges(design, "ship-command-hardened");
        Assert.That(slots, Is.Not.Empty);
        Assert.Multiple(() =>
        {
            foreach (var v in scene.Geometry3D!.Modules.Where(v => slots.Contains(v.SlotId) && v.Solid != null))
                foreach (var p in HullPokeThrough.Points(v.Solid!))
                    Assert.That(HullPokeThrough.Outside(scene.Hull!, p), Is.LessThanOrEqualTo(HullPokeThrough.ToleranceM), v.ZoneId);
        });
    }
}
