using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>A colony's site as it is now: its body's centre, world metres, and the ground's frame there
    /// (<see cref="ColonySurfaceFrame.InWorld"/>).</summary>
    public readonly record struct SurfaceSite(Vector3 BodyCentreM, ColonySurfaceFrame Frame)
    {
        public double RadiusM => Frame.RadiusM;
        public Vector3 Up => Frame.Up;
    }

    /// <summary>
    /// Colony ground patch 1223: the camera pinned to a colony. The colony is pinned like a ship (<see cref="Camera.PinToEntity"/>, the
    /// entity card's pin, Zoom to this); each frame the map puts the camera's point where the colony's site is drawn
    /// (<see cref="CameraPoint"/>, through <see cref="Camera.PlaceAt"/>), so the site stays in the middle of the screen while the body
    /// turns and goes round its orbit. The view tilts once the body is a sphere on screen (its render distance,
    /// <see cref="MapZoomTo.RenderZoomFor"/>) and a right drag turns it, as for a ship; zoom goes down to the camera's cap (about
    /// 20 px a metre), where the colony's ground patch fills the window (<see cref="ColonyGroundPatch"/>).
    /// <para>While pinned to a colony the map plane is orthographic (<see cref="Camera.PinnedOnSurface"/>): the camera's point is up to a
    /// body radius from the body's centre in the map plane, and the eye of the map's tilted perspective, a few hundred metres off at
    /// building scale, would otherwise blow the planet up or put it behind the eye. The planet itself is always drawn
    /// orthographically. The colony's ground and what stands on it are seen in true perspective close in, from an eye over the ground
    /// in the middle of the window (<see cref="Camera.SurfaceEyeFrom"/>), which sees that ground where the orthographic planet has it.
    /// Zoom to this stands its buildings upright on screen
    /// (<see cref="Camera.FacingOrbit"/>). A pan or a zoom about the mouse moves the camera over the ground, and it then keeps to that
    /// place on the ground as the body turns (<see cref="Camera.HoldSite"/>).</para>
    /// <para>The view turns with the ground: the colony holds still on screen while the body spins, and the sun, the shadows and the sky
    /// go round it. A right drag turns the view about the ground's up, and it is then held as the player left it. Seen from far out
    /// (the body well inside the window) the view stands still and the body turns under it; zoomed in again, the view goes back to the
    /// colony (<see cref="Camera.HoldSite"/>).</para>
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
        public static Vector3 CameraPoint(Camera camera, in SurfaceSite site) => CameraPoint(camera, site, Vector3.Zero);

        /// <summary>The same for the point <paramref name="localM"/> of the site's frame (metres east, north, up).</summary>
        public static Vector3 CameraPoint(Camera camera, in SurfaceSite site, Vector3 localM)
        {
            var at = site.Frame.OffsetM(localM.X, localM.Y, localM.Z);
            var (vx, vy, _) = MapFrames.WorldToView(at.X, at.Y, at.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
            // Exact as good as edge-on, which the view of a site passes through as the body turns: the guard for the mouse would throw it off screen.
            var (x, y) = camera.ScreenToPlane(vx, -vy, Camera.ExactScaleY);
            return new Vector3(site.BodyCentreM.X + x, site.BodyCentreM.Y + y, site.BodyCentreM.Z);
        }
    }
}
