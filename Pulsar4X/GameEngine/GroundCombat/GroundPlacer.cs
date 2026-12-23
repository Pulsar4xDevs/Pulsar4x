using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>A selected component where it was placed. The n-th of its kind in the design has slot id "&lt;component&gt;.&lt;n&gt;", from 1.</summary>
public sealed record PlacedComponent(string SlotId, GroundComponentBlueprint Component, string BayId, Vec3d CentreM);

/// <summary>
/// Places a vehicle's selected components in its hull. All of the placement rules are here:
/// <list type="number">
/// <item>Components are placed in the order they were selected, each at its real size, never turned or shrunk.</item>
/// <item>A component goes in the first bay of the hull, in the hull's own order, that accepts its kind and still has room.</item>
/// <item>A bay fills from its front, bottom layer first: side by side across the bay, then the next row behind, then the next layer up.
/// Each row stands centred across the bay.</item>
/// <item>A component no bay has room for is an error that names it: the design does not fit.</item>
/// </list>
/// The hull's bays are data, so a new vehicle needs no code. A later designer can offer a manual position by placing before this does.
/// </summary>
public static class GroundPlacer
{
    /// <summary>How far filling a bay has got, metres from its front, left and bottom.</summary>
    sealed class Fill
    {
        public required GroundBayBlueprint Bay;
        public double X, Y, Z;
        public double RowLength, LayerHeight;
        /// <summary>What stands in the row being filled, with where across the bay each starts.</summary>
        public List<(string SlotId, GroundComponentBlueprint Component, double Y)> Row = new();
    }

    /// <summary>Places <paramref name="components"/> (none of them the hull) in <paramref name="hull"/>, in the same order.</summary>
    /// <exception cref="ArgumentException">One does not fit.</exception>
    public static List<PlacedComponent> Place(GroundHullBlueprint hull, IReadOnlyList<GroundComponentBlueprint> components)
    {
        var fills = hull.Bays.Select(b => new Fill { Bay = b }).ToList();
        var placed = new List<PlacedComponent>();
        var count = new Dictionary<string, int>();
        foreach (var component in components)
        {
            int n = count[component.UniqueID] = count.GetValueOrDefault(component.UniqueID) + 1;
            string slotId = component.UniqueID + "." + n;
            if (!fills.Any(f => f.Bay.Accepts.Contains(component.Kind) && TryAdd(f, slotId, component, placed)))
                throw new ArgumentException($"{component.Name} ({slotId}) does not fit: no bay that takes {component.Kind} has room for it");
        }
        foreach (var fill in fills)
            EndRow(fill, placed);
        var order = components.Select((c, i) => (c, i)).GroupBy(x => x.c.UniqueID).SelectMany(g => g.Select((x, n) => (Id: g.Key + "." + (n + 1), x.i)))
            .ToDictionary(x => x.Id, x => x.i);
        return placed.OrderBy(p => order[p.SlotId]).ToList();
    }

    static bool TryAdd(Fill f, string slotId, GroundComponentBlueprint c, List<PlacedComponent> placed)
    {
        const double slack = 1e-9;
        double length = c.SizeM[0], width = c.SizeM[1], height = c.SizeM[2];
        double[] room = f.Bay.SizeM;
        bool Fits(double x, double y, double z) => x + length <= room[0] + slack && y + width <= room[1] + slack && z + height <= room[2] + slack;

        bool sameRow = Fits(f.X, f.Y, f.Z);
        bool nextRow = !sameRow && Fits(f.X + f.RowLength, 0, f.Z);
        if (!sameRow && !nextRow && !Fits(0, 0, f.Z + f.LayerHeight))
            return false;
        if (!sameRow)
        {
            EndRow(f, placed);
            if (nextRow)
                f.X += f.RowLength;
            else
                (f.X, f.Z, f.LayerHeight) = (0, f.Z + f.LayerHeight, 0);
            (f.Y, f.RowLength) = (0, 0);
        }
        f.Row.Add((slotId, c, f.Y));
        f.Y += width;
        f.RowLength = Math.Max(f.RowLength, length);
        f.LayerHeight = Math.Max(f.LayerHeight, height);
        return true;
    }

    /// <summary>The row is full: its parts get their places, centred across the bay.</summary>
    static void EndRow(Fill f, List<PlacedComponent> placed)
    {
        double[] centre = f.Bay.CentreM, room = f.Bay.SizeM;
        foreach (var (slotId, c, y) in f.Row)
            placed.Add(new PlacedComponent(slotId, c, f.Bay.Id, new Vec3d(
                centre[0] + room[0] / 2 - f.X - c.SizeM[0] / 2,
                centre[1] + f.Y / 2 - y - c.SizeM[1] / 2,
                centre[2] - room[2] / 2 + f.Z + c.SizeM[2] / 2)));
        f.Row.Clear();
    }
}
