using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// The bare frame of a ship with no armour (ADA-410), for the 3D views only: a square lattice truss down the ship's axis, from its
    /// aftmost to its foremost internal part, and arms out from it to the parts that stand clear of it. The parts keep the places the
    /// layout gives them. The truss has no mass and stops nothing: the damage scene holds the ship together with its supports
    /// (<see cref="ShipSupports"/>), as in an armoured ship.
    /// </summary>
    public static class SpineTruss
    {
        /// <summary>The truss's slot id and name in the model.</summary>
        public const string SlotId = "truss.spine", Name = "Spine truss";

        /// <summary>
        /// The truss's half-width as a share of the usual part's: the corners of the square then stand just clear of a round part, which
        /// lies in the truss as in a cradle, while a bigger part swallows it.
        /// </summary>
        public const double HalfWidthShare = 0.75;

        /// <summary>The thinnest truss, half its width in metres.</summary>
        public const double MinHalfWidthM = 0.3;

        /// <summary>The most bays in one truss.</summary>
        public const int MaxBays = 40;

        /// <summary>
        /// The truss for a ship of <paramref name="modules"/>, of which <paramref name="inside"/> says which are internal; null for a ship
        /// with no part but its supports. Its first four solids are its longerons.
        /// </summary>
        internal static ReplayModule3D? Of(IReadOnlyList<ReplayModule3D> modules, Func<string, bool> inside, string? material)
        {
            // A warp drive's ring stands on its own pylons, and its box would pass for the biggest part of the ship.
            var parts = modules.Where(m => !ShipSupports.IsSupportSlot(m.SlotId) && m.Solids?.Any(s => s.Solid.Form == SolidForm.Torus) != true).ToList();
            var core = parts.Where(m => inside(m.SlotId)).ToList();
            if (core.Count == 0)
                core = parts;
            if (core.Count == 0)
                return null;
            double minX = core.Min(m => m.Min.X), maxX = core.Max(m => m.Max.X), length = maxX - minX;
            if (!(length > 1e-3))
                return null;

            double half = Math.Max(MinHalfWidthM, HalfWidthShare * UsualHalf(core)), bar = Math.Clamp(0.09 * half, 0.05, 0.3);
            var solids = new List<ReplaySolid3D>();
            void Bar(double x0, double y0, double z0, double x1, double y1, double z1, double thick)
            {
                double dx = x1 - x0, dy = y1 - y0, dz = z1 - z0, l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (l > 1e-6)
                    solids.Add(new ReplaySolid3D(new ZoneSolid3D(SolidForm.Column, new Vec3d((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2),
                        new Vec3d(dx / l, dy / l, dz / l), l, thick, thick, l * thick * thick), 0, 1, material, false));
            }

            // The corners of the square, round it.
            var corners = new (double Y, double Z)[] { (half, half), (-half, half), (-half, -half), (half, -half) };
            foreach (var (y, z) in corners)
                Bar(minX, y, z, maxX, y, z, 1.5 * bar);
            int bays = Math.Clamp((int)Math.Round(length / (2 * half)), 1, MaxBays);
            for (int k = 0; k <= bays; k++)
            {
                double x = minX + length * k / bays, next = minX + length * (k + 1) / bays;
                for (int c = 0; c < 4; c++)
                {
                    var (a, b) = (corners[c], corners[(c + 1) % 4]);
                    Bar(x, a.Y, a.Z, x, b.Y, b.Z, bar);
                    // Each side's diagonal turns the other way in the next bay.
                    if (k < bays)
                        Bar(k % 2 == 0 ? x : next, a.Y, a.Z, k % 2 == 0 ? next : x, b.Y, b.Z, 0.7 * bar);
                }
            }

            foreach (var m in parts)
            {
                double cy = (m.Min.Y + m.Max.Y) / 2, cz = (m.Min.Z + m.Max.Z) / 2, hy = (m.Max.Y - m.Min.Y) / 2, hz = (m.Max.Z - m.Min.Z) / 2;
                // Off the end of the truss (a sensor on the nose, the engines): a mast from its four corners, drawn together at the part.
                if (m.Min.X > maxX || m.Max.X < minX)
                {
                    double from = m.Min.X > maxX ? maxX : minX, to = m.Min.X > maxX ? m.Min.X : m.Max.X;
                    foreach (var (sy, sz) in corners)
                        Bar(from, sy, sz, to, cy + Math.Clamp(sy, -hy, hy) / 2, cz + Math.Clamp(sz, -hz, hz) / 2, bar);
                    continue;
                }
                if (Math.Abs(cy) - hy <= half && Math.Abs(cz) - hz <= half)
                    continue;
                double y = Math.Clamp(cy, -half, half), z = Math.Clamp(cz, -half, half), cx = (m.Min.X + m.Max.X) / 2;
                double apart = Math.Max((m.Max.X - m.Min.X) / 4, bar);
                foreach (int way in new[] { -1, 1 })
                {
                    // To the part's middle: it hides the end.
                    double x = cx + way * apart;
                    Bar(Math.Clamp(x, minX, maxX), y, z, x, cy, cz, bar);
                }
            }

            double Reach(Func<Vec3d, double> along) => solids.Max(s => Math.Abs(along(s.Solid.CenterM)) + Math.Abs(along(s.Solid.AxisM)) * s.Solid.LengthM / 2);
            double side = Reach(v => v.Y), top = Reach(v => v.Z);
            double aft = solids.Min(s => s.Solid.CenterM.X - Math.Abs(s.Solid.AxisM.X) * s.Solid.LengthM / 2), fore = solids.Max(s => s.Solid.CenterM.X + Math.Abs(s.Solid.AxisM.X) * s.Solid.LengthM / 2);
            return new ReplayModule3D(SlotId, Name, DesignModel3D.CategoryOf(ModuleRole.Structure), new Vec3d(aft, -side, -top), new Vec3d(fore, side, top), 1)
            {
                Solids = solids,
            };
        }

        // Half the smaller side of the part met halfway along the ship's parts on the axis (all of them when none is on it), smallest first.
        static double UsualHalf(List<ReplayModule3D> parts)
        {
            var on = parts.Where(m => m.Min.Y < 0 && m.Max.Y > 0 && m.Min.Z < 0 && m.Max.Z > 0).ToList();
            var sizes = (on.Count > 0 ? on : parts)
                .Select(m => (Half: Math.Min(m.Max.Y - m.Min.Y, m.Max.Z - m.Min.Z) / 2, Length: m.Max.X - m.Min.X)).OrderBy(s => s.Half).ToList();
            double left = sizes.Sum(s => s.Length) / 2;
            foreach (var (half, length) in sizes)
                if ((left -= length) <= 0)
                    return half;
            return sizes[^1].Half;
        }
    }
}
