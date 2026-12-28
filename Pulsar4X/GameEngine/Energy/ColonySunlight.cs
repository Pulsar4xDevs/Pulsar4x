using System;
using System.Collections.Generic;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;

namespace Pulsar4X.Energy
{
    /// <summary>
    /// Day and night at a colony's site, for its solar farms (solar day/night, 23 Dec 2026). The sun's height comes from the
    /// colony's place on its turning body by the convention the map and the engine share (<see cref="BodySpin"/>,
    /// <see cref="BodyOrientation"/>): the body's day length is its solar day, longitude 0 has the star overhead at 12:00 of
    /// each day, and the pole's lean (axial tilt) sets the star's declination, so seasons and polar days come with it.
    /// <para>The cosine of the star's zenith angle at a site at latitude φ is sin φ sin δ + cos φ cos δ cos H, with δ the
    /// star's declination in the body frame (taken at the middle of the window: it moves with the seasons, slowly next to a
    /// day) and H the hour angle, which turns once a day. The sun is up while that is above 0, so a day of the window has
    /// sunrise and sunset at H = ∓acos(-tan φ tan δ).</para>
    /// <para>The farms are sun-tracking: they give their full output (the star's light at the site after the air) while the
    /// sun is up and nothing while it is down. Over a day that averages the share of the day the sun is up, about a half in
    /// the colony band (±20°), the half-day average the colony model used before.</para>
    /// <para>A body with no day length does not turn (<see cref="BodyOrientation.Spin"/> is 0): its site sees the star or
    /// not by where the star is in the middle of the window.</para>
    /// </summary>
    public static class ColonySunlight
    {
        /// <summary>
        /// Most day and night segments one window is cut into. A faster spin than that over the window (more than half as many
        /// days as this) is taken as one segment at its average sun.
        /// </summary>
        public const int MaxSegments = 1000;

        /// <summary>One stretch of a window: its length, s, and the share of the farms' full output it gets, 0..1 (1 by day,
        /// 0 by night, between only for a spin too fast to cut up).</summary>
        public readonly record struct Segment(double Seconds, double Sun);

        /// <summary>
        /// The sun at a colony over a window: whether it is up at the start, the share of the window it is up (the farms'
        /// average output over full output), the day and night segments in order, and when it next rises or sets (null when it
        /// neither rises nor sets: a polar day or night, a body with no day length, or no star).
        /// </summary>
        public sealed record Window(bool UpNow, double SunlitShare, IReadOnlyList<Segment> Segments, DateTime? NextChange);

        /// <summary>
        /// Day and night at <paramref name="colony"/> on <paramref name="body"/> from <paramref name="start"/> for
        /// <paramref name="seconds"/>. A colony with no site counts as on the equator at longitude 0. No star: always night.
        /// </summary>
        public static Window At(Entity colony, Entity body, DateTime start, double seconds)
        {
            seconds = Math.Max(0, seconds);
            double lat = 0, lon = 0;
            if (colony.TryGetDataBlob<ColonyInfoDB>(out var info))
            {
                lat = info.SiteLatitudeDeg ?? 0;
                lon = info.SiteLongitudeDeg ?? 0;
            }
            var mid = start + TimeSpan.FromSeconds(seconds / 2);
            var star = body == null ? Vector3.Zero : BodyOrientation.StarDirection(body, mid);
            if (star.Length() == 0)
                return new Window(false, 0, new[] { new Segment(seconds, 0) }, null);

            double day = body.TryGetDataBlob<SystemBodyInfoDB>(out var bodyInfo) ? bodyInfo.LengthOfDay.TotalSeconds : 0;
            if (!(day > 0))
            {
                bool up = Vector3.Dot(BodyOrientation.SiteUp(body, lat, lon, mid), star) > 0;
                return new Window(up, up ? 1 : 0, new[] { new Segment(seconds, up ? 1 : 0) }, null);
            }

            // The star's declination in the body frame (the body before its spin, so the star's latitude).
            var (_, _, qz) = BodySpin.SystemToBody(star.X, star.Y, star.Z, 0, BodyOrientation.Obliquity(body), BodyOrientation.PoleAzimuth(body));
            double dec = Math.Asin(Math.Clamp(qz, -1, 1));
            double phi = lat * Math.PI / 180;
            // Sun up while cos H > c.
            double c = -Math.Tan(phi) * Math.Tan(dec);
            if (c <= -1 || c >= 1)
            {
                bool up = c <= -1;
                return new Window(up, up ? 1 : 0, new[] { new Segment(seconds, up ? 1 : 0) }, null);
            }
            double h0 = Math.Acos(c);
            double secondsPerRadian = day / (2 * Math.PI);
            double dayLength = 2 * h0 * secondsPerRadian;
            double nightLength = (2 * Math.PI - 2 * h0) * secondsPerRadian;

            // Hour angle at the start, -π..π: the site's longitude less the star's (BodySpin.SubStellarLongitude).
            double h = Math.IEEERemainder(lon * Math.PI / 180 - BodySpin.SubStellarLongitude(start, day), 2 * Math.PI);
            bool upNow = h > -h0 && h < h0;
            // Seconds to the first sunset (by day) or sunrise (by night).
            double first = upNow
                ? (h0 - h) * secondsPerRadian
                : (h >= h0 ? 2 * Math.PI - h0 - h : -h0 - h) * secondsPerRadian;
            var next = start + TimeSpan.FromSeconds(first);

            if (seconds / day > MaxSegments / 2.0)
            {
                double share = 2 * h0 / (2 * Math.PI);
                return new Window(upNow, share, new[] { new Segment(seconds, share) }, next);
            }

            var segments = new List<Segment>();
            double lit = 0, at = 0, length = first;
            bool sun = upNow;
            while (at < seconds)
            {
                double s = Math.Min(length, seconds - at);
                if (s > 0)
                {
                    segments.Add(new Segment(s, sun ? 1 : 0));
                    if (sun)
                        lit += s;
                }
                at += s;
                sun = !sun;
                length = sun ? dayLength : nightLength;
            }
            if (segments.Count == 0)
                segments.Add(new Segment(seconds, upNow ? 1 : 0));
            return new Window(upNow, seconds > 0 ? lit / seconds : (upNow ? 1 : 0), segments, next);
        }
    }
}
