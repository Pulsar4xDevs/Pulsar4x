using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Which part of a ship build <see cref="ShipAssembly.At"/> is in.</summary>
    public enum AssemblyStage
    {
        /// <summary>0–55 %: the components fly in along arcs and snap into place.</summary>
        Components,
        /// <summary>55–80 %: the hull structure and its supports go up round the components, stern to bow.</summary>
        Structure,
        /// <summary>80–97 %: the armour plates close over the hull, stern to bow.</summary>
        Armour,
        /// <summary>97–100 %: the cradle's clamps retract and the ship's lights come on.</summary>
        Reveal,
        /// <summary>Built.</summary>
        Done,
    }

    /// <summary>
    /// A ship build at one moment: its <see cref="Stage"/>, how far each stage is (0..1: <see cref="Components"/>,
    /// <see cref="Structure"/>, <see cref="Armour"/>), how far the cradle's clamps are still closed (<see cref="Clamps"/>, 1 holding
    /// the hull, 0 retracted) and how bright the ship's lights are (<see cref="Lights"/>, 0..1).
    /// </summary>
    public readonly record struct AssemblyState(AssemblyStage Stage, double Components, double Structure, double Armour, double Clamps, double Lights);

    /// <summary>
    /// The building of a ship from its own map model (<see cref="ShipMapModel"/>), played with its build job's progress (0..1): see
    /// <see cref="AssemblyStage"/>. Pure: the same model and progress give the same mesh. The components are the model's parts that are
    /// not hull; the structure and the armour are both its hull, the structure drawn a little inside the skin.
    /// </summary>
    public static class ShipAssembly
    {
        public const double ComponentsEnd = 0.55, StructureEnd = 0.80, ArmourEnd = 0.97;

        /// <summary>Share of the components stage that one component's flight takes, at the least.</summary>
        public const double FlightShare = 0.25;

        /// <summary>How far in from the skin the structure is drawn: its points scaled toward the hull's axis by this.</summary>
        public const float StructureScale = 0.9f;

        /// <summary>Where a build of <paramref name="progress"/> (0..1) is.</summary>
        public static AssemblyState At(double progress)
        {
            double p = Math.Clamp(progress, 0, 1);
            double components = Math.Clamp(p / ComponentsEnd, 0, 1);
            double structure = Math.Clamp((p - ComponentsEnd) / (StructureEnd - ComponentsEnd), 0, 1);
            double armour = Math.Clamp((p - StructureEnd) / (ArmourEnd - StructureEnd), 0, 1);
            double reveal = Math.Clamp((p - ArmourEnd) / (1 - ArmourEnd), 0, 1);
            var stage = p >= 1 ? AssemblyStage.Done
                : p >= ArmourEnd ? AssemblyStage.Reveal
                : p >= StructureEnd ? AssemblyStage.Armour
                : p >= ComponentsEnd ? AssemblyStage.Structure
                : AssemblyStage.Components;
            return new AssemblyState(stage, components, structure, armour, 1 - reveal, reveal);
        }

        /// <summary>A component's flight from 0 to 1 over its time 0..1: it speeds up all the way and stops on 1, never past it.</summary>
        public static double Ease(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t;
        }

        /// <summary>
        /// The point at time <paramref name="t"/> (0..1, eased by <see cref="Ease"/>) of the arc from <paramref name="from"/> to
        /// <paramref name="to"/>, bowed by <paramref name="lift"/> at its middle: a quadratic Bézier curve.
        /// </summary>
        public static (double X, double Y, double Z) Arc((double X, double Y, double Z) from, (double X, double Y, double Z) to,
            (double X, double Y, double Z) lift, double t)
        {
            double s = Ease(t);
            var mid = ((from.X + to.X) / 2 + lift.X, (from.Y + to.Y) / 2 + lift.Y, (from.Z + to.Z) / 2 + lift.Z);
            double a = (1 - s) * (1 - s), b = 2 * (1 - s) * s, c = s * s;
            return (a * from.X + b * mid.Item1 + c * to.X, a * from.Y + b * mid.Item2 + c * to.Y, a * from.Z + b * mid.Item3 + c * to.Z);
        }

        /// <summary>
        /// The time 0..1 of the flight of component <paramref name="index"/> of <paramref name="count"/> when the components stage is
        /// <paramref name="share"/> done: the flights start one after another, the last ending as the stage does.
        /// </summary>
        public static double FlightTime(int index, int count, double share)
        {
            if (count <= 1)
                return Math.Clamp(share, 0, 1);
            double window = Math.Max(FlightShare, 1.0 / count);
            double start = index * (1 - window) / (count - 1);
            return Math.Clamp((share - start) / window, 0, 1);
        }

        /// <summary>
        /// The model as built at <paramref name="progress"/>: placed and flying components, the structure and armour so far. A new mesh,
        /// one set of corners a triangle; open bay doors are left out.
        /// </summary>
        public static Mesh3D Pose(Mesh3D model, double progress)
        {
            var state = At(progress);
            int n = model.TriangleCount;
            var pts = model.Points;
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int i = 0; i < pts.Length; i += 3)
            {
                minX = Math.Min(minX, pts[i]);
                maxX = Math.Max(maxX, pts[i]);
            }
            double length = Math.Max(1e-3, maxX - minX);

            // Components: by module when the model has them, else by part; ordered by key so the flights are always the same.
            var groups = new SortedDictionary<int, List<int>>();
            var hull = new List<int>();
            for (int t = 0; t < n; t++)
            {
                byte part = model.Parts[t];
                if (part == ShipMapModel.DoorOpen)
                    continue;
                if (part == ShipMapModel.Hull || part == ShipMapModel.DoorClosed)
                {
                    hull.Add(t);
                    continue;
                }
                int key = model.Modules != null && model.Modules[t] != 0 ? model.Modules[t] : 1000 + part;
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = new List<int>();
                list.Add(t);
            }
            hull.Sort((a, b) => CentreX(model, a).CompareTo(CentreX(model, b)));

            var build = new Builder(model);
            int g = 0;
            foreach (var list in groups.Values)
            {
                double time = FlightTime(g, groups.Count, state.Components);
                int side = g % 2 == 0 ? 1 : -1;
                g++;
                if (time <= 0)
                    continue;
                var from = (0.0, side * 0.8 * length, 0.9 * length);
                var at = Arc(from, (0, 0, 0), (0, side * 0.2 * length, 0.3 * length), time);
                foreach (int t in list)
                    build.Add(t, at, 1);
            }
            int structure = (int)Math.Round(hull.Count * state.Structure);
            for (int k = 0; k < structure; k++)
                build.Add(hull[k], (0, 0, 0), StructureScale);
            int armour = (int)Math.Round(hull.Count * state.Armour);
            for (int k = 0; k < armour; k++)
                build.Add(hull[k], (0, 0, 0), 1);
            return build.Mesh();
        }

        /// <summary>
        /// The cradle's clamps for a hull from <paramref name="minX"/> to <paramref name="maxX"/> of half-width
        /// <paramref name="halfWidth"/>: three pairs, one each side, each a line from its gantry post to its tip. Closed they reach the
        /// hull; retracted (<see cref="AssemblyState.Clamps"/> 0) the tip is back at the post.
        /// </summary>
        public static IReadOnlyList<((double X, double Y, double Z) Post, (double X, double Y, double Z) Tip)> Clamps(
            double minX, double maxX, double halfWidth, in AssemblyState state)
        {
            var arms = new List<((double, double, double), (double, double, double))>();
            double post = halfWidth * 1.8;
            double reach = halfWidth + (post - halfWidth) * (1 - state.Clamps);
            for (int k = 0; k < 3; k++)
            {
                double x = minX + (maxX - minX) * (0.2 + 0.3 * k);
                foreach (int side in new[] { 1, -1 })
                    arms.Add(((x, side * post, 0), (x, side * reach, 0)));
            }
            return arms;
        }

        static float CentreX(Mesh3D m, int t)
            => (m.Points[m.Triangles[3 * t] * 3] + m.Points[m.Triangles[3 * t + 1] * 3] + m.Points[m.Triangles[3 * t + 2] * 3]) / 3;

        sealed class Builder
        {
            readonly Mesh3D _m;
            readonly List<float> _points = new(), _normals = new(), _uvs = new();
            readonly List<int> _tris = new();
            readonly List<byte> _parts = new();
            readonly List<uint> _colours = new();
            readonly List<ushort> _modules = new();

            public Builder(Mesh3D m) => _m = m;

            /// <summary>Adds triangle <paramref name="t"/>, moved by <paramref name="by"/>, its Y and Z scaled toward the axis by <paramref name="scale"/>.</summary>
            public void Add(int t, (double X, double Y, double Z) by, float scale)
            {
                for (int c = 0; c < 3; c++)
                {
                    int i = _m.Triangles[3 * t + c] * 3;
                    _tris.Add(_points.Count / 3);
                    _points.Add(_m.Points[i] + (float)by.X);
                    _points.Add(_m.Points[i + 1] * scale + (float)by.Y);
                    _points.Add(_m.Points[i + 2] * scale + (float)by.Z);
                }
                for (int c = 0; c < 3; c++)
                    _normals.Add(_m.Normals[3 * t + c]);
                _parts.Add(_m.Parts[t]);
                if (_m.Uvs != null)
                    for (int c = 0; c < 6; c++)
                        _uvs.Add(_m.Uvs[6 * t + c]);
                if (_m.Colours != null)
                    _colours.Add(_m.Colours[t]);
                if (_m.Modules != null)
                    _modules.Add(_m.Modules[t]);
            }

            public Mesh3D Mesh() => new(_points.ToArray(), _tris.ToArray(), _normals.ToArray(), _parts.ToArray())
            {
                Uvs = _m.Uvs != null ? _uvs.ToArray() : null,
                Colours = _m.Colours != null ? _colours.ToArray() : null,
                Modules = _m.Modules != null ? _modules.ToArray() : null,
            };
        }
    }
}
