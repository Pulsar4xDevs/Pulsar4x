using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Damage;

public static partial class ShipSceneBuilder
{
    /// <summary>Share of a Command Room's height taken by its lower block; the raised cab stands above it.</summary>
    internal const double BridgeRoomShare = 0.58;

    /// <summary>
    /// Item 47 R5: wrap the lower block of every exposed Command Room, whatever face it is mounted on, in the shared hull.
    /// The raised cab remains above the roof. Hardened Command Rooms are internal already and are not changed.
    /// </summary>
    internal static HullBody3D WrapBridgeInternals(HullBody3D hull, ShipLayout layout, IReadOnlyList<ModuleVolume3D> volumes, double marginM)
    {
        if (hull.Stations.Count < 2 || hull.Faces != null)
            return hull;
        var rooms = volumes.Where(v => v.Solid != null && v.ZoneId == "observation-deck").Select(v => v.SlotId).Distinct(StringComparer.Ordinal).ToList();
        if (rooms.Count == 0)
            return hull;

        int n = hull.Mould is { Count: > 0 } existing && existing[0].Count >= 4 ? existing[0].Count : MouldSides;
        var xs = hull.Stations.Select(s => s.XM).ToList();
        var rings = new List<(double Y, double Z)[]>();
        var baseW = hull.Stations.Select(s => s.HalfWidthM).ToList();
        var baseH = hull.Stations.Select(s => s.HalfHeightM).ToList();
        for (int i = 0; i < xs.Count; i++)
        {
            var ring = new (double Y, double Z)[n];
            for (int k = 0; k < n; k++)
                ring[k] = HullSection.Point(hull, i, 2 * Math.PI * k / n);
            rings.Add(ring);
        }

        var changedStations = Enumerable.Repeat(false, xs.Count).ToList();
        var originalIndex = Enumerable.Range(0, xs.Count).ToList();

        (double Y, double Z)[] RingAt(double x)
        {
            if (x <= xs[0]) return ((double Y, double Z)[])rings[0].Clone();
            if (x >= xs[^1]) return ((double Y, double Z)[])rings[^1].Clone();
            int b = 1;
            while (b < xs.Count - 1 && xs[b] < x) b++;
            int a = b - 1;
            double f = xs[b] > xs[a] ? (x - xs[a]) / (xs[b] - xs[a]) : 1;
            var ring = new (double Y, double Z)[n];
            for (int k = 0; k < n; k++)
                ring[k] = (rings[a][k].Y + (rings[b][k].Y - rings[a][k].Y) * f, rings[a][k].Z + (rings[b][k].Z - rings[a][k].Z) * f);
            return ring;
        }

        void Ensure(double x)
        {
            if (xs.Any(v => Math.Abs(v - x) < 1e-5))
                return;
            var ring = RingAt(x);
            int i = xs.FindIndex(v => v > x);
            if (i < 0) i = xs.Count;
            int near = Math.Clamp(i, 0, xs.Count - 1);
            xs.Insert(i, x);
            rings.Insert(i, ring);
            changedStations.Insert(i, false);
            originalIndex.Insert(i, -1);
            baseW.Insert(i, baseW[near]);
            baseH.Insert(i, baseH[near]);
        }

        static (double X0, double X1, double Y0, double Y1, double Z0, double Z1) Bounds(ZoneSolid3D z)
        {
            var (axis, across, up) = ZoneSolids.Frame(z);
            double Ex(double a, double c) => Math.Abs(a) * z.LengthM / 2 + Math.Abs(c) * z.WidthM / 2;
            double ex = Ex(axis.X, across.X) + Math.Abs(up.X) * z.HeightM / 2;
            double ey = Ex(axis.Y, across.Y) + Math.Abs(up.Y) * z.HeightM / 2;
            double ez = Ex(axis.Z, across.Z) + Math.Abs(up.Z) * z.HeightM / 2;
            return (z.CenterM.X - ex, z.CenterM.X + ex, z.CenterM.Y - ey, z.CenterM.Y + ey, z.CenterM.Z - ez, z.CenterM.Z + ez);
        }

        // Distance along a ray to a rounded envelope containing the box, joined to the hull's axis.
        static double Envelope(double dy, double dz, double y0, double y1, double z0, double z1, double side, double top)
        {
            double a0 = Math.Min(y0, -0.01), a1 = Math.Max(y1, 0.01);
            double b0 = Math.Min(z0, -0.01), b1 = Math.Max(z1, 0.01);
            double cy = (a0 + a1) / 2, cz = (b0 + b1) / 2;
            const double p = 4;
            double grow = Math.Pow(2, 1 / p);
            double ry = (a1 - a0) / 2 * grow + side, rz = (b1 - b0) / 2 * grow + side;
            double limit = double.PositiveInfinity;
            void Limit(double d, double lo, double hi)
            {
                if (d > 1e-12) limit = Math.Min(limit, hi / d);
                else if (d < -1e-12) limit = Math.Min(limit, lo / d);
            }
            Limit(dy, a0 - side, a1 + side);
            Limit(dz, b0 - side, Math.Max(b1 + top, z1 + top));
            if (!double.IsFinite(limit) || limit <= 0)
                return 0;
            bool Inside(double t)
            {
                double u = Math.Abs((t * dy - cy) / ry), v = Math.Abs((t * dz - cz) / rz);
                return Math.Pow(u, p) + Math.Pow(v, p) <= 1;
            }
            if (Inside(limit))
                return limit;
            double loT = 0, hiT = limit;
            for (int j = 0; j < 28; j++)
            {
                double mid = (loT + hiT) / 2;
                if (Inside(mid)) loT = mid; else hiT = mid;
            }
            return loT;
        }

        static double Reach((double Y, double Z)[] ring, double dy, double dz)
        {
            double len = Math.Sqrt(dy * dy + dz * dz);
            if (len < 1e-12) return 0;
            return HullSection.Crossing(ring, dy, dz) is { } c ? c.Skin / len : 0;
        }

        bool changed = false;

        foreach (var slotId in rooms)
        {
            var slot = layout.Find(slotId);
            if (slot == null) continue;
            var solids = volumes.Where(v => v.SlotId == slotId && v.Solid != null).Select(v => v.Solid!).ToList();
            var room = solids.FirstOrDefault(s => s.ZoneId == "pressure-hull");
            var deck = solids.FirstOrDefault(s => s.ZoneId == "observation-deck");
            if (room == null || deck == null) continue;

            var boxes = solids.Select(Bounds).ToList();
            double x0 = boxes.Min(b => b.X0), x1 = boxes.Max(b => b.X1);
            double y0 = boxes.Min(b => b.Y0), y1 = boxes.Max(b => b.Y1);
            double z0 = room.CenterM.Z - room.HeightM / 2;
            double roof = z0 + BridgeRoomShare * room.HeightM;
            // A small extra cover keeps the chords between the section's points outside the block's corners.
            double side = Math.Max(0.15, marginM) + 0.06;
            double top = Math.Min(Math.Max(0.12, marginM), Math.Max(0.12, 0.08 * room.HeightM)) + 0.04;
            double front = Math.Max(0.15, marginM);
            double fair = Math.Clamp(1.2 * Math.Max(y1 - y0, room.HeightM) * 0.6, 2.0, 5.0);

            bool dorsal = slot.Spine == SpineMount.Dorsal;
            bool fore = !dorsal && Math.Abs(deck.CenterM.X - room.CenterM.X) >= Math.Abs(deck.CenterM.Y - room.CenterM.Y)
                        && deck.CenterM.X > room.CenterM.X;
            bool lateral = !dorsal && Math.Abs(deck.CenterM.Y - room.CenterM.Y) > Math.Abs(deck.CenterM.X - room.CenterM.X);
            double outward = deck.CenterM.Y >= room.CenterM.Y ? 1 : -1;
            var cab = solids.FirstOrDefault(z => z.ZoneId == "bridge") ?? room;
            double cabOut = outward * cab.CenterM.Y;

            // Use one reasonable distribution of section points through the bridge, so neighbouring rings do not twist
            // where the original nose narrows in only one dimension.
            var reference = RingAt(Math.Max(xs[0], x0 - fair));
            double bridgeY = Math.Max(reference.Max(p => Math.Abs(p.Y)), Math.Max(Math.Abs(y0), Math.Abs(y1)));
            double bridgeZ = Math.Max(reference.Max(p => Math.Abs(p.Z)), Math.Max(Math.Abs(z0), Math.Abs(roof)));
            double stableRatio = Math.Clamp(bridgeY / Math.Max(0.1, bridgeZ), 0.65, 1.8);

            // The nose must close in front of the whole lower block.
            bool closesNose = x1 + front >= xs[^1] - 1e-4;
            double noseEnd = x1 + front + Math.Clamp(0.35 * (y1 - y0), 0.6, 1.8);
            if (closesNose)
            {
                // Only extend; intermediate stations are added below.
                Ensure(noseEnd);
            }

            var cuts = new List<double> { x0 - fair, x0 - fair * 0.75, x0 - fair * 0.5, x0 - fair * 0.25, x0, x0 + (x1 - x0) * 0.25, x0 + (x1 - x0) * 0.5, x0 + (x1 - x0) * 0.75, x1 };
            if (closesNose)
            {
                cuts.Add(x1 + front);
                cuts.Add(x1 + front + (noseEnd - x1 - front) * 0.5);
                cuts.Add(noseEnd);
            }
            else
            {
                cuts.Add(x1 + fair * 0.5);
                cuts.Add(x1 + fair);
            }
            // Other parts that the hull must still hold if a fore bridge lowers the nose roof.
            var others = volumes.Where(v => v.SlotId != slotId && v.Solid != null && v.ZoneId is not ("strut" or "warp-ring" or "warp-spoke"))
                .Select(v => (Volume: v, Slot: layout.Find(v.SlotId)))
                .Where(v => v.Slot != null && !v.Slot.OnSpine && v.Slot.Side != SlotSide.Outside)
                .Select(v => Bounds(v.Volume.Solid!)).Distinct().ToList();

            // Carry the cover over neighbouring parts gradually back toward the bridge's roof.
            const double neighbourFairing = 3.0;
            if (fore || lateral)
            {
                foreach (var o in others)
                    foreach (double c in new[] { o.X1 + marginM + 0.75, o.X1 + marginM + 1.5, o.X0 - marginM - 0.75, o.X0 - marginM - 1.5 })
                        if (c > x0 - fair && c < x1 + front)
                            cuts.Add(c);
            }
            foreach (double c in cuts)
                if (c > xs[0] && c <= xs[^1])
                    Ensure(c);

            for (int i = 0; i < xs.Count; i++)
            {
                double x = xs[i];
                double end = closesNose ? noseEnd : x1 + fair;
                if (x < x0 - fair - 1e-6 || x > end + 1e-6)
                    continue;
                if (i == 0)
                    continue;
                double off = Math.Max(0, Math.Max(x0 - x, x - x1));
                double w = Math.Clamp(1 - off / fair, 0, 1);
                w = w * w * (3 - 2 * w);
                double shrink = 1;
                if (closesNose && x > x1)
                {
                    w = 1;
                    if (x > x1 + front)
                    {
                        double t = Math.Clamp((x - x1 - front) / Math.Max(1e-6, noseEnd - x1 - front), 0, 1);
                        shrink = 1 - 0.55 * t * t;
                    }
                }

                if (w <= 1e-9 && !(closesNose && x > x1))
                    continue;
                var old = rings[i];
                double actualY = old.Max(p => Math.Abs(p.Y)), actualZ = old.Max(p => Math.Abs(p.Z));
                double ratio = actualY > 1e-6 && actualZ > 1e-6 ? actualY / actualZ : stableRatio;
                ratio = Math.Clamp(ratio, 0.4, 2.5);
                ratio = Math.Exp(Math.Log(ratio) + (Math.Log(stableRatio) - Math.Log(ratio)) * w);
                double hh = 1;
                double hw = ratio;
                var next = new (double Y, double Z)[n];
                var dirs = new (double Y, double Z)[n];
                var scales = new double[n];
                double factorMax = 1;
                bool atDoor = hull.Openings?.Any(o => x >= o.MinXM - 1e-6 && x <= o.MaxXM + 1e-6 && (!lateral || o.Side == outward)) ?? false;
                // Lower a fore nose, or the outer side over a side bridge; preserve every other part underneath.
                bool lower = (fore || lateral) && !atDoor && x >= x0 - fair;
                double ceiling = Math.Max(roof + top, actualZ) + 0.01;
                var localOthers = lower ? others.Where(o => x >= o.X0 - marginM - neighbourFairing && x <= o.X1 + marginM + neighbourFairing).ToList() : null;

                for (int k = 0; k < n; k++)
                {
                    var (u, v) = HullSection.Unit(hull, 2 * Math.PI * k / n);
                    double dy = hw * u, dz = hh * v;
                    dirs[k] = (dy, dz);
                    double original = Reach(old, dy, dz);
                    // RingAt on a newly extended end copied the old end; shrink that end's original skin with the new nose.
                    double wrapped = Envelope(dy, dz, y0, y1, z0, roof, side, top) * shrink;
                    double target;
                    if (lower)
                    {
                        double lowered = original;
                        if (dz > 1e-12 && fore)
                            lowered = Math.Min(lowered, (roof + top) / dz);
                        else if (dz > 1e-12 && lateral && outward * dy > 1e-12)
                        {
                            // Ramp down from the main body to the lower block's roof on the side holding the cab.
                            double ramp = Math.Max(0.8, Math.Min(2.0, 0.6 * room.HeightM));
                            double finish = cabOut - 0.35 * room.HeightM;
                            bool Above(double t)
                            {
                                double f = Math.Clamp((outward * dy * t - (finish - ramp)) / ramp, 0, 1);
                                f = f * f * (3 - 2 * f);
                                return dz * t > ceiling + (roof + top - ceiling) * f;
                            }
                            double lo = 0, hi = original;
                            bool above = false;
                            const int steps = 32;
                            for (int j = 1; j <= steps; j++)
                            {
                                double t = original * j / steps;
                                if (Above(t)) { hi = t; above = true; break; }
                                lo = t;
                            }
                            if (above)
                            {
                                for (int j = 0; j < 16; j++)
                                {
                                    double m = (lo + hi) / 2;
                                    if (Above(m)) hi = m; else lo = m;
                                }
                                lowered = Math.Min(original, lo);
                            }
                        }
                        if (closesNose && x > x1)
                            lowered = Math.Min(lowered, original) * shrink;
                        target = Math.Max(lowered, wrapped);
                        foreach (var o in localOthers!)
                        {
                            double keep = Math.Min(original, Envelope(dy, dz, o.Y0, o.Y1, o.Z0, o.Z1, 0.05, 0.05));
                            double gap = Math.Max(0, Math.Max(o.X0 - marginM - x, x - (o.X1 + marginM)));
                            if (gap > 1e-9)
                            {
                                // Slope the skin inward beyond the neighbouring part instead of ending its cover at one station.
                                double length = Math.Sqrt(dy * dy + dz * dz);
                                keep -= gap * 0.55 / Math.Max(length, 1e-9);
                                if (keep <= 0) continue;
                            }
                            target = Math.Max(target, keep);
                        }
                        target = original + (target - original) * w;
                        // Guarantee containment through the bridge itself.
                        if (x >= x0 - 1e-6 && x <= x1 + front + 1e-6)
                            target = Math.Max(target, wrapped);
                    }
                    else
                    {
                        target = Math.Max(original, original + (wrapped - original) * w);
                        if (x >= x0 - 1e-6 && x <= x1 + (closesNose ? front : 0) + 1e-6)
                            target = Math.Max(target, wrapped);
                        if (closesNose && x > x1)
                            target = Math.Max(original * shrink, wrapped);
                    }
                    scales[k] = Math.Max(0, target);
                    factorMax = Math.Max(factorMax, scales[k]);
                }
                for (int k = 0; k < n; k++)
                    next[k] = (dirs[k].Y * scales[k], dirs[k].Z * scales[k]);

                // Keep a flat roof out to the first section points beyond each upper corner of the lower block.
                // Widening the roof this way encloses the corners without raising the skin over the cab.
                if (x >= x0 - 1e-6 && x <= x1 + (closesNose ? front : 0) + 1e-6 && roof + top > 0)
                {
                    double height = roof + top;
                    double portAngle = Math.Atan2(height, y1 + 0.02);
                    double starboardAngle = Math.Atan2(height, y0 - 0.02);
                    double portBracket = double.NegativeInfinity, starboardBracket = double.PositiveInfinity;
                    for (int k = 0; k < n; k++)
                    {
                        var (dy, dz) = dirs[k];
                        if (dz <= 1e-12) continue;
                        double angle = Math.Atan2(dz, dy);
                        if (angle <= portAngle + 1e-9) portBracket = Math.Max(portBracket, angle);
                        if (angle >= starboardAngle - 1e-9) starboardBracket = Math.Min(starboardBracket, angle);
                    }
                    for (int k = 0; k < n; k++)
                    {
                        var (dy, dz) = dirs[k];
                        if (dz <= 1e-12) continue;
                        double angle = Math.Atan2(dz, dy);
                        if (angle >= portBracket - 1e-9 && angle <= starboardBracket + 1e-9)
                        {
                            scales[k] = Math.Max(scales[k], height / dz);
                            next[k] = (dy * scales[k], dz * scales[k]);
                        }
                    }
                    factorMax = Math.Max(1, scales.Max());
                }

                // Any remaining exposed lower corner: move only the side vertex that needs it along its own ray.
                if (x >= x0 - 1e-6 && x <= x1 + (closesNose ? front : 0) + 1e-6)
                {
                    for (int pass = 0; pass < 3; pass++)
                    {
                        bool missed = false;
                        foreach (var (py, pz) in new[] { (y0, z0), (y1, z0), (y0, roof), (y1, roof), (y0, (z0 + roof) / 2), (y1, (z0 + roof) / 2) })
                        {
                            var cross = HullSection.Crossing(next, py, pz);
                            double r = Math.Sqrt(py * py + pz * pz);
                            if (cross is { } hit && hit.Skin > 1e-9 && r + 0.01 > hit.Skin)
                            {
                                int k0 = hit.K, k1 = (hit.K + 1) % n;
                                // Prefer the endpoint whose ray can move outward without rising over the bridge.
                                double Cost(int k)
                                {
                                    double candidate = scales[k] * (r + 0.02) / hit.Skin;
                                    return Math.Max(0, dirs[k].Z * candidate - Math.Max(roof + top, next[k].Z)) * 10
                                         + Math.Abs(candidate - scales[k]) * Math.Sqrt(dirs[k].Y * dirs[k].Y + dirs[k].Z * dirs[k].Z);
                                }
                                // Scale both ends only when moving one end cannot bring the side out to the corner.
                                int chosen = Cost(k0) <= Cost(k1) ? k0 : k1;
                                bool single = false;
                                double initial = scales[chosen];
                                for (int step = 1; step <= 12; step++)
                                {
                                    double g = 1 + step * 0.25 * Math.Max(0.04, (r + 0.02) / hit.Skin - 1);
                                    scales[chosen] = Math.Max(initial, initial * g + step * 0.02);
                                    next[chosen] = (dirs[chosen].Y * scales[chosen], dirs[chosen].Z * scales[chosen]);
                                    var c = HullSection.Crossing(next, py, pz);
                                    if (c is { } cc && cc.Skin >= r + 0.01) { single = true; break; }
                                }
                                if (!single)
                                {
                                    scales[chosen] = initial;
                                    next[chosen] = (dirs[chosen].Y * initial, dirs[chosen].Z * initial);
                                    double grow = (r + 0.02) / hit.Skin;
                                    foreach (int k in new[] { k0, k1 })
                                    {
                                        scales[k] *= grow;
                                        next[k] = (dirs[k].Y * scales[k], dirs[k].Z * scales[k]);
                                    }
                                }
                                missed = true;
                            }
                        }
                        if (!missed) break;
                    }
                    factorMax = Math.Max(1, scales.Max());
                }
                hw *= factorMax;
                hh *= factorMax;
                rings[i] = next;
                changedStations[i] = true;
                baseW[i] = hw;
                baseH[i] = hh;
                changed = true;
            }
        }
        if (!changed)
            return hull;

        // Keep every internal part that the hull held before this pass. Changing the direction of the section points or
        // lowering the roof must not uncover a neighbouring part, either at a station or between two of them.
        var internalPoints = volumes
            .Where(v => v.Solid != null && v.ZoneId is not ("strut" or "warp-ring" or "warp-spoke")
                        && layout.Find(v.SlotId) is { Side: SlotSide.Inside })
            .Select(v => v.Solid!).Distinct()
            .SelectMany(z => HullPokeThrough.Points(z)).Distinct()
            .Where(p => HullPokeThrough.Outside(hull, p) <= 1e-6)
            .ToList();
        for (int pass = 0; pass < 4; pass++)
        {
            bool restored = false;
            foreach (var p in internalPoints)
            {
                if (p.X < xs[0] || p.X > xs[^1]) continue;
                int b = 1;
                while (b < xs.Count - 1 && xs[b] < p.X) b++;
                int a = b - 1;
                if (!changedStations[a] && !changedStations[b]) continue;
                double f = xs[b] > xs[a] ? Math.Clamp((p.X - xs[a]) / (xs[b] - xs[a]), 0, 1) : 1;
                var ring = new (double Y, double Z)[n];
                for (int k = 0; k < n; k++)
                    ring[k] = (rings[a][k].Y + (rings[b][k].Y - rings[a][k].Y) * f,
                               rings[a][k].Z + (rings[b][k].Z - rings[a][k].Z) * f);
                double r = Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
                if (r < 1e-9) continue;
                if (HullSection.Crossing(ring, p.Y, p.Z) is not { } hit || hit.Skin <= 1e-9 || r <= hit.Skin + 0.005)
                    continue;

                // Expand the side that crosses this ray. Prefer stations the bridge pass already changed and avoid bay doors.
                var targets = new List<int>();
                if (f < 1 - 1e-6) targets.Add(a);
                if (f > 1e-6) targets.Add(b);
                targets.RemoveAll(i => i == 0 || (hull.Openings?.Any(o => xs[i] >= o.MinXM - 1e-6 && xs[i] <= o.MaxXM + 1e-6) ?? false));
                if (targets.Count == 0) continue;
                double weight = targets.Sum(i => i == a ? 1 - f : f);
                if (weight <= 1e-6) continue;
                double grow = 1 + ((r + 0.02) / hit.Skin - 1) / weight;
                foreach (int i in targets)
                {
                    foreach (int k in new[] { hit.K, (hit.K + 1) % n })
                        rings[i][k] = (rings[i][k].Y * grow, rings[i][k].Z * grow);
                    changedStations[i] = true;
                }
                restored = true;
            }
            if (!restored) break;
        }

        var stations = new List<HullStation>(xs.Count);
        var mould = new List<IReadOnlyList<double>>(xs.Count);
        for (int i = 0; i < xs.Count; i++)
        {
            var ring = rings[i];
            int source = originalIndex[i];
            if (!changedStations[i] && source >= 0 && hull.Mould is { Count: > 0 } before && source < before.Count && before[source].Count == n)
            {
                stations.Add(hull.Stations[source]);
                mould.Add(before[source]);
                continue;
            }
            double hw = baseW[i], hh = baseH[i];
            if (!changedStations[i])
            {
                // A station added in an unchanged span: choose directions from the skin it actually has.
                double ey = ring.Max(p => Math.Abs(p.Y)), ez = ring.Max(p => Math.Abs(p.Z));
                if (ey > 1e-9 && ez > 1e-9) { hw = ey; hh = ez; }
            }
            double extentY = ring.Max(p => Math.Abs(p.Y)), extentZ = ring.Max(p => Math.Abs(p.Z));
            if (extentY < 1e-9 && extentZ < 1e-9)
            {
                stations.Add(new HullStation(xs[i], 0, 0));
                mould.Add(Enumerable.Repeat(1.0, n).ToArray());
                continue;
            }
            if (hw < 1e-6) hw = Math.Max(extentY, 0.01);
            if (hh < 1e-6) hh = Math.Max(extentZ, 0.01);
            var row = new double[n];
            double need = 1;
            for (int k = 0; k < n; k++)
            {
                var (u, v) = HullSection.Unit(hull, 2 * Math.PI * k / n);
                row[k] = Math.Max(0, Reach(ring, hw * u, hh * v));
                need = Math.Max(need, row[k]);
            }
            if (need > 1)
            {
                hw *= need;
                hh *= need;
                for (int k = 0; k < n; k++) row[k] /= need;
            }
            stations.Add(new HullStation(xs[i], hw, hh));
            mould.Add(row);
        }
        // Fair any remaining abrupt transition around the bridges. Moving the lower skin outward keeps every part enclosed.
        var bridgeLimits = new List<(double X0, double X1, double Z)>();
        foreach (var slotId in rooms)
        {
            var solids = volumes.Where(v => v.SlotId == slotId && v.Solid != null).Select(v => v.Solid!).ToList();
            var room = solids.FirstOrDefault(z => z.ZoneId == "pressure-hull");
            if (room == null) continue;
            var bounds = solids.Select(Bounds).ToList();
            bridgeLimits.Add((bounds.Min(b => b.X0), bounds.Max(b => b.X1),
                room.CenterM.Z - room.HeightM / 2 + 0.78 * room.HeightM));
        }
        var rows = mould.Select(m => m.ToArray()).ToArray();
        double slope = layout.Ends.SideSlope;
        double Plain(int i, int k)
        {
            var (u, v) = HullSection.Unit(hull, 2 * Math.PI * k / n);
            var st = stations[i];
            return Math.Sqrt(st.HalfWidthM * u * st.HalfWidthM * u + st.HalfHeightM * v * st.HalfHeightM * v);
        }
        double Factor(int i, int k) => rows[i].All(f => f >= 1) ? 1 : rows[i][k];
        bool Fixed(int i) => i == 0 || i == stations.Count - 1
            || stations[i].HalfWidthM <= 1e-6 || stations[i].HalfHeightM <= 1e-6
            || (hull.Openings?.Any(o => stations[i].XM >= o.MinXM - 1e-6 && stations[i].XM <= o.MaxXM + 1e-6) ?? false);

        void FairPair(int i)
        {
            int j = i - 1;
            if (!changedStations[i] && !changedStations[j]) return;
            if (!rows[i].Any(f => f < 1) && !rows[j].Any(f => f < 1)) return;
            double dx = stations[i].XM - stations[j].XM;
            for (int k = 0; k < n; k++)
            {
                double pi = Plain(i, k), pj = Plain(j, k);
                double ri = pi * Factor(i, k), rj = pj * Factor(j, k);
                double allowed = Math.Max(slope * dx, Math.Abs(pi - pj));
                if (Math.Abs(ri - rj) <= allowed + 1e-4) continue;
                int low = ri < rj ? i : j;
                double desired = Math.Max(ri, rj) - Math.Max(0, slope * dx) * 0.9;
                double current = Math.Min(ri, rj);
                if (Fixed(low) || desired <= current) continue;
                var st = stations[low];
                var (u, v) = HullSection.Unit(hull, 2 * Math.PI * k / n);
                double plain = Plain(low, k);
                if (plain <= 1e-9) continue;
                // Leave the raised cab of every bridge standing above its roof.
                if (v > 1e-9)
                    foreach (var limit in bridgeLimits)
                        if (st.XM >= limit.X0 - 1e-6 && st.XM <= limit.X1 + 1e-6)
                        {
                            double upward = st.HalfHeightM * v / plain;
                            desired = Math.Min(desired, Math.Max(current, limit.Z / upward));
                        }
                if (desired <= current + 1e-9) continue;
                double factor = desired / plain;
                rows[low][k] = factor;
                if (factor > 1)
                {
                    stations[low] = new HullStation(st.XM, st.HalfWidthM * factor, st.HalfHeightM * factor);
                    for (int q = 0; q < n; q++) rows[low][q] /= factor;
                }
                changedStations[low] = true;
            }
        }
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 1; i < stations.Count; i++) FairPair(i);
            for (int i = stations.Count - 1; i >= 1; i--) FairPair(i);
        }
        for (int i = 0; i < mould.Count; i++)
        {
            bool same = true;
            for (int k = 0; k < n; k++)
                if (mould[i][k] != rows[i][k]) { same = false; break; }
            if (!same) mould[i] = rows[i];
        }
        return hull with { Stations = stations, Mould = mould };
    }
}
