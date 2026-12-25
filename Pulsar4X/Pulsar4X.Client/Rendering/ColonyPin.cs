using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>A colony's site as it is now: its body's centre, world metres, the body's radius, and the ground's up there (a unit
    /// vector in the world).</summary>
    public readonly record struct SurfaceSite(Vector3 BodyCentreM, double RadiusM, Vector3 Up);

    /// <summary>
    /// Colony ground patch 1223: the camera pinned to a colony. The colony is pinned like a ship (<see cref="Camera.PinToEntity"/>, the
    /// entity card's pin, Zoom to this); each frame the map puts the camera's point where the colony's site is drawn
    /// (<see cref="CameraPoint"/>, through <see cref="Camera.PlaceAt"/>), so the site stays in the middle of the screen while the body
    /// turns and goes round its orbit. The view tilts once the body is a sphere on screen (its render distance,
    /// <see cref="MapZoomTo.RenderZoomFor"/>) and a right drag turns it, as for a ship; zoom goes down to the camera's cap (about
    /// 20 px a metre), where the colony's ground patch fills the window (<see cref="ColonyGroundPatch"/>).
    /// <para>While pinned to a colony the view is orthographic (<see cref="Camera.PinnedOnSurface"/>): the camera's point is up to a
    /// body radius from the body's centre in the map plane, and the eye of the tilted perspective view, a few hundred metres off at
    /// building scale, would otherwise blow the planet up or put it behind the eye. The planet itself is always drawn
    /// orthographically, so the colony and its ground stay together. A pan or a zoom about the mouse is undone the next frame: the
    /// colony stays in the middle (unpin to look about), unless the player took over on the way there (<see cref="Camera.CancelTransition"/>).</para>
    /// </summary>
    public static class ColonyPin
    {
        /// <summary>The site of the colony <paramref name="colony"/> and the body it is on, or null when it has none.</summary>
        public static (int BodyId, double LatDeg, double LonDeg)? Site(EntitySnapshot? colony)
            => colony?.GetView<ColonyView>() is { PlanetEntityId: { } body, SiteLatitudeDeg: { } lat, SiteLongitudeDeg: { } lon }
                ? (body, lat, lon)
                : null;

        /// <summary>
        /// Where to put the camera's point (map plane, world metres) to have the point <paramref name="eastM"/>, <paramref name="northM"/>,
        /// <paramref name="upM"/> of the site (<paramref name="frame"/>, in the view this frame) in the middle of the screen, on a body
        /// centred at <paramref name="bodyCentreM"/>: its offset from the centre as seen on screen, back onto the plane
        /// (<see cref="Camera.ScreenToPlane"/>; the same at any zoom, for the orthographic view).
        /// </summary>
        public static Vector3 CameraPoint(Camera camera, Vector3 bodyCentreM, in ColonySurfaceFrame frame,
            double eastM = 0, double northM = 0, double upM = 0)
        {
            var at = frame.OffsetM(eastM, northM, upM);
            var (x, y) = camera.ScreenToPlane(at.X, -at.Y);
            return new Vector3(bodyCentreM.X + x, bodyCentreM.Y + y, bodyCentreM.Z);
        }

        /// <summary>Where to put the camera's point to have the site <paramref name="site"/> itself in the middle of the screen.</summary>
        public static Vector3 CameraPoint(Camera camera, in SurfaceSite site)
        {
            var (vx, vy, _) = MapFrames.WorldToView(site.Up.X, site.Up.Y, site.Up.Z, camera.TiltRad, camera.Azimuth);
            var (x, y) = camera.ScreenToPlane(vx * site.RadiusM, -vy * site.RadiusM);
            return new Vector3(site.BodyCentreM.X + x, site.BodyCentreM.Y + y, site.BodyCentreM.Z);
        }
    }
}
