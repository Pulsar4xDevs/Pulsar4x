using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A hull's skin laid out flat, for its plating, its livery and its damage: a place on it is X along the ship and S, metres
    /// round the skin from the middle of its back (+Z), positive to port, measured on the ship's widest section
    /// (<see cref="Girth"/> round). A narrower section keeps the same S at the same angle, so lines along the ship run together
    /// toward the ends as real strakes do (<see cref="Taper"/> says by how much).
    /// </summary>
    public sealed class ShipHullFrame
    {
        readonly record struct Section(float X, float CentreY, float CentreZ, float HalfW, float HalfH, float Girth);

        readonly Section[] _sections;
        // S by angle on the widest section: angles from -pi to pi (0 at the back, positive to port) and S at each.
        readonly float[] _angles, _s;

        public float MinX => _sections[0].X;
        public float MaxX => _sections[^1].X;
        public float Length => MaxX - MinX;
        /// <summary>Metres round the widest section.</summary>
        public float Girth { get; }
        /// <summary>Metres round an average section along the hull: well under <see cref="Girth"/> when a few mounts jut out.</summary>
        public float TypicalGirth { get; }

        ShipHullFrame(Section[] sections, float[] angles, float[] s, float girth)
        {
            _sections = sections;
            _angles = angles;
            _s = s;
            Girth = girth;
            float area = 0;
            for (int i = 1; i < sections.Length; i++)
                area += (sections[i].X - sections[i - 1].X) * (sections[i].Girth + sections[i - 1].Girth) / 2;
            TypicalGirth = area / Length;
        }

        /// <summary>The frame of a model's hull (its <see cref="ShipMapModel.Hull"/> triangles), or null when it has none with any width.</summary>
        public static ShipHullFrame? Of(Mesh3D mesh)
        {
            // The hull is lofted through sections across the ship: its corners at each X.
            var rings = new SortedDictionary<int, HashSet<(float Y, float Z)>>();
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                if (mesh.Parts[t] != ShipMapModel.Hull)
                    continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = 3 * mesh.Triangles[3 * t + k];
                    int x = (int)MathF.Round(mesh.Points[v] * 1000);
                    if (!rings.TryGetValue(x, out var ring))
                        rings[x] = ring = new HashSet<(float, float)>();
                    ring.Add((mesh.Points[v + 1], mesh.Points[v + 2]));
                }
            }
            if (rings.Count < 2)
                return null;

            var sections = new List<Section>();
            float[] angles = Array.Empty<float>(), around = Array.Empty<float>();
            float widest = 0;
            foreach (var (x, ring) in rings)
            {
                float minY = ring.Min(p => p.Y), maxY = ring.Max(p => p.Y), minZ = ring.Min(p => p.Z), maxZ = ring.Max(p => p.Z);
                var section = new Section(x / 1000f, (minY + maxY) / 2, (minZ + maxZ) / 2, (maxY - minY) / 2, (maxZ - minZ) / 2, 0);
                if (section.HalfW < 1e-4f || section.HalfH < 1e-4f)
                {
                    sections.Add(section with { HalfW = 0, HalfH = 0 });
                    continue;
                }
                // Round the section by angle; the middle of an end cap is not on it.
                var skin = ring.Where(p => MathF.Abs(p.Y - section.CentreY) > 0.02f * section.HalfW || MathF.Abs(p.Z - section.CentreZ) > 0.02f * section.HalfH)
                    .Select(p => (Angle: Angle(section, p.Y, p.Z), p.Y, p.Z)).OrderBy(p => p.Angle).ToList();
                var s = new float[skin.Count + 1];
                for (int i = 0; i < skin.Count; i++)
                {
                    var p = skin[i];
                    var q = skin[(i + 1) % skin.Count];
                    s[i + 1] = s[i] + MathF.Sqrt((q.Y - p.Y) * (q.Y - p.Y) + (q.Z - p.Z) * (q.Z - p.Z));
                }
                section = section with { Girth = s[^1] };
                sections.Add(section);
                if (section.Girth > widest && skin.Count >= 3)
                {
                    widest = section.Girth;
                    angles = skin.Select(p => p.Angle).Append(skin[0].Angle + 2 * MathF.PI).ToArray();
                    around = s;
                }
            }
            if (!(widest > 0))
                return null;
            var frame = new ShipHullFrame(sections.ToArray(), angles, around, widest);
            // S counted from the middle of the back.
            float back = frame.Around(0);
            for (int i = 0; i < around.Length; i++)
                around[i] -= back;
            return frame;
        }

        static float Angle(in Section s, float y, float z) => MathF.Atan2((y - s.CentreY) / s.HalfW, (z - s.CentreZ) / s.HalfH);

        float Around(float angle)
        {
            if (angle < _angles[0])
                angle += 2 * MathF.PI;
            int i = 1;
            while (i < _angles.Length - 1 && _angles[i] < angle)
                i++;
            float span = _angles[i] - _angles[i - 1];
            return _s[i - 1] + (span > 1e-6f ? (angle - _angles[i - 1]) / span : 0) * (_s[i] - _s[i - 1]);
        }

        Section At(float x)
        {
            if (x <= _sections[0].X)
                return _sections[0];
            for (int i = 1; i < _sections.Length; i++)
            {
                if (x > _sections[i].X)
                    continue;
                Section a = _sections[i - 1], b = _sections[i];
                float f = (x - a.X) / (b.X - a.X);
                float Mix(float p, float q) => p + f * (q - p);
                return new Section(x, Mix(a.CentreY, b.CentreY), Mix(a.CentreZ, b.CentreZ), Mix(a.HalfW, b.HalfW), Mix(a.HalfH, b.HalfH), Mix(a.Girth, b.Girth));
            }
            return _sections[^1];
        }

        /// <summary>Metres round the skin at <paramref name="x"/> as a share of <see cref="Girth"/> (never quite 0).</summary>
        public float Taper(float x) => Math.Max(0.05f, At(x).Girth / Girth);

        /// <summary>
        /// The roomiest even stretch of the hull, for an emblem and lettering: the run whose section stays within 12 % of its widest,
        /// longest for its girth. Its ends, metres.
        /// </summary>
        public (float From, float To) Billboard()
        {
            const int steps = 96;
            var girth = new float[steps + 1];
            for (int i = 0; i <= steps; i++)
                girth[i] = At(MinX + Length * i / steps).Girth;
            (int From, int To) best = (0, steps);
            float most = 0;
            for (int i = 0; i < steps; i++)
            {
                float low = girth[i], high = girth[i];
                for (int j = i + 1; j <= steps; j++)
                {
                    low = MathF.Min(low, girth[j]);
                    high = MathF.Max(high, girth[j]);
                    if (low < 0.88f * high)
                        break;
                    float room = MathF.Min((j - i) * Length / steps, high) * low;
                    if (room > most)
                        (most, best) = (room, (i, j));
                }
            }
            return (MinX + Length * best.From / steps, MinX + Length * best.To / steps);
        }

        /// <summary>S of the skin's point on the side a direction across the ship (y to port, z up) points to.</summary>
        public float Side(float y, float z)
        {
            float s = Around(MathF.Atan2(y, z));
            return s > Girth / 2 ? s - Girth : s;
        }

        /// <summary>
        /// Where a skin triangle's corners lie in (X, S). S of the second and third is taken the short way round from the first, so a
        /// triangle over the keel is not torn; a corner on the axis (a pointed end, a cap's middle) takes the mean of the others.
        /// </summary>
        public (Vector2 A, Vector2 B, Vector2 C) Place(Vector3 a, Vector3 b, Vector3 c)
        {
            float? sa = S(a), sb = S(b), sc = S(c);
            float first = sa ?? sb ?? sc ?? 0;
            float Near(float s) => s - Girth * MathF.Round((s - first) / Girth);
            sa = sa is { } p ? Near(p) : null;
            sb = sb is { } q ? Near(q) : null;
            sc = sc is { } r ? Near(r) : null;
            float Mean(float? u, float? v) => u is { } m && v is { } n ? (m + n) / 2 : u ?? v ?? first;
            return (new Vector2(a.X, sa ?? Mean(sb, sc)), new Vector2(b.X, sb ?? Mean(sa, sc)), new Vector2(c.X, sc ?? Mean(sa, sb)));

            float? S(Vector3 v)
            {
                var at = At(v.X);
                if (at.HalfW < 1e-3f || at.HalfH < 1e-3f)
                    return null;
                if (MathF.Abs(v.Y - at.CentreY) < 0.02f * at.HalfW && MathF.Abs(v.Z - at.CentreZ) < 0.02f * at.HalfH)
                    return null;
                return Around(Angle(at, v.Y, v.Z));
            }
        }
    }
}
