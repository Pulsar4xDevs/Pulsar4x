using System;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships;

/// <summary>
/// Belt armour (item 75): which of a ship's two armour thicknesses a hull panel has. The one rule for the armour's mass, the damage
/// scene, the damage engines' hits and the 3D views.
/// </summary>
public static class ArmorFaces
{
    // A panel at exactly 45 degrees is top or bottom, whatever the rounding of its normal.
    static readonly double LeastVertical = Math.Sqrt(0.5) - 1e-9;

    /// <summary>
    /// True when a panel with this outward normal (ship frame, +Z dorsal; any length) faces within 45 degrees of straight up or down:
    /// top/bottom (dorsal or ventral) armour. Every other panel is side armour, the bow and stern caps too.
    /// </summary>
    public static bool IsTopOrBottom(Vec3d normal)
        => normal.Length > 0 && Math.Abs(normal.Z) >= LeastVertical * normal.Length;
}
