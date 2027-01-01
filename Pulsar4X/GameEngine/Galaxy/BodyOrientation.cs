using System;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Galaxy
{
    /// <summary>
    /// A body's turn in its system at a game time, by the convention the map's globe draws (<see cref="BodySpin"/>): the pole's
    /// lean from the body's orbit, the spin from the local clock and the star's direction. The engine reads a colony's place on
    /// its turning body from here (map-zoom item 9), so a strike or a landing at a site lands where the map's marker is.
    /// Nothing here is stored: it is worked out from the body's day length, axial tilt and orbit, and the star's position.
    /// </summary>
    public static class BodyOrientation
    {
        /// <summary>The direction the body's north pole leans toward, radians in the map plane: away from its parent at the
        /// calendar's northern winter solstice (<see cref="BodySpin.NorthernWinterSolstice"/>), so its seasons follow the calendar;
        /// +X with no orbit.</summary>
        public static double PoleAzimuth(Entity body)
        {
            if (body.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.SemiMajorAxis > 0 && orbit.Eccentricity < 1)
            {
                if (orbit._cachedPoleAzimuth is { } cached)
                    return cached;
                var p = orbit.GetPosition(BodySpin.NorthernWinterSolstice);
                double az = double.IsFinite(p.X) && double.IsFinite(p.Y) && (p.X != 0 || p.Y != 0)
                    ? Math.Atan2(p.Y, p.X)
                    : 0;
                orbit._cachedPoleAzimuth = az;
                return az;
            }
            return 0;
        }

        /// <summary>The unit direction (system frame) from <paramref name="body"/> to the nearest star in its system; zero when
        /// there is none (or the body is that star).</summary>
        public static Vector3 StarDirection(Entity body) => StarDirection(body, null);

        /// <summary>The unit direction from <paramref name="body"/> to the nearest star at <paramref name="when"/> (both where they
        /// will be then; now when null).</summary>
        public static Vector3 StarDirection(Entity body, DateTime? when)
        {
            if (body.Manager == null || !body.TryGetDataBlob<PositionDB>(out var pos))
                return Vector3.Zero;
            var at = when is { } t && t != body.StarSysDateTime ? AbsoluteAt(body, t) : pos.AbsolutePosition;
            Vector3 best = Vector3.Zero;
            double bestD = double.MaxValue;
            // A black hole gives no daylight: it counts only when there is no other star.
            var stars = body.Manager.GetAllEntitiesWithDataBlob<StarInfoDB>();
            bool anyShining = false;
            foreach (var s in stars)
                if (s.TryGetDataBlob<StarInfoDB>(out var info) && info.SpectralType != SpectralType.BH) { anyShining = true; break; }
            foreach (var star in stars)
            {
                if (anyShining && !(star.TryGetDataBlob<StarInfoDB>(out var info) && info.SpectralType != SpectralType.BH))
                    continue;
                if (star.Id == body.Id || !star.TryGetDataBlob<PositionDB>(out var sp))
                    continue;
                var d = (when is { } t2 && t2 != star.StarSysDateTime ? AbsoluteAt(star, t2) : sp.AbsolutePosition) - at;
                double l = d.Length();
                if (l > 0 && l < bestD)
                {
                    bestD = l;
                    best = d / l;
                }
            }
            return best;
        }

        static Vector3 AbsoluteAt(Entity e, DateTime t)
        {
            var p = MoveMath.GetAbsoluteFuturePosition(e, t);
            return new Vector3(p.X, p.Y, 0);
        }

        /// <summary>The body's spin (radians) at <paramref name="at"/> (<see cref="BodySpin.SpinAt"/>); 0 with no day length.</summary>
        public static double Spin(Entity body, DateTime at)
        {
            if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var info) || !(info.LengthOfDay.TotalSeconds > 0))
                return 0;
            var star = StarDirection(body, at);
            return BodySpin.SpinAt(at, info.LengthOfDay.TotalSeconds, Obliquity(body), PoleAzimuth(body), star.X, star.Y, star.Z);
        }

        /// <summary>The body's axial tilt, radians (0 when it has none).</summary>
        public static double Obliquity(Entity body)
            => body.TryGetDataBlob<SystemBodyInfoDB>(out var info) ? info.AxialTilt * Math.PI / 180 : 0;

        /// <summary>The system-frame unit vector from <paramref name="body"/>'s centre to a site at <paramref name="latitudeDeg"/>,
        /// <paramref name="longitudeDeg"/> at <paramref name="at"/>, the surface turned by the spin.</summary>
        public static Vector3 SiteUp(Entity body, double latitudeDeg, double longitudeDeg, DateTime at)
        {
            return TurnAt(body, at).SiteUp(latitudeDeg, longitudeDeg);
        }

        /// <summary>How a body is turned at one time, for placing several sites on it.</summary>
        public readonly record struct Turn(double Spin, double Obliquity, double PoleAzimuth)
        {
            public Vector3 SiteUp(double latitudeDeg, double longitudeDeg)
            {
                var (x, y, z) = BodySpin.SiteDirection(latitudeDeg, longitudeDeg, Spin, Obliquity, PoleAzimuth);
                return new Vector3(x, y, z);
            }
        }

        public static Turn TurnAt(Entity body, DateTime at)
        {
            double obliquity = Obliquity(body), azimuth = PoleAzimuth(body), spin = 0;
            if (body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && info.LengthOfDay.TotalSeconds > 0)
            {
                var star = StarDirection(body, at);
                spin = BodySpin.SpinAt(at, info.LengthOfDay.TotalSeconds, obliquity, azimuth, star.X, star.Y, star.Z);
            }
            return new Turn(spin, obliquity, azimuth);
        }

        /// <summary>The inverse of <see cref="SiteUp"/>: the system-frame direction <paramref name="up"/> from the centre of
        /// <paramref name="body"/> as a direction on its turned surface at <paramref name="at"/> (the frame its generated surface is sampled in).</summary>
        public static Vector3 SurfaceUp(Entity body, Vector3 up, DateTime at)
        {
            var (x, y, z) = BodySpin.SystemToBody(up.X, up.Y, up.Z, Spin(body, at), Obliquity(body), PoleAzimuth(body));
            return new Vector3(x, y, z);
        }

        /// <summary>The system-frame spin axis (north) of <paramref name="body"/>.</summary>
        public static Vector3 Pole(Entity body)
        {
            var (x, y, z) = BodySpin.Pole(Obliquity(body), PoleAzimuth(body));
            return new Vector3(x, y, z);
        }

        /// <summary>The body's spin rate, radians a second (prograde about its <see cref="Pole"/>); 0 with no day length.</summary>
        public static double SpinRate(Entity body)
            => body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && info.LengthOfDay.TotalSeconds > 0 ? 2 * Math.PI / info.LengthOfDay.TotalSeconds : 0;

        /// <summary>
        /// The body's inertial spin at <paramref name="at"/>, along its pole, radians a second: how fast a site's system-frame
        /// direction turns (<see cref="SiteUp"/>). The spin is locked to the star, so this is the sidereal rate, faster than
        /// <see cref="SpinRate"/> (the solar-day rate) by the body's orbital motion. Zero when the body does not turn, or has no
        /// star to lock to.
        /// </summary>
        public static Vector3 InertialSpin(Entity body, DateTime at)
            => InertialSpin(body, at, TurnAt(body, at));

        /// <summary>Same as <see cref="InertialSpin(Entity, DateTime)"/>, reusing a <see cref="Turn"/> already computed for
        /// <paramref name="body"/> at <paramref name="at"/>.</summary>
        public static Vector3 InertialSpin(Entity body, DateTime at, Turn turn)
        {
            if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var info) || !(info.LengthOfDay.TotalSeconds > 0))
                return Vector3.Zero;
            const double dt = 60;
            double s0 = turn.Spin;
            var star1 = StarDirection(body, at.AddSeconds(dt));
            double s1 = BodySpin.SpinAt(at.AddSeconds(dt), info.LengthOfDay.TotalSeconds, turn.Obliquity, turn.PoleAzimuth, star1.X, star1.Y, star1.Z);
            if (s0 == 0 && s1 == 0)
                return Vector3.Zero;
            var (px, py, pz) = BodySpin.Pole(turn.Obliquity, turn.PoleAzimuth);
            var pole = new Vector3(px, py, pz);
            double rate = Math.IEEERemainder(s1 - s0, 2 * Math.PI) / dt;
            if (!double.IsFinite(rate))
                return pole * (2 * Math.PI / info.LengthOfDay.TotalSeconds);
            return pole * rate;
        }
    }
}
