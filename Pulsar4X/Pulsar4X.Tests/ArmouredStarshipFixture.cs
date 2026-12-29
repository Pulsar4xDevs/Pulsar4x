using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// The armoured Early Tech Starship these hull and layout tests were written on: before the 30 Dec starter redesign it had a
/// 1000 m³ tank, three Raptors, Crew Bunk 7 and 1, and 13 of stainless armour. Built here from the same stock parts so the
/// tests keep the hull they measure.
/// </summary>
static class ArmouredStarshipFixture
{
    static readonly (string Id, int Count)[] Parts =
    {
        ("default-design-passive-sensor-s50", 1), ("default-design-Cockpit", 1), ("default-design-crew-quarters-7", 1),
        ("default-design-crew-quarters-1", 1), ("default-design-geo-surveyor-early", 1), ("default-design-fuel-tank-1000", 1),
        ("default-design-battery-2t", 1), ("default-design_solarpanel-half", 2), ("default-design-raptor", 3),
    };

    public static ShipDesign Create(FactionInfoDB early)
    {
        var parts = new List<(ComponentDesign design, int count)>();
        foreach (var (id, count) in Parts)
            parts.Add((early.ComponentDesigns[id], count));
        var design = new ShipDesign(early, "Starship", parts, (early.Data.Armor["stainless-steel-armor"], 13f));
        ShipDesignLayout.OrderRowsByStyle(design, ShipDesignLayout.DataFor(early));
        design.Layout = null;
        design.Recalculate(early);
        return design;
    }
}
