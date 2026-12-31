using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Tests;

/// <summary>Hand-made colony layouts for the tests of the map's close-up, given what the engine sends with a real one.</summary>
internal static class ColonyTestViews
{
    /// <summary>Each lot with a solid for each of its zones: round for a disc (a dome for one called so), a tower for a bell, else a box; as high as
    /// <paramref name="heights"/> says by lot and zone, or as the lot.</summary>
    public static ColonyLayoutView WithModels(this ColonyLayoutView view, Func<int, int, (double Lo, double Hi)>? heights = null)
        => view with
        {
            Lots = view.Lots.Select((lot, l) => lot with
            {
                Solids = lot.Zones.Select((zone, z) =>
                {
                    var (lo, hi) = heights?.Invoke(l, z) ?? (0, lot.HeightM);
                    string form = zone.Op switch { "disc" when zone.Id.Contains("dome") => "Dome", "disc" => "Cylinder", "bell" => "Tower", _ => "Box" };
                    return new ColonySolidView(z, form, zone.MinX, zone.MinY, lo, zone.MaxX, zone.MaxY, hi);
                }).ToList(),
            }).ToList(),
        };

    /// <summary>With every copy of its facilities on a plot of its own where the strip has it, by no street.</summary>
    public static ColonyLayoutView WithPlots(this ColonyLayoutView view) => view with
    {
        Saved = new ColonySavedLayoutView(1, view.Lots.SelectMany((lot, l) => lot.Cells.Select((cell, c) => new ColonyPlotView($"plot-{l}-{c}", "Built", lot.Kind, null, $"i-{l}-{c}", lot.DesignId,
            new ColonyPointView(cell.CentreX, cell.CentreY), lot.CellLengthM + 2, lot.CellWidthM + 2, 0, new ColonyPointView(cell.CentreX, cell.CentreY), lot.CellLengthM, lot.CellWidthM))).ToList(),
            new List<ColonyWayView>(), new List<ColonyWaterLineView>(), new List<ColonyOutlineView>()),
    };
}
