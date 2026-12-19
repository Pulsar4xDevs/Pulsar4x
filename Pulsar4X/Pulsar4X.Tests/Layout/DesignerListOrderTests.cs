using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Designer overhaul phase 4 (trial): slot ids that survive reordering the list, the spine in list order where the rules allow
/// (engines always aft), and a part moved past another on the plan moving its row in the list (Q2).
/// </summary>
[TestFixture]
[NonParallelizable]
public class DesignerListOrderTests
{
    Game _game = null!;
    FactionInfoDB _info = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        _game = created!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        Assert.That(created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _info = info!;
    }

    ModDataStore Data => _game.StartingGameData;

    ShipDesign BigDesign()
        => _info.ShipDesigns.Values.OrderByDescending(d => d.Components.Sum(c => c.count)).ThenBy(d => d.UniqueID, StringComparer.Ordinal).First().Clone(_info);

    /// <summary>The rows whose parts all lie inside the armour and are not engines, with their parts' mean centre X.</summary>
    List<(int Row, double X)> InsideRows(ShipDesign design)
    {
        var layout = design.Layout!;
        var kinds = ShipDesignLayout.SlotInputs(design, Data).ToDictionary(i => i.SlotId, LayoutRules.ClassifyKind);
        var rows = new List<(int, double)>();
        for (int row = 0; row < design.Components.Count; row++)
        {
            var ids = Enumerable.Range(0, design.Components[row].count).Select(n => ShipFactory.SlotIdFor(design.Components, row, n)).ToList();
            if (ids.Count == 0 || ShipDesignLayout.CategoryOf(design.Components[row].design) == CoreCategory.Engines
                || !ids.All(id => kinds[id] == LayoutMountKind.Internal))
                continue;
            rows.Add((row, ids.Average(id => layout.Find(id)!.RectM.Centre.X)));
        }
        return rows;
    }

    [Test]
    public void SlotIds_NameEachCopyOfADesign_AndSurviveReorderingTheList()
    {
        var design = BigDesign();
        var ids = ShipDesignLayout.SlotInputs(design, Data).Select(i => i.SlotId).ToList();
        Assert.That(ids, Is.Unique);
        Assert.That(ids, Has.All.Match("^s[0-9]+:"));
        var pinned = ids[0];
        design.Relayout(Data);
        var at = design.Layout!.Find(pinned)!.RectM.Centre;
        design.PinSlot(pinned, at.X, at.Y, design.Layout.Find(pinned)!.RotationDeg);

        // Reverse the list: every id is still there, still naming a copy of the same component design, and the pin stays on its part.
        design.Components.Reverse();
        var reordered = ShipDesignLayout.SlotInputs(design, Data).ToDictionary(i => i.SlotId, i => i.ComponentDesignId);
        Assert.That(reordered.Keys, Is.EquivalentTo(ids));
        foreach (var id in ids)
            Assert.That(id, Does.EndWith(":" + reordered[id]));
        design.Relayout(Data);
        Assert.That(design.Layout!.Find(pinned)!.Pinned, Is.True);
        Assert.That(design.Layout.Find(pinned)!.RectM.Centre, Is.EqualTo(at), "the pinned part stays where it was pinned");
    }

    [Test]
    public void TheSpine_RunsInListOrder_AndEnginesStayAft()
    {
        var design = BigDesign();
        // Turn the order of the inside rows round, leaving the other rows where they are.
        design.Relayout(Data);
        var inside = InsideRows(design).Select(r => r.Row).ToList();
        Assume.That(inside.Count, Is.GreaterThanOrEqualTo(3), "a design with several rows inside the armour");
        var items = inside.Select(r => design.Components[r]).Reverse().ToList();
        for (int k = 0; k < inside.Count; k++)
            design.Components[inside[k]] = items[k];
        design.Relayout(Data);

        // Job solar-mounts-layout-1219: the fuel tanks are the exception, right in front of the engines whatever the list says.
        bool Fuel(int row) => ShipDesignLayout.CategoryOf(design.Components[row].design) == CoreCategory.Fuel;
        var all = InsideRows(design);
        var stations = all.Where(s => !Fuel(s.Row)).ToList();
        for (int k = 1; k < stations.Count; k++)
            Assert.That(stations[k].X, Is.LessThanOrEqualTo(stations[k - 1].X + 1e-6),
                $"row {stations[k].Row} lies aft of (or level with) row {stations[k - 1].Row}, as in the list");
        var tanks = all.Where(s => Fuel(s.Row)).ToList();
        if (tanks.Count > 0 && stations.Count > 0)
            Assert.That(tanks.Max(t => t.X), Is.LessThan(stations.Min(s => s.X)), "the fuel tanks lie aft of every other row inside");
        stations = all;
        var engines = design.Layout!.Slots.Where(s => design.Components.First(c => c.design.UniqueID == s.ComponentDesignId).design is var d
                                                      && ShipDesignLayout.CategoryOf(d) == CoreCategory.Engines).ToList();
        if (engines.Count > 0)
            Assert.That(engines.Max(e => e.RectM.Centre.X), Is.LessThan(stations.Min(s => s.X)), "engines stay aft of everything inside");
    }

    [Test]
    public void APartMovedPastAnotherOnThePlan_MovesItsRowInTheList_AndNothingMovesOnThePlan()
    {
        var design = BigDesign();
        design.Relayout(Data);
        var rows = InsideRows(design);
        Assume.That(rows.Count, Is.GreaterThanOrEqualTo(2));
        var fore = rows[0];
        var aft = rows.Skip(1).First(r => r.X < fore.X - 1);
        string id = ShipFactory.SlotIdFor(design.Components, fore.Row, 0);
        var row = design.Components[fore.Row];
        var aftItem = design.Components[aft.Row];

        // Put the fore row's parts behind the other row's (moved straight along the ship), then ask the list to follow.
        double dx = aft.X - fore.X - 0.5;
        foreach (var n in Enumerable.Range(0, row.count))
        {
            var slot = design.Layout!.Find(ShipFactory.SlotIdFor(design.Components, fore.Row, n))!;
            design.PinSlot(slot.SlotId, slot.RectM.Centre.X + dx, slot.RectM.Centre.Y, slot.RotationDeg);
        }
        var plan = design.Layout!;
        Assert.That(ShipDesignLayout.ReorderRowByPlan(design, id, Data), Is.True);
        Assert.That(design.Components.IndexOf(row), Is.GreaterThan(design.Components.IndexOf(aftItem)), "its row now comes after the row it passed");
        Assert.That(design.Layout, Is.SameAs(plan), "the plan is untouched");
        Assert.That(design.Layout!.Find(id), Is.Not.Null, "and its id still names it");
        Assert.That(ShipDesignLayout.ReorderRowByPlan(design, id, Data), Is.False, "asked again, nothing to do");
    }
}
