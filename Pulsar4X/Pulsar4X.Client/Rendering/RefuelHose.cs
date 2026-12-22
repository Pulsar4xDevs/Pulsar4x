using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Refuelling job: how a shuttle refuels a ship on the map (visual only). The ship has a small refuelling node on its hull beside
    /// each fuel tank (a fuel <see cref="DockingPoint"/>, <see cref="NodeOf"/>), on both sides. A shuttle bringing fuel turns belly to
    /// the hull as it arrives, its length along the ship's, and holds <see cref="StandOffShare"/> of its length off the hull
    /// (<see cref="HoldAt"/>); while it holds there a hose runs from its belly port down to the node (<see cref="AddHose"/>), let out as
    /// it stops and reeled back in before it leaves.
    /// </summary>
    public static class RefuelHose
    {
        /// <summary>Part of a refuelling node's fitting on the hull (dark gunmetal).</summary>
        public const byte Node = 238;
        /// <summary>Part of a refuelling hose (dark olive).</summary>
        public const byte Hose = 237;

        /// <summary>True for a refuelling node's or hose's triangle.</summary>
        public static bool IsRefuel(byte part) => part is Node or Hose;

        /// <summary>A refuelling part's colour before lighting, 0..1.</summary>
        public static (float R, float G, float B) Colour(byte part) => part == Hose ? (0.30f, 0.32f, 0.20f) : (0.40f, 0.40f, 0.37f);

        /// <summary>The gap between a refuelling shuttle's belly and the hull, in shuttle lengths.</summary>
        public const double StandOffShare = 0.6;
        /// <summary>How far a shuttle's belly lies below its middle, in shuttle lengths (<see cref="CargoShuttle.Model"/>'s half height).</summary>
        public const double BellyShare = 0.14;
        /// <summary>A refuelling node's fitting radius on the hull, metres.</summary>
        public const double NodeRadiusM = 0.5;
        /// <summary>A hose's radius, in shuttle lengths.</summary>
        public const double HoseRadiusShare = 0.035;
        /// <summary>How far the hose sags below the straight line between its ends, as a share of that line's length.</summary>
        public const double SagShare = 0.3;
        /// <summary>Pieces a hose is drawn in.</summary>
        public const int HosePieces = 10;
        /// <summary>Share of a round trip over which a shuttle turns into (or out of) its refuelling attitude, just before it stops (after it leaves).</summary>
        public const double TurnShare = 0.08;
        /// <summary>Share of a round trip over which the hose is let out after the shuttle stops (reeled in before it leaves).</summary>
        public const double ReelShare = 0.03;

        /// <summary>
        /// Where a shuttle holds to refuel at a ship, in another frame: the shuttle's middle (<paramref name="At"/>), the ship's +X there
        /// (<paramref name="Along"/>, unit), the way out from the hull at the node (<paramref name="Out"/>, unit), and the node on the hull
        /// (<paramref name="Node"/>).
        /// </summary>
        public readonly record struct Hold((double X, double Y, double Z) At, (double X, double Y, double Z) Along,
            (double X, double Y, double Z) Out, (double X, double Y, double Z) Node);

        /// <summary>The refuelling node of fuel docking point <paramref name="p"/> on the hull, its ship's frame: <see cref="DockingPoint.HullY"/>, else its Y.</summary>
        public static (double X, double Y, double Z) NodeOf(DockingPoint p) => (p.X, p.HullY ?? p.Y, p.Z);

        /// <summary>
        /// Where a shuttle <paramref name="lengthM"/> long holds to refuel at fuel docking point <paramref name="p"/> of a ship that is at
        /// (<paramref name="offsetX"/>, <paramref name="offsetY"/>) and turned <paramref name="relativeHeading"/> (radians) in the frame
        /// wanted (0, 0, 0 for the ship's own): off the node by <see cref="StandOffShare"/> of its length from belly to hull, its belly
        /// <paramref name="bellyShare"/> of its length below its middle (<see cref="SpaceportShuttle.BellyShare"/> for a Spaceport ferry).
        /// </summary>
        public static Hold HoldAt(DockingPoint p, double lengthM, double offsetX = 0, double offsetY = 0, double relativeHeading = 0,
            double bellyShare = BellyShare)
        {
            double c = Math.Cos(relativeHeading), s = Math.Sin(relativeHeading);
            var (nx, ny, nz) = NodeOf(p);
            double my = ny + p.Side * (StandOffShare + bellyShare) * lengthM;
            (double X, double Y, double Z) Turned(double x, double y, double z) => (offsetX + x * c - y * s, offsetY + x * s + y * c, z);
            return new Hold(Turned(nx, my, nz), (c, s, 0), (-p.Side * s, p.Side * c, 0), Turned(nx, ny, nz));
        }

        /// <summary>
        /// The refuelling hold for a shuttle from <paramref name="bay"/> at a partner ship's fuel docking points (<paramref name="points"/>,
        /// partner at <paramref name="offsetX"/>, <paramref name="offsetY"/>, turned <paramref name="relativeHeading"/> in this ship's
        /// frame): the node nearest the bay. Null when the partner has no fuel docking point.
        /// </summary>
        public static Hold? HoldFor(ShuttleBay bay, IReadOnlyList<DockingPoint> points, double offsetX, double offsetY, double relativeHeading)
        {
            double length = CargoShuttle.LengthOf(bay);
            Hold? best = null;
            double bestDistance = double.MaxValue;
            foreach (var p in points)
            {
                if (!p.Fuel)
                    continue;
                var hold = HoldAt(p, length, offsetX, offsetY, relativeHeading);
                double d = (hold.At.X - bay.X) * (hold.At.X - bay.X) + (hold.At.Y - bay.Y) * (hold.At.Y - bay.Y);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = hold;
                }
            }
            return best;
        }

        /// <summary>
        /// How far into its refuelling attitude a shuttle is at <paramref name="phase"/> of a round trip that stops at
        /// <paramref name="arrive"/> and leaves at <paramref name="leave"/>: 0 flying, turning in over the <see cref="TurnShare"/>
        /// before it stops, 1 while stopped, turning out over the <see cref="TurnShare"/> after it leaves.
        /// </summary>
        public static double Attitude(double phase, double arrive, double leave)
        {
            phase -= Math.Floor(phase);
            if (phase < arrive)
                return Smooth(1 - (arrive - phase) / TurnShare);
            if (phase <= leave)
                return 1;
            return Smooth(1 - (phase - leave) / TurnShare);
        }

        /// <summary>
        /// How much of the hose is let out at <paramref name="phase"/> of a round trip that stops at <paramref name="arrive"/> and
        /// leaves at <paramref name="leave"/>: 0 unless stopped; let out over <see cref="ReelShare"/>, reeled in over the last.
        /// </summary>
        public static double Reel(double phase, double arrive, double leave)
        {
            phase -= Math.Floor(phase);
            if (phase < arrive || phase > leave)
                return 0;
            return Smooth(Math.Min(phase - arrive, leave - phase) / ReelShare);
        }

        /// <summary>
        /// Adds a shuttle (<paramref name="model"/>, <paramref name="lengthM"/> long) flying to and from refuelling hold
        /// <paramref name="hold"/>, at <paramref name="phase"/> of a round trip that stops there from <paramref name="arrive"/> to
        /// <paramref name="leave"/>: at (<paramref name="at"/>, <paramref name="heading"/>) as it flies, turned belly to the hull and moved
        /// to the hold as it comes in (<see cref="Attitude"/>), its nose the way it came along the ship (<paramref name="arriving"/>, its
        /// heading as it arrives); and its hose to the node from its belly (<paramref name="bellyShare"/>, <see cref="PortOf"/>) while
        /// it holds there.
        /// </summary>
        public static void AddHeld(ModelMeshBuilder b, Mesh3D model, double lengthM, double phase, double arrive, double leave,
            (double X, double Y, double Z) at, (double X, double Y, double Z) heading, (double X, double Y, double Z) arriving, Hold hold,
            double bellyShare = BellyShare)
        {
            var (place, nose, up) = Held(phase, arrive, leave, at, heading, arriving, hold);
            b.AddPlaced(model, place.X, place.Y, place.Z, nose, up, lengthM);
            double reel = Reel(phase, arrive, leave);
            if (reel > 0)
                AddHose(b, PortOf(hold, lengthM, bellyShare), hold.Node, Unit(Sub(Scale(hold.Along, -0.35), (0, 0, 1)), (0, 0, -1)), lengthM, reel);
        }

        /// <summary>Where <see cref="AddHeld"/> puts the shuttle (its middle, nose and top), so what else follows it (stitched shuttle
        /// flight 1223: the camera, a Spaceport ferry drawn on its own) sees it in the same place.</summary>
        public static ((double X, double Y, double Z) At, (double X, double Y, double Z) Nose, (double X, double Y, double Z) Up) Held(
            double phase, double arrive, double leave, (double X, double Y, double Z) at, (double X, double Y, double Z) heading,
            (double X, double Y, double Z) arriving, Hold hold)
        {
            double w = Attitude(phase, arrive, leave);
            int sign = Dot(arriving, hold.Along) >= 0 ? 1 : -1;
            var forward = Scale(hold.Along, sign);
            return (Lerp(at, hold.At, w), Unit(Lerp(heading, forward, w), forward), Unit(Lerp((0, 0, 1), hold.Out, w), hold.Out));
        }

        /// <summary>A refuelling shuttle's belly port while it holds at <paramref name="hold"/>: its belly's middle, facing the node
        /// (<paramref name="bellyShare"/> of its length below its middle).</summary>
        public static (double X, double Y, double Z) PortOf(Hold hold, double lengthM, double bellyShare = BellyShare)
            => Sub(hold.At, Scale(hold.Out, bellyShare * lengthM));

        /// <summary>
        /// The hose's middle line from <paramref name="from"/> (the shuttle's port) to <paramref name="to"/> (the node): <see cref="HosePieces"/>
        /// + 1 points, sagging toward <paramref name="sag"/> (unit) by <see cref="SagShare"/> of the straight line's length at its middle
        /// (a parabola, near enough a hanging hose's curve).
        /// </summary>
        public static (double X, double Y, double Z)[] Curve((double X, double Y, double Z) from, (double X, double Y, double Z) to,
            (double X, double Y, double Z) sag)
        {
            var d = Sub(to, from);
            double depth = SagShare * Math.Sqrt(Dot(d, d));
            var points = new (double X, double Y, double Z)[HosePieces + 1];
            for (int k = 0; k <= HosePieces; k++)
            {
                double t = (double)k / HosePieces;
                points[k] = Add(Lerp(from, to, t), Scale(sag, 4 * t * (1 - t) * depth));
            }
            return points;
        }

        /// <summary>
        /// Adds the hose along <see cref="Curve"/> from <paramref name="from"/> to <paramref name="to"/>, as a tube of
        /// <see cref="HoseRadiusShare"/> of <paramref name="lengthM"/>: only the first <paramref name="reel"/> (0..1) of it, let out from the shuttle.
        /// </summary>
        public static void AddHose(ModelMeshBuilder b, (double X, double Y, double Z) from, (double X, double Y, double Z) to,
            (double X, double Y, double Z) sag, double lengthM, double reel)
        {
            var points = Curve(from, to, sag);
            double radius = HoseRadiusShare * lengthM;
            double reach = Math.Clamp(reel, 0, 1) * HosePieces;
            for (int k = 0; k < HosePieces && k < reach; k++)
            {
                var a = points[k];
                var end = Lerp(a, points[k + 1], Math.Min(1, reach - k));
                var d = Sub(end, a);
                double l = Math.Sqrt(Dot(d, d));
                if (l < 1e-9)
                    continue;
                // A little past each end so the pieces meet at the bends.
                b.RevolveAlong(a.X, a.Y, a.Z, d.X / l, d.Y / l, d.Z / l, new[] { -radius / 2, l + radius / 2 }, new[] { radius, radius }, Hose);
            }
        }

        /// <summary>
        /// Adds a refuelling node's fitting at <paramref name="node"/> on the hull, facing <paramref name="side"/> (+1 port, -1
        /// starboard): a flat collar a little proud of the skin and a short capped nozzle on it, <see cref="NodeRadiusM"/> round.
        /// </summary>
        public static void AddNode(ModelMeshBuilder b, (double X, double Y, double Z) node, int side)
        {
            double r = NodeRadiusM;
            b.RevolveAlong(node.X, node.Y, node.Z, 0, side, 0, new[] { -0.2 * r, 0.15 * r, 0.15 * r, 0.6 * r, 0.6 * r },
                new[] { r, r, 0.5 * r, 0.5 * r, 0 }, Node);
        }

        static readonly ConditionalWeakTable<Mesh3D, Mesh3D> WithNodesCache = new();

        /// <summary>
        /// <paramref name="mesh"/> with a refuelling node's fitting (<see cref="AddNode"/>) at each fuel docking point of
        /// <paramref name="points"/>, made once per mesh; the mesh itself when it has none.
        /// </summary>
        public static Mesh3D WithNodes(Mesh3D mesh, IReadOnlyList<DockingPoint> points)
        {
            bool any = false;
            foreach (var p in points)
                any |= p.Fuel;
            if (!any)
                return mesh;
            return WithNodesCache.GetValue(mesh, m =>
            {
                var b = new ModelMeshBuilder();
                b.Add(m);
                foreach (var p in points)
                    if (p.Fuel)
                        AddNode(b, NodeOf(p), p.Side);
                return b.ToMesh();
            });
        }

        static (double X, double Y, double Z) Add((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        static (double X, double Y, double Z) Sub((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        static (double X, double Y, double Z) Scale((double X, double Y, double Z) a, double k) => (a.X * k, a.Y * k, a.Z * k);

        static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        static (double X, double Y, double Z) Lerp((double X, double Y, double Z) a, (double X, double Y, double Z) b, double t)
            => (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

        static double Smooth(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }

        static (double X, double Y, double Z) Unit((double X, double Y, double Z) v, (double X, double Y, double Z) fallback)
        {
            double l = Math.Sqrt(Dot(v, v));
            return l > 1e-9 ? (v.X / l, v.Y / l, v.Z / l) : fallback;
        }
    }
}
