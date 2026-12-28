using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Planetary traffic 1222: the shared rules for what the map draws round a planet sphere when cargo moves between a ship in orbit
    /// and a colony on the ground: drop pods coming down (<see cref="DropPodDescent"/>) and Spaceport launches going up
    /// (stitched shuttle flight 1223: the Spaceport's ferries, <see cref="SpaceportFerryFlight"/>). Visual only.
    /// <para>
    /// Everything is worked out in the planet's view frame (<see cref="PlanetFrame"/>): centred on the body, in body radii, X right,
    /// Y up the screen, Z toward the viewer, the same frame the sphere and its colony squares are drawn in
    /// (<see cref="MapFrames.BodyAxesInView"/>). A point is hidden when it is behind the planet's disc (<see cref="Hidden"/>).
    /// </para>
    /// <para>
    /// Zoom: nothing is drawn while the planet is under <see cref="MinBodyRadiusPx"/> of radius on screen, and it fades in up to
    /// <see cref="FullBodyRadiusPx"/>, so a zoomed-out system view stays clean. Zoomed in to the ship, past
    /// <see cref="HandOverBodyRadiusPx"/>, the ship-scale drawing of drop pods (<see cref="DropPodCapsule"/> out of the hatch) takes
    /// over in a crossfade up to <see cref="MaxBodyRadiusPx"/>, except on a pinned colony, where its drop pods stay drawn and come down
    /// on its pad (<see cref="DropPodVisibility"/>, <see cref="DropPodDescent.OnPad"/>). Spaceport ferries have no upper limit: they hand over by their own
    /// size on screen and the ship's model (<see cref="PlanetaryTrafficLayer.FerryModelShare"/>, <see cref="ShipIcon.FerryShipShare"/>),
    /// so they are drawn from the pad at building scale up to the ship.
    /// </para>
    /// </summary>
    public static class PlanetaryTraffic
    {
        /// <summary>Thinner air than this (atm) is no air to burn up in or to leave a contrail (the engine's
        /// <c>SurfaceLaunch.AtmosphereMin_atm</c>).</summary>
        public const double AtmosphereMinAtm = 0.001;

        /// <summary>Under this planet radius on screen (pixels) no planetary traffic is drawn or heard.</summary>
        public const double MinBodyRadiusPx = 20;

        /// <summary>From this planet radius on screen (pixels) planetary traffic is drawn fully.</summary>
        public const double FullBodyRadiusPx = 48;

        /// <summary>From this planet radius on screen (pixels) the ship-scale drawing starts fading in over the planetary one.</summary>
        public const double HandOverBodyRadiusPx = 150_000;

        /// <summary>At and past this planet radius on screen (pixels) only the ship-scale drawing is left.</summary>
        public const double MaxBodyRadiusPx = 2 * HandOverBodyRadiusPx;

        /// <summary>
        /// How strongly planetary traffic is drawn round a planet <paramref name="radiusPx"/> across on screen, 0..1: 0 under
        /// <see cref="MinBodyRadiusPx"/>, a smoothstep on the log of the radius up to <see cref="FullBodyRadiusPx"/>, 1 to
        /// <see cref="HandOverBodyRadiusPx"/>, then down to 0 at <see cref="MaxBodyRadiusPx"/>. NaN is 0.
        /// </summary>
        public static double Visibility(double radiusPx)
        {
            if (!(radiusPx > MinBodyRadiusPx) || radiusPx >= MaxBodyRadiusPx)
                return 0;
            if (radiusPx < FullBodyRadiusPx)
                return Smooth(Math.Log(radiusPx / MinBodyRadiusPx) / Math.Log(FullBodyRadiusPx / MinBodyRadiusPx));
            if (radiusPx <= HandOverBodyRadiusPx)
                return 1;
            return 1 - Smooth(Math.Log(radiusPx / HandOverBodyRadiusPx) / Math.Log(MaxBodyRadiusPx / HandOverBodyRadiusPx));
        }

        /// <summary>
        /// How strongly drop pods are drawn round a planet <paramref name="radiusPx"/> across on screen: <see cref="Visibility"/>, but
        /// with no upper limit when the camera is pinned to the drop's colony (<paramref name="colonyPinned"/>), so they still land at
        /// building scale (the Spaceport ferries have no upper limit either).
        /// </summary>
        public static double DropPodVisibility(double radiusPx, bool colonyPinned)
            => colonyPinned && radiusPx > HandOverBodyRadiusPx ? 1 : Visibility(radiusPx);

        /// <summary>
        /// How far a pinned colony's drop pods are drawn on its pad rather than on the planet (<see cref="DropPodDescent.OnPad"/>),
        /// 0..1: 0 up to <see cref="HandOverBodyRadiusPx"/>, rising to 1 at <see cref="MaxBodyRadiusPx"/> and staying there. NaN is 0.
        /// </summary>
        public static double DropPodPadShare(double radiusPx)
            => radiusPx > HandOverBodyRadiusPx ? 1 - Visibility(radiusPx) : 0;

        /// <summary>
        /// How strongly the ship-scale drawing (pods out of the hatch, Spaceport shuttles at the docks) is drawn with a planet
        /// <paramref name="radiusPx"/> across on screen: 0 up to <see cref="HandOverBodyRadiusPx"/>, rising to 1 at
        /// <see cref="MaxBodyRadiusPx"/>; 1 below <see cref="MinBodyRadiusPx"/> too, where no planetary traffic is drawn (a planet
        /// that small is far from the ship, which then draws as before). The two always add to at most 1 in the hand-over.
        /// </summary>
        public static double ShipScaleShare(double radiusPx)
        {
            if (!(radiusPx > MinBodyRadiusPx))
                return 1;
            if (radiusPx <= HandOverBodyRadiusPx)
                return 0;
            return 1 - Visibility(radiusPx);
        }

        /// <summary>True when a point (planet view frame, radii) is behind the planet's disc: inside the disc on screen and on the far
        /// side of the planet's centre. A point outside the disc, or in front of it, is seen.</summary>
        public static bool Hidden(Vector3 v) => v.X * v.X + v.Y * v.Y < 1 && v.Z < 0;

        /// <summary>How deep behind the disc's edge a point has faded out, radii (<see cref="Seen"/>).</summary>
        public const double LimbFade = 0.03;

        /// <summary>How much of a point (planet view frame, radii) is seen, 0..1: 1 where it is not <see cref="Hidden"/>, down to 0 over
        /// <see cref="LimbFade"/> behind the disc's edge, so what flies behind the planet fades out and does not pop.</summary>
        public static double Seen(Vector3 v) => v.Z < 0 ? Smooth((Math.Sqrt(v.X * v.X + v.Y * v.Y) - 1 + LimbFade) / LimbFade) : 1;

        /// <summary>
        /// A landing site <paramref name="site"/> (unit, any frame) moved across the ground by up to <paramref name="share"/> radii for
        /// pod <paramref name="pod"/> (<see cref="DropPodCapsule.Spread"/> picks the side and a second hash the reach), so a drop's pods
        /// come down a little apart, the same way each time. Stays unit length.
        /// </summary>
        public static Vector3 Scatter(Vector3 site, int pod, double share)
        {
            if (pod <= 0 || !(share > 0))
                return site;
            var (e1, e2) = Tangents(site);
            double angle = Math.PI * DropPodCapsule.Spread(pod);
            double golden = pod * 0.7548776662;
            double reach = share * (0.35 + 0.65 * (golden - Math.Floor(golden)));
            return Unit(site + (e1 * Math.Cos(angle) + e2 * Math.Sin(angle)) * reach, site);
        }

        /// <summary>Two unit vectors at right angles to unit <paramref name="n"/> and to each other.</summary>
        public static (Vector3 A, Vector3 B) Tangents(Vector3 n)
        {
            var helper = Math.Abs(n.Z) < 0.9 ? new Vector3(0, 0, 1) : new Vector3(1, 0, 0);
            var a = Unit(Vector3.Cross(helper, n), new Vector3(1, 0, 0));
            var b = Vector3.Cross(n, a);
            return (a, b);
        }

        internal static Vector3 Unit(Vector3 v, Vector3 fallback)
        {
            double l = v.Length();
            return l > 1e-12 && double.IsFinite(l) ? v * (1.0 / l) : fallback;
        }

        internal static double Smooth(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }
    }

    /// <summary>
    /// A planet as drawn this frame: its centre on screen (<see cref="CentreX"/>, <see cref="CentreY"/>, pixels), its radius on screen
    /// (<see cref="RadiusPx"/>) and its body axes in the view (<see cref="Axes"/>). Planet view frame points (radii) to screen. The planet
    /// itself is drawn orthographically; on a colony's ground close in what is about it is seen in perspective, from <see cref="Eye"/>
    /// (radii, <see cref="Camera.SurfaceEyeFrom"/>; none: orthographic).
    /// </summary>
    public readonly record struct PlanetFrame(double CentreX, double CentreY, double RadiusPx, BodyAxes Axes, SurfaceEye Eye = default)
    {
        /// <summary>A planet view frame point (radii) on screen, pixels (screen Y runs down), as <see cref="Eye"/> sees it.</summary>
        public Vector2 ToScreen(Vector3 v)
        {
            var (x, y) = Eye.Seen(v);
            return new(CentreX + x * RadiusPx, CentreY - y * RadiusPx);
        }

        /// <summary>The drawn size of something at planet view frame point <paramref name="v"/> over the planet's own scale there
        /// (<see cref="SurfaceEye.Scale"/>; 1 with no eye).</summary>
        public double ScaleAt(Vector3 v) => Eye.Scale(v.Z);

        /// <summary>Whether the point <paramref name="v"/> of the planet's ground (radii) is in sight: on the near half, or with an eye,
        /// over its horizon from there (<see cref="SurfaceEye.Faces"/>).</summary>
        public bool InSight(Vector3 v) => Eye.Faces(v, 1);

        /// <summary>A colony site at <paramref name="latDeg"/>, <paramref name="lonDeg"/> as a unit planet view frame direction.</summary>
        public Vector3 Site(double latDeg, double lonDeg)
        {
            var (bx, by, bz) = Api.Surfaces.BodySurface.ToUnit(latDeg, lonDeg);
            var (vx, vy, vz) = Axes.ToView(bx, by, bz);
            return new Vector3(vx, vy, vz);
        }

        /// <summary>
        /// Something drawn at screen point (<paramref name="screenX"/>, <paramref name="screenY"/>) with view depth
        /// <paramref name="depthM"/> above the planet centre's (metres), on a planet of <paramref name="radiusM"/>, in the planet view
        /// frame (radii). Taking the screen point keeps the far end on the ship's icon exactly, perspective and all: the inverse of
        /// <see cref="ToScreen"/> at that depth.
        /// </summary>
        public Vector3 FromScreen(double screenX, double screenY, double depthM, double radiusM)
        {
            if (!(RadiusPx > 0) || !(radiusM > 0))
                return new Vector3(0, 0, 0);
            double z = depthM / radiusM;
            var (x, y) = Eye.Unseen((screenX - CentreX) / RadiusPx, -(screenY - CentreY) / RadiusPx, z);
            return new Vector3(x, y, z);
        }
    }
}
