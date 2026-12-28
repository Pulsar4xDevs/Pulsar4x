using System;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Colony ground patch 1223: the ground frame of a colony on its turning body. Local site frame, metres: +X east, +Y north, +Z up
    /// (the surface normal), the origin on the ground at the colony's site (<see cref="ColonyView.SiteLatitudeDeg"/>,
    /// <see cref="ColonyView.SiteLongitudeDeg"/>), which is the middle of its layout (<see cref="ColonyLayoutView"/>, the same axes).
    /// <para><see cref="Up"/>, <see cref="East"/> and <see cref="North"/> are unit vectors in whichever frame the frame was made in:
    /// <see cref="InWorld"/> gives the system (world) frame (the map's X and Y, Z out of the map; <see cref="BodySpin"/>'s
    /// convention), <see cref="InView"/> the view frame the planet is drawn in (X right, Y up the screen, Z toward the viewer;
    /// <see cref="MapFrames.BodyAxesInView"/>). Either way <see cref="OffsetM(double, double, double)"/> is a point of the site from
    /// the body's centre, metres, and <see cref="InRadii"/> the same in body radii (the planet view frame of
    /// <see cref="PlanetFrame"/> and <see cref="PlanetaryTraffic"/>).</para>
    /// </summary>
    public readonly record struct ColonySurfaceFrame(Vector3 Up, Vector3 East, Vector3 North, double RadiusM)
    {
        /// <summary>The frame of a site at <paramref name="latDeg"/>, <paramref name="lonDeg"/> on a body of <paramref name="radiusM"/>
        /// turned by <paramref name="spin"/>, <paramref name="axialTilt"/> and <paramref name="poleAzimuth"/> (radians; see
        /// <see cref="BodySpin.BodyToSystem"/>), in the system (world) frame.</summary>
        public static ColonySurfaceFrame InWorld(double latDeg, double lonDeg, double spin, double axialTilt, double poleAzimuth, double radiusM)
        {
            Vector3 Turn((double x, double y, double z) b)
            {
                var (x, y, z) = BodySpin.BodyToSystem(b.x, b.y, b.z, spin, axialTilt, poleAzimuth);
                return new Vector3(x, y, z);
            }
            var (up, east, north) = BodyAxes(latDeg, lonDeg);
            return new ColonySurfaceFrame(Turn(up), Turn(east), Turn(north), radiusM);
        }

        /// <summary>The frame of a site at <paramref name="latDeg"/>, <paramref name="lonDeg"/> on a body of <paramref name="radiusM"/>
        /// whose axes are <paramref name="axes"/> in the view this frame (<see cref="SysBodyIcon.Frame"/>).</summary>
        public static ColonySurfaceFrame InView(BodyAxes axes, double latDeg, double lonDeg, double radiusM)
        {
            Vector3 Turn((double x, double y, double z) b)
            {
                var (x, y, z) = axes.ToView(b.x, b.y, b.z);
                return new Vector3(x, y, z);
            }
            var (up, east, north) = BodyAxes(latDeg, lonDeg);
            return new ColonySurfaceFrame(Turn(up), Turn(east), Turn(north), radiusM);
        }

        /// <summary>The site's up, east and north in the body frame (<see cref="BodySurface.ToUnit"/>: longitude 0 on +X, east toward +Y).
        /// East is defined at the poles too (the longitude's own east).</summary>
        static ((double, double, double) Up, (double, double, double) East, (double, double, double) North) BodyAxes(double latDeg, double lonDeg)
        {
            double lat = latDeg * Math.PI / 180, lon = lonDeg * Math.PI / 180;
            double cl = Math.Cos(lat), sl = Math.Sin(lat), co = Math.Cos(lon), so = Math.Sin(lon);
            return ((cl * co, cl * so, sl), (-so, co, 0), (-sl * co, -sl * so, cl));
        }

        /// <summary>A local direction (east, north, up) in this frame's space.</summary>
        public Vector3 Direction(double east, double north, double up) => East * east + North * north + Up * up;

        /// <summary>The point <paramref name="eastM"/>, <paramref name="northM"/>, <paramref name="upM"/> of the site, from the body's centre,
        /// metres. The site is on the tangent plane at the body's radius (a colony a few hundred metres across; the drawn patch bends
        /// its far corners down to the sphere, <see cref="ColonyPatchRenderer"/>).</summary>
        public Vector3 OffsetM(double eastM, double northM, double upM) => Up * (RadiusM + upM) + East * eastM + North * northM;

        /// <summary>The point of a pad anchor from the body's centre, metres (<see cref="OffsetM(double, double, double)"/>).</summary>
        public Vector3 OffsetM(ColonyPadAnchor pad) => OffsetM(pad.EastM, pad.NorthM, pad.UpM);

        /// <summary><see cref="OffsetM(double, double, double)"/> in body radii: in a view frame, the planet view frame point that
        /// <see cref="PlanetFrame.ToScreen"/> puts on screen and <see cref="PlanetaryTraffic"/> flies to.</summary>
        public Vector3 InRadii(double eastM, double northM, double upM)
            => RadiusM > 0 ? OffsetM(eastM, northM, upM) * (1.0 / RadiusM) : Up;

        /// <summary>The world (system frame) point of the pad: <paramref name="bodyCentreM"/> plus <see cref="OffsetM(ColonyPadAnchor)"/>,
        /// with the pad's surface normal (<see cref="Up"/>). For a frame made <see cref="InWorld"/>.</summary>
        public (Vector3 PositionM, Vector3 Normal) PadInWorld(Vector3 bodyCentreM, ColonyPadAnchor pad) => (bodyCentreM + OffsetM(pad), Up);
    }

    /// <summary>Where a <see cref="ColonyPadAnchor"/> came from.</summary>
    public enum ColonyPadSource
    {
        /// <summary>A Spaceport's landing pad zone (a zone of a <c>spaceport</c> lot whose id has "pad" in it).</summary>
        SpaceportPad,
        /// <summary>A Spaceport with no pad zone: the middle of its first cell, on its roof.</summary>
        SpaceportCell,
        /// <summary>No Spaceport: the middle of the layout, on the ground (where the colony's site is).</summary>
        SiteCentre,
    }

    /// <summary>
    /// Colony ground patch 1223: where shuttles launch and land at a colony, in its local site frame (metres, +X east, +Y north, +Z up
    /// from the ground; <see cref="ColonySurfaceFrame"/>). The pad's surface normal is local +Z (the site's up) in every case.
    /// <para>Which: the first <c>spaceport</c> lot of the layout (lots in layout order), its first cell, its first zone with "pad" in its
    /// id, at that zone's middle and on its top (<see cref="ColonyPadSource.SpaceportPad"/>). A Spaceport with no pad zone gives its
    /// first cell's middle on its highest roof (<see cref="ColonyPadSource.SpaceportCell"/>). A colony with no Spaceport, or with no
    /// layout sent to us (a foreign colony), gives the site itself: (0, 0, 0) (<see cref="ColonyPadSource.SiteCentre"/>).</para>
    /// </summary>
    public readonly record struct ColonyPadAnchor(double EastM, double NorthM, double UpM, ColonyPadSource Source)
    {
        /// <summary>The fallback: the colony's site, on the ground.</summary>
        public static ColonyPadAnchor SiteCentre => new(0, 0, 0, ColonyPadSource.SiteCentre);
    }
}
