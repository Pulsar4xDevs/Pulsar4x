using System;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// What the tilted (3D) system map leaves out when zoomed in: far objects, and labels hidden behind a nearer planet's disc.
    /// Tilted, the view has perspective, so everything far behind the camera's point is squeezed onto the horizon line, where
    /// distant asteroids and outer planets, their labels and their group markers pile up over the planet being looked at.
    /// Seen from straight down (no tilt) nothing is left out. Pure: no ImGui, SDL or camera state, so it can be tested.
    /// </summary>
    public static class MapDistanceCull
    {
        /// <summary>The tilt (radians) above which the map is drawn tilted and culls; the same as the map's depth-order draw.</summary>
        public const double MinTiltRad = 1e-4;

        /// <summary>How far from the camera's point things are kept, in window heights (metres the window shows top to bottom).
        /// At 20 heights (about 23 eye distances) a thing is drawn at under a twentieth of its size near the horizon line.</summary>
        public const double ViewHeightsKept = 20;

        /// <summary>The least distance kept, metres: 2 million km, a bit past Earth's Hill sphere, so a planet's moons and the
        /// ships near it stay however far the camera is zoomed in on a ship.</summary>
        public const double MinKeepRadius_m = 2e9;

        /// <summary>Whether culling applies at this tilt: only when the map is tilted.</summary>
        public static bool Active(double tiltRad) => tiltRad > MinTiltRad;

        /// <summary>The metres the window shows top to bottom at <paramref name="zoomLevel"/> pixels per AU.</summary>
        public static double ViewHeight_m(double zoomLevel, double viewHeightPx)
            => zoomLevel > 0 ? viewHeightPx / zoomLevel * Orbital.UniversalConstants.Units.MetersPerAu : double.PositiveInfinity;

        /// <summary>
        /// How far round the camera's point the pinned object's neighbourhood reaches, metres: its own sphere of influence (a
        /// pinned planet's moons), and when it orbits a planet or moon (not a star), the distance from the camera's point to that
        /// parent plus the parent's sphere of influence (the parent's other moons and ships). 0 for either when unknown.
        /// </summary>
        public static double LocalRadius_m(double pinnedSoi_m, double parentDistance_m, double parentSoi_m)
            => Math.Max(Math.Max(pinnedSoi_m, 0), parentSoi_m > 0 ? parentDistance_m + parentSoi_m : 0);

        /// <summary>
        /// The distance from the camera's point within which things are kept, metres: <see cref="ViewHeightsKept"/> window heights,
        /// and never less than <see cref="MinKeepRadius_m"/> or the pinned object's <paramref name="localRadius_m"/>.
        /// </summary>
        public static double KeepRadius_m(double zoomLevel, double viewHeightPx, double localRadius_m)
            => Math.Max(Math.Max(ViewHeightsKept * ViewHeight_m(zoomLevel, viewHeightPx), MinKeepRadius_m), localRadius_m);

        /// <summary>Whether a thing <paramref name="distance_m"/> from the camera's point is left out: tilted and past the keep
        /// radius.</summary>
        public static bool IsCulled(double distance_m, double tiltRad, double keepRadius_m)
            => Active(tiltRad) && distance_m > keepRadius_m;

        /// <summary>
        /// Whether a label's anchor at screen (<paramref name="x"/>, <paramref name="y"/>) and view depth <paramref name="depth"/>
        /// (Camera.ViewDepth: larger is nearer) is hidden by a sphere drawn as a disc at (<paramref name="cx"/>, <paramref name="cy"/>)
        /// of radius <paramref name="radiusPx"/>, view depth <paramref name="discDepth"/>: it falls inside the disc and lies behind
        /// the sphere's centre. That is the map's draw order (a point outside a sphere is in front of it exactly when its depth is
        /// above the centre's), so a label is hidden exactly where its icon is covered.
        /// </summary>
        public static bool HiddenBehindDisc(double x, double y, double depth, double cx, double cy, double radiusPx, double discDepth)
        {
            if (!(radiusPx > 0) || depth >= discDepth)
                return false;
            double dx = x - cx, dy = y - cy;
            return dx * dx + dy * dy < radiusPx * radiusPx;
        }
    }
}
