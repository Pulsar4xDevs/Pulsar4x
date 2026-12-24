using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The flat faces of a hull made of blocks (<see cref="GroundBlockBlueprint"/>): a tank's hull with its turret on top, a cab and a bed on
/// a frame. A side of a block belongs to the zone it faces however far it leans: the front plate is Bow, never roof.
/// </summary>
internal static class GroundHullShape
{
    /// <summary>A face square to an axis, as a rectangle: one that another block can stand against.</summary>
    /// <param name="AlongX">Square to X (U is Y and V is Z); otherwise to Z (U is X and V is Y).</param>
    /// <param name="Out">1 when it faces along its axis, -1 when against it.</param>
    sealed record Square(string Name, HullZone Zone, bool AlongX, double At, int Out, double U0, double U1, double V0, double V1)
    {
        public bool Meets(Square o) => AlongX == o.AlongX && Out == -o.Out && Math.Abs(At - o.At) < 1e-6
            && Math.Min(U1, o.U1) - Math.Max(U0, o.U0) > 1e-6 && Math.Min(V1, o.V1) - Math.Max(V0, o.V0) > 1e-6;

        public HullFace Face(double u0, double u1, double v0, double v1)
        {
            Vec3d P(double u, double v) => AlongX ? new Vec3d(At, u, v) : new Vec3d(u, v, At);
            var corners = new[] { P(u0, v0), P(u1, v0), P(u1, v1), P(u0, v1) };
            return new HullFace(Name, Zone, Out > 0 ? corners : corners.Reverse().ToArray());
        }
    }

    /// <summary>All faces. Where one block stands on or against another, the part of both faces between them is left out.</summary>
    public static List<HullFace> Faces(IReadOnlyList<GroundBlockBlueprint> blocks)
    {
        var faces = new List<HullFace>();
        var squares = new List<Square>();
        foreach (var block in blocks)
        {
            if (block.Levels.Count < 2 || block.Levels.Any(l => l.FrontM <= l.RearM || l.HalfWidthM <= 0)
                || Enumerable.Range(1, block.Levels.Count - 1).Any(i => block.Levels[i].ZM <= block.Levels[i - 1].ZM))
                throw new ArgumentException($"block '{block.Name}' needs at least two levels from the bottom up, each with a length and a width");
            void Flat(string side, HullZone zone, GroundLevelBlueprint l, int facing)
                => squares.Add(new Square($"{block.Name} {side}", zone, false, l.ZM, facing, l.RearM, l.FrontM, block.CentreYM - l.HalfWidthM, block.CentreYM + l.HalfWidthM));
            Flat("belly", HullZone.Ventral, block.Levels[0], -1);
            Flat("roof", HullZone.Dorsal, block.Levels[^1], 1);
            for (int i = 1; i < block.Levels.Count; i++)
            {
                var (a, b) = (block.Levels[i - 1], block.Levels[i]);
                Vec3d P(GroundLevelBlueprint l, bool front, int left) => new(front ? l.FrontM : l.RearM, block.CentreYM + left * l.HalfWidthM, l.ZM);
                foreach (bool front in new[] { true, false })
                {
                    string name = $"{block.Name} {(front ? "front" : "rear")}";
                    var zone = front ? HullZone.Bow : HullZone.Stern;
                    int left = front ? 1 : -1;
                    double x = front ? a.FrontM : a.RearM;
                    if (x == (front ? b.FrontM : b.RearM) && a.HalfWidthM == b.HalfWidthM)
                        squares.Add(new Square(name, zone, true, x, left, block.CentreYM - a.HalfWidthM, block.CentreYM + a.HalfWidthM, a.ZM, b.ZM));
                    else
                        faces.Add(new HullFace(name, zone, new[] { P(a, front, -left), P(a, front, left), P(b, front, left), P(b, front, -left) }));
                }
                faces.Add(new HullFace($"{block.Name} left", HullZone.Broadside, new[] { P(a, true, 1), P(a, false, 1), P(b, false, 1), P(b, true, 1) }));
                faces.Add(new HullFace($"{block.Name} right", HullZone.Broadside, new[] { P(a, false, -1), P(a, true, -1), P(b, true, -1), P(b, false, -1) }));
            }
        }
        foreach (var square in squares)
        {
            var against = squares.Where(square.Meets).ToList();
            List<double> Cuts(double from, double to, IEnumerable<double> at) => at.Where(c => c > from + 1e-6 && c < to - 1e-6).Append(from).Append(to).Distinct().Order().ToList();
            var us = Cuts(square.U0, square.U1, against.SelectMany(o => new[] { o.U0, o.U1 }));
            var vs = Cuts(square.V0, square.V1, against.SelectMany(o => new[] { o.V0, o.V1 }));
            for (int i = 1; i < us.Count; i++)
            for (int k = 1; k < vs.Count; k++)
            {
                double u = (us[i - 1] + us[i]) / 2, v = (vs[k - 1] + vs[k]) / 2;
                if (!against.Any(o => u > o.U0 && u < o.U1 && v > o.V0 && v < o.V1))
                    faces.Add(square.Face(us[i - 1], us[i], vs[k - 1], vs[k]));
            }
        }
        return faces;
    }

    /// <summary>The box round the blocks as two stations, the outline that goes with the faces.</summary>
    public static List<GroundStationBlueprint> Outline(IReadOnlyList<GroundBlockBlueprint> blocks)
    {
        var levels = blocks.SelectMany(b => b.Levels).ToList();
        double halfWidth = blocks.Max(b => Math.Abs(b.CentreYM) + b.Levels.Max(l => l.HalfWidthM)), halfHeight = levels.Max(l => Math.Abs(l.ZM));
        return new[] { levels.Min(l => l.RearM), levels.Max(l => l.FrontM) }
            .Select(x => new GroundStationBlueprint { XM = x, HalfWidthM = halfWidth, HalfHeightM = halfHeight }).ToList();
    }
}
