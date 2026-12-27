using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// An army as the globe and the flat map draw it: its way as points on the unit sphere in the body's own frame
    /// (<see cref="BodySurface.ToUnit"/>), close enough together that straight lines between them follow the ground. Made once for each answer
    /// of the server; between two of those it goes on along its way by the clock.
    /// </summary>
    internal sealed class ArmyTrack
    {
        /// <summary>The way has a point at least this often, radians: 2 degrees.</summary>
        public const double StepRad = 2 * Math.PI / 180;

        readonly Vector3[] _way;
        // How far along the way each point is, radians.
        readonly double[] _along;

        public GroundArmyView Army { get; }

        /// <summary>It has yet to muster before it goes: the way is a straight line to the goal, not the road it will take.</summary>
        public bool Planned { get; }

        /// <summary>It goes somewhere, now or later.</summary>
        public bool Goes => _way.Length > 1;

        public Vector3 Goal => _way[^1];

        public ArmyTrack(GroundArmyView army)
        {
            Army = army;
            var here = new GroundPlace(army.LatitudeDeg, army.LongitudeDeg);
            var goal = new GroundPlace(army.GoalLatitudeDeg, army.GoalLongitudeDeg);
            Planned = !army.Marching && army.Mission == GroundMission.Muster && goal != here;
            var corners = army.Route.Count > 1 ? army.Route : Planned ? new[] { here, goal } : new[] { here };

            var way = new List<Vector3> { Unit(corners[0]) };
            var along = new List<double> { 0 };
            for (int i = 1; i < corners.Count; i++)
            {
                Vector3 from = way[^1], to = Unit(corners[i]);
                double angle = SurfaceLines.Angle(from, to), start = along[^1];
                int steps = Math.Max(1, (int)Math.Ceiling(angle / StepRad));
                for (int k = 1; k <= steps; k++)
                {
                    way.Add(k == steps ? to : SurfaceLines.Between(from, to, (double)k / steps));
                    along.Add(start + angle * k / steps);
                }
            }
            _way = way.ToArray();
            _along = along.ToArray();
        }

        static Vector3 Unit(GroundPlace place)
        {
            var (x, y, z) = BodySurface.ToUnit(place.LatitudeDeg, place.LongitudeDeg);
            return new Vector3(x, y, z);
        }

        /// <summary>How far along the way it is at a time, radians: where the server saw it until that moment, and the goal from its arrival on.</summary>
        double AlongAt(DateTime now)
        {
            if (Army.ArrivesAt is not { } arrives || arrives <= Army.AsOf)
                return 0;
            // At one pace from each point that the server told to the next.
            var (since, gone) = (Army.AsOf, 0.0);
            foreach (var (at, share) in Army.Progress)
            {
                if (now < at)
                    return _along[^1] * (gone + (share - gone) * Math.Max(0, (now - since) / (at - since)));
                (since, gone) = (at, share);
            }
            return _along[^1] * (gone >= 1 || now >= arrives ? 1 : gone + (1 - gone) * Math.Max(0, (now - since) / (arrives - since)));
        }

        /// <summary>Where it is at a time.</summary>
        public Vector3 PlaceAt(DateTime now) => PlaceAt(AlongAt(now), out _);

        // next: the first point that is still ahead.
        Vector3 PlaceAt(double along, out int next)
        {
            for (next = 1; next < _way.Length; next++)
                if (_along[next] > along)
                    return SurfaceLines.Between(_way[next - 1], _way[next], (along - _along[next - 1]) / (_along[next] - _along[next - 1]));
            return _way[along > 0 ? ^1 : 0];
        }

        /// <summary>What it has left of its way at a time, from its place to the goal, into a list that is cleared first.</summary>
        public void WayFrom(DateTime now, List<Vector3> into)
        {
            into.Clear();
            into.Add(PlaceAt(AlongAt(now), out int next));
            for (; next < _way.Length; next++)
                into.Add(_way[next]);
        }
    }

    /// <summary>Lines on a sphere, and how they look on the globe and on a flat map. Points are unit vectors.</summary>
    internal static class SurfaceLines
    {
        public static double Angle(Vector3 a, Vector3 b) => Math.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b));

        /// <summary>The point a share of the way along the great circle.</summary>
        public static Vector3 Between(Vector3 a, Vector3 b, double share)
        {
            double angle = Angle(a, b), sine = Math.Sin(angle);
            // The same place, or opposite ones, between which every way is as short.
            if (sine < 1e-12)
                return share < 0.5 ? a : b;
            return a * (Math.Sin((1 - share) * angle) / sine) + b * (Math.Sin(share * angle) / sine);
        }

        /// <summary>Whether a point in the planet's view frame (<see cref="PlanetFrame"/>) is on the side of the globe that is seen.</summary>
        public static bool OnNearSide(Vector3 view) => view.Z > 0;

        /// <summary>Cuts a short line in the planet's view frame off at the edge of the disc. False when all of it is on the far side.</summary>
        public static bool CutAtLimb(ref Vector3 a, ref Vector3 b)
        {
            if (!OnNearSide(a) && !OnNearSide(b))
                return false;
            if (!OnNearSide(a))
                a = Limb(a, b);
            else if (!OnNearSide(b))
                b = Limb(b, a);
            return true;
        }

        static Vector3 Limb(Vector3 far, Vector3 near)
        {
            var at = far + (near - far) * (far.Z / (far.Z - near.Z));
            return Vector3.Normalise(new Vector3(at.X, at.Y, 0));
        }

        /// <summary>
        /// Where a place is on an unfolded map (equirectangular, as <see cref="BodySurfaceTexture"/> has it): U from 0 at 180 degrees west to 1
        /// at 180 east, V from 0 at the north pole to 1 at the south pole.
        /// </summary>
        public static (double U, double V) Unfold(double latitudeDeg, double longitudeDeg)
            => (((longitudeDeg + 180) % 360 + 360) % 360 / 360, (90 - latitudeDeg) / 180);

        public static (double U, double V) Unfold(Vector3 at)
            => (0.5 + Math.Atan2(at.Y, at.X) / (2 * Math.PI), 0.5 - Math.Asin(Math.Clamp(at.Z, -1, 1)) / Math.PI);

        /// <summary>The inverse: latitude and longitude, degrees.</summary>
        public static GroundPlace Fold(double u, double v) => new(90 - 180 * v, 360 * u - 180);

        /// <summary>A way on an unfolded map. Where it leaves the map at one side it goes on at the other, as a new piece.</summary>
        public static List<List<(double U, double V)>> Unfold(IReadOnlyList<Vector3> way)
        {
            var pieces = new List<List<(double U, double V)>>();
            foreach (var point in way)
            {
                var to = Unfold(point);
                if (pieces.Count == 0)
                    pieces.Add(new());
                else if (pieces[^1][^1] is var from && Math.Abs(to.U - from.U) > 0.5)
                {
                    // The short way is over the edge: to the east when it comes in again on the left.
                    bool east = to.U < from.U;
                    double edge = east ? 1 : 0, beyond = east ? to.U + 1 : to.U - 1;
                    double v = beyond == from.U ? to.V : from.V + (to.V - from.V) * (edge - from.U) / (beyond - from.U);
                    pieces[^1].Add((edge, v));
                    pieces.Add(new() { (1 - edge, v) });
                }
                pieces[^1].Add(to);
            }
            return pieces;
        }
    }
}
