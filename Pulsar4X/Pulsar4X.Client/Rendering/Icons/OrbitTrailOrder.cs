using System;

namespace Pulsar4X.Client;

/// <summary>
/// Point and angle ordering for a fading orbit trail.
/// Icon point arrays are built counter-clockwise (increasing true anomaly).
/// The trail must walk the opposite way to the ship's motion so alpha fades
/// behind the ship, not ahead of it.
/// </summary>
public static class OrbitTrailOrder
{
    /// <summary>
    /// z of the 2D cross product r × v = rx*vy − ry*vx.
    /// Positive is counter-clockwise (prograde in the usual map frame);
    /// negative is clockwise (retrograde).
    /// </summary>
    public static double CrossZ(double rx, double ry, double vx, double vy)
        => rx * vy - ry * vx;

    /// <summary>
    /// Whether walking toward higher point-array indices trails behind the ship.
    /// A prograde ship (CrossZ &gt; 0) must walk decreasing indices; a retrograde
    /// ship walks increasing indices. A zero cross product (radial or stationary)
    /// falls back to decreasing, matching OrbitEllipseIcon and NewtonSimpleIcon.
    /// </summary>
    public static bool WalkIncreasingIndex(double rx, double ry, double vx, double vy)
        => CrossZ(rx, ry, vx, vy) < 0;

    /// <summary>
    /// Next index along a closed point array in the chosen direction.
    /// </summary>
    public static int StepIndex(int index, int pointCount, bool increasing)
    {
        if (pointCount <= 0)
            return 0;
        if (increasing)
            return index < pointCount - 1 ? index + 1 : 0;
        return index > 0 ? index - 1 : pointCount - 1;
    }

    /// <summary>
    /// Fills <paramref name="trailIndices"/> so [0] is the ship index and each
    /// later entry walks behind the velocity around a counter-clockwise point array.
    /// </summary>
    public static void FillTrailIndices(int[] trailIndices, int shipIndex, int pointCount, bool increasing)
    {
        if (trailIndices.Length == 0 || pointCount <= 0)
            return;
        int index = shipIndex;
        trailIndices[0] = shipIndex;
        for (int i = 1; i < trailIndices.Length; i++)
        {
            index = StepIndex(index, pointCount, increasing);
            trailIndices[i] = index;
        }
    }
}
