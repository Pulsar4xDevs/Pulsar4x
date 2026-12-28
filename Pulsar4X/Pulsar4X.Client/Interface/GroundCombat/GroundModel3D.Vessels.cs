using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>What makes a vessel or a hovercraft of a unit, and what drives a vehicle that swims: for the looks only, as the rest of the outside.</summary>
internal sealed partial class GroundModel3D
{
    // ----- the hull of a vessel -----

    /// <summary>
    /// The hull of a vessel over the flat blocks that are shot at: a flat stern, sides that lean out to the edge of the deck, and a pointed bow that rises. It is in the paint of its side
    /// down to the water, with a dark line there and red below.
    /// </summary>
    /// <param name="rear">Its stern, <paramref name="front"/> where the bow begins, and <paramref name="tip"/> where it ends.</param>
    /// <param name="half">Half as wide as the blocks.</param>
    /// <param name="keel">The lowest line of it, <paramref name="belly"/> the belly of the blocks, and <paramref name="water"/> where the water comes to.</param>
    public GroundModel3D VesselHull(float rear, float front, float tip, float y, float half, float keel, float belly, float deck, float water)
    {
        const int stern = 6, bow = 14;
        const float board = 0.05f;
        var xs = Enumerable.Range(0, stern).Select(i => rear + (front - rear) * i / stern).Concat(Enumerable.Range(0, bow + 1).Select(i => front + (tip - front) * i / bow)).ToList();
        // Outlines from the keel up to the edge of the deck and over the board to its foot, for the left side.
        List<Vector3[]> sections = xs.Select(x =>
        {
            float t = Math.Clamp((x - front) / (tip - front), 0, 1), edge = MathF.Max(0.02f, 1.1f * half * (1 - MathF.Pow(t, 2.3f))), chine = MathF.Max(0.015f, 0.98f * half * (1 - MathF.Pow(t, 1.35f)));
            float top = deck + 0.06f + 0.3f * half * t * t, foot = keel + (water - keel) * 1.15f * MathF.Pow(t, 2.6f), corner = MathF.Max(belly + 0.12f * (deck - belly) + (water - belly) * 0.8f * t * t, foot + 0.01f);
            // Where the paint changes on the side, by how high that is between the chine and the edge.
            Vector3 Side(float z) => Math.Clamp((z - corner) / (top - corner), 0, 1) is var s ? new Vector3(x, chine + (edge - chine) * MathF.Pow(s, 0.85f), corner + s * (top - corner)) : default;
            // The stem leans forward: what is lower ends further back.
            Vector3 Raked(Vector3 p) => p with { X = p.X - 0.3f * t * t * (tip - front) * Math.Clamp((top - p.Z) / (top - keel), 0, 1) };
            return new[] { new Vector3(x, 0, foot), new Vector3(x, chine, corner), Side(water - 0.05f), Side(water + 0.07f), Side(top - 0.35f * (top - water)), Side(top), new Vector3(x, MathF.Max(0.005f, edge - board), top), new Vector3(x, MathF.Max(0.005f, edge - board), deck) }.Select(Raked).ToArray();
        }).ToList();
        // Which way the strips between two points of the outline look: outwards from the keel round to the edge, and inwards from there.
        Vector3[] ways = { new(0, 0.3f, -1), Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitY };
        GroundPaint[] paints = { GroundPaint.Keel, GroundPaint.Keel, GroundPaint.Dark, GroundPaint.Side, GroundPaint.Side, GroundPaint.SideDark, GroundPaint.Side };
        foreach (int left in new[] { 1, -1 })
        {
            Vector3 P(Vector3 p) => new(p.X, y + left * p.Y, p.Z);
            for (int k = 0; k + 1 < sections.Count; k++)
            {
                var (a, b) = (sections[k], sections[k + 1]);
                for (int i = 0; i + 1 < a.Length; i++)
                    Sheet(P(a[i]), P(a[i + 1]), P(b[i + 1]), P(b[i]), ways[i] * new Vector3(1, left, 1), paints[i]);
                Vector3 deckA = a[^1] with { Y = 0 }, deckB = b[^1] with { Y = 0 };
                Sheet(P(a[^1]), P(deckA), P(deckB), P(b[^1]), Vector3.UnitZ, GroundPaint.SideDark);
            }
            var end = sections[0];
            for (int i = 0; i + 1 < end.Length - 2; i++)
                Sheet(P(end[i]), P(end[i + 1]), P(end[i + 1] with { Y = 0 }), P(end[i] with { Y = 0 }), -Vector3.UnitX, paints[i]);
        }
        return this;
    }

    /// <summary>Two triangles of a hull, without those that have no surface, which have no way that they face either.</summary>
    void Sheet(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outwards, GroundPaint paint)
    {
        foreach (var (p, q, r) in new[] { (a, b, c), (a, c, d) })
        {
            var normal = Vector3.Cross(q - p, r - p);
            if (normal.LengthSquared() < 1e-12f)
                continue;
            normal = Vector3.Normalize(normal);
            _faces.Add(Vector3.Dot(normal, outwards) >= 0 ? new Face(p, q, r, normal, paint, false) : new Face(p, r, q, -normal, paint, false));
        }
    }

    /// <summary>Posts with two wires along the edge of a deck.</summary>
    public GroundModel3D Rail(Vector3 from, Vector3 to)
    {
        int posts = Math.Max(1, (int)MathF.Round(Vector3.Distance(from, to) / 0.8f));
        for (int i = 0; i <= posts; i++)
            Bar(Vector3.Lerp(from, to, (float)i / posts), Vector3.Lerp(from, to, (float)i / posts) + 0.55f * Vector3.UnitZ, 0.014f, GroundPaint.Metal);
        foreach (float high in new[] { 0.3f, 0.55f })
            Bar(from + high * Vector3.UnitZ, to + high * Vector3.UnitZ, 0.009f, GroundPaint.Metal);
        return this;
    }

    /// <summary>A mast with a yard, the bar of a radar that turns on it, a lamp and a whip antenna.</summary>
    public GroundModel3D Mast(Vector3 foot, float highM, float yardM)
    {
        Vector3 At(float up, float left = 0, float ahead = 0) => foot + new Vector3(ahead, left, up * highM);
        Round(At(-0.05f), At(0.78f), 0.06f, 0.04f, GroundPaint.Side).Bar(At(0, 0, -0.35f), At(0.6f), 0.02f, GroundPaint.SideDark);
        Bar(At(0.62f, -yardM / 2), At(0.62f, yardM / 2), 0.018f, GroundPaint.SideDark);
        Round(At(0.78f), At(0.84f), 0.1f, 0.1f, GroundPaint.SideDark).Box(At(0.84f, -0.42f * yardM, -0.06f), At(0.84f, 0.42f * yardM, 0.06f) + 0.11f * Vector3.UnitZ, GroundPaint.Canvas);
        Round(At(0.62f, yardM / 2), At(0.62f, yardM / 2) + 0.09f * Vector3.UnitZ, 0.035f, 0.035f, GroundPaint.Lamp);
        return Pole(At(0.62f, -yardM / 2), At(1.35f, -yardM / 2, -0.1f), 0.008f, GroundPaint.Dark);
    }

    /// <summary>The edge of a roof that stands out over the windows under it, open in the middle.</summary>
    public GroundModel3D Eaves(Vector3 low, Vector3 high)
    {
        const float wide = 0.09f;
        return Box(new(high.X - 1.6f * wide, low.Y, low.Z), high, GroundPaint.SideDark).Box(low, new(low.X + wide, high.Y, high.Z), GroundPaint.SideDark)
            .Box(new(low.X + wide, low.Y, low.Z), new(high.X - 1.6f * wide, low.Y + wide, high.Z), GroundPaint.SideDark).Box(new(low.X + wide, high.Y - wide, low.Z), new(high.X - 1.6f * wide, high.Y, high.Z), GroundPaint.SideDark);
    }

    /// <summary>Two posts on a deck to make a rope fast to.</summary>
    public GroundModel3D Bollard(Vector3 at)
    {
        foreach (int side in new[] { -1, 1 })
            Round(at + new Vector3(side * 0.08f, 0, -0.01f), at + new Vector3(side * 0.08f, 0, 0.14f), 0.035f, 0.045f, GroundPaint.Dark);
        return this;
    }

    /// <summary>The cover of a hold on a deck: panels side by side in a frame, with a rib across each.</summary>
    public GroundModel3D HoldCover(Vector3 low, Vector3 high)
    {
        Box(low, high with { Z = low.Z + 0.6f * (high.Z - low.Z) }, GroundPaint.SideDark);
        int panels = Math.Max(1, (int)MathF.Round((high.X - low.X) / 1.3f));
        float each = (high.X - low.X) / panels;
        for (int i = 0; i < panels; i++)
        {
            float from = low.X + (i + 0.03f) * each, to = low.X + (i + 0.97f) * each, middle = (from + to) / 2;
            Box(new(from, low.Y + 0.05f, low.Z), new(to, high.Y - 0.05f, high.Z - 0.03f), GroundPaint.Side);
            Box(new(middle - 0.05f, low.Y + 0.05f, low.Z), new(middle + 0.05f, high.Y - 0.05f, high.Z), GroundPaint.SideDark);
        }
        return this;
    }

    /// <summary>
    /// The deck for vehicles inside a hull: a floor with two tracks to drive on and rings to lash them to, low walls with ribs, and at its front end the ramp, folded up.
    /// </summary>
    public static GroundModel3D MakeVehicleDeck(Vector3 size)
    {
        var half = size / 2;
        const float thick = 0.06f;
        float floor = -half.Z + thick, wall = 0.15f * half.Z;
        var model = Fitting(half.Z).Box(-half, new(half.X, half.Y, floor), GroundPaint.SideDark);
        foreach (int side in new[] { -1, 1 })
        {
            float outer = side * half.Y, inner = side * (half.Y - thick), near = side * 0.28f * half.Y, far = side * 0.62f * half.Y;
            model.Box(new(-half.X, MathF.Min(outer, inner), floor), new(half.X, MathF.Max(outer, inner), wall), GroundPaint.Side);
            model.Box(new(-half.X, MathF.Min(near, far), floor), new(half.X - 0.12f, MathF.Max(near, far), floor + 0.03f), GroundPaint.Metal);
        }
        int bays = Math.Max(2, (int)MathF.Round(size.X / 1.2f));
        for (int i = 0; i <= bays; i++)
        {
            float x = Math.Clamp(-half.X + i * size.X / bays, -half.X + 0.05f, half.X - 0.05f);
            foreach (int side in new[] { -1, 1 })
            {
                float outer = side * half.Y, inner = side * (half.Y - 0.13f), ring = side * 0.78f * half.Y;
                model.Box(new(x - 0.04f, MathF.Min(outer, inner), floor), new(x + 0.04f, MathF.Max(outer, inner), half.Z), GroundPaint.SideDark);
                model.Round(new(x, ring, floor), new(x, ring, floor + 0.05f), 0.07f, 0.05f, GroundPaint.Lamp, sides: 8);
            }
        }
        float ramp = half.X - 0.1f;
        model.Box(new(ramp, -0.88f * half.Y, floor), new(half.X, 0.88f * half.Y, 0.9f * half.Z), GroundPaint.Side);
        for (int i = 0; i < 5; i++)
        {
            float z = floor + (i + 0.5f) / 5 * (0.9f * half.Z - floor);
            model.Box(new(ramp - 0.05f, -0.75f * half.Y, z - 0.03f), new(ramp, 0.75f * half.Y, z + 0.03f), GroundPaint.Metal);
        }
        return model;
    }

    // ----- what drives it -----

    /// <summary>The propeller of a vessel on its shaft out of the hull, with the rudder behind it. The room of the propeller has its middle at 0.</summary>
    public static GroundModel3D MakeMarinePropeller(Vector3 size, int blades)
    {
        float round = size.Y / 2, hub = 0.2f * round;
        var model = Fitting(round);
        model.Round(new(0.05f, 0, 0), new(0.9f, 0, 0.12f), 0.32f * hub, 0.4f * hub, GroundPaint.Metal).Bar(new(0.2f, 0, 0.02f), new(0.3f, 0, 1.1f * round), 0.03f, GroundPaint.Keel)
            .Round(new(-0.06f, 0, 0), new(0.1f, 0, 0), hub, hub, GroundPaint.Brass).Round(new(-0.18f, 0, 0), new(-0.06f, 0, 0), 0.15f * hub, hub, GroundPaint.Brass);
        for (int blade = 0; blade < blades; blade++)
        {
            var (sin, cos) = MathF.SinCos(blade * MathF.Tau / blades);
            Vector3 way = new(0, sin, cos), across = new(0, cos, -sin);
            // Broad and round, and set aslant like those of a screw.
            float[] outs = { 0.8f * hub, 0.4f * round, 0.72f * round, 0.93f * round, round }, wide = { 0.16f, 0.36f, 0.42f, 0.28f, 0.08f };
            Vector3 P(int k, int edge) => outs[k] * way + edge * wide[k] * round * (0.85f * across + 0.45f * Vector3.UnitX);
            for (int k = 0; k + 1 < outs.Length; k++)
                foreach (int face in new[] { -1, 1 })
                    model.Facing(P(k, -1), P(k, 1), P(k + 1, 1), P(k + 1, -1), face * (0.85f * Vector3.UnitX - 0.45f * across), GroundPaint.Brass);
        }
        return model.Box(new(-0.62f, -0.03f, -0.9f * round), new(-0.28f, 0.03f, 1.05f * round), GroundPaint.Keel, front: 0.05f).Round(new(-0.4f, 0, 1.05f * round), new(-0.4f, 0, 1.35f * round), 0.04f, 0.04f, GroundPaint.Metal);
    }

    /// <summary>The nozzle of a waterjet on the stern, with the bucket over it that turns the jet round to go astern.</summary>
    public static GroundModel3D MakeWaterjet(Vector3 size)
    {
        float front = size.X / 2, round = size.Y / 2;
        var model = Fitting(round);
        model.Round(new(0.4f * front, 0, 0), new(1.6f * front, 0, 0), round, round, GroundPaint.Metal, sides: 20).Round(new(-0.6f * front, 0, 0), new(0.4f * front, 0, 0), 0.72f * round, 0.95f * round, GroundPaint.SideDark, GroundPaint.Burnt, 20)
            .Round(new(0.32f * front, 0, 0), new(0.48f * front, 0, 0), 1.12f * round, 1.12f * round, GroundPaint.SideDark, sides: 20);
        foreach (int side in new[] { -1, 1 })
            model.Bar(new(0.4f * front, side * 0.95f * round, 0.1f * round), new(-0.9f * front, side * 0.85f * round, 0.75f * round), 0.022f, GroundPaint.Metal);
        return model.Box(new(-1.15f * front, -0.85f * round, 0.62f * round), new(-0.3f * front, 0.85f * round, 0.95f * round), GroundPaint.SideDark, front: 0.1f, back: -0.08f);
    }

    /// <summary>The board on the front of a vehicle that swims, which keeps its bow wave off the hull, on two arms.</summary>
    public static GroundModel3D MakeTrimVane(Vector3 size)
    {
        var half = size / 2;
        var model = Fitting(half.Z);
        Vector3 P(float along, float y, float off) => new Vector3(-0.5f * half.X + along * 1.35f * half.X, y * half.Y, -0.55f * half.Z + along * 1.5f * half.Z) + off * Vector3.Normalize(new Vector3(-1.5f * half.Z, 0, 1.35f * half.X));
        const float thick = 0.03f;
        var out_ = Vector3.Normalize(new Vector3(1.5f * half.Z, 0, -1.35f * half.X));
        model.Facing(P(0, -1, 0), P(0, 1, 0), P(1, 0.94f, 0), P(1, -0.94f, 0), out_, GroundPaint.Side);
        model.Facing(P(0, -1, thick), P(0, 1, thick), P(1, 0.94f, thick), P(1, -0.94f, thick), -out_, GroundPaint.SideDark);
        model.Facing(P(1, -0.94f, 0), P(1, 0.94f, 0), P(1, 0.94f, thick), P(1, -0.94f, thick), Vector3.UnitZ, GroundPaint.SideDark);
        foreach (int side in new[] { -1, 1 })
        {
            model.Facing(P(0, side, 0), P(1, 0.94f * side, 0), P(1, 0.94f * side, thick), P(0, side, thick), side * Vector3.UnitY, GroundPaint.SideDark);
            model.Bar(P(0.65f, 0.55f * side, thick), new(-1.3f * half.X, 0.55f * side * half.Y, 0.35f * half.Z), 0.02f, GroundPaint.Metal).Bar(P(0.02f, 0.55f * side, -0.01f), P(0.96f, 0.52f * side, -0.01f), 0.018f, GroundPaint.SideDark);
        }
        return model;
    }

    // ----- hovercraft -----

    /// <summary>
    /// The cushion of a hovercraft: a round bag of rubber all round its hull, with fingers under it down to the ground, and the edge of the deck over it.
    /// </summary>
    /// <param name="size">Over all.</param>
    public static GroundModel3D MakeSkirt(Vector3 size)
    {
        var model = Fitting(size.Z);
        // No rounder than leaves the corners of the hull inside it.
        float round = MathF.Min(0.4f * size.Y, 1.35f);
        // The outline from above, with round corners; each point with the way out from there.
        var outline = new List<(Vector3 At, Vector3 Out)>();
        void Corner(int ahead, int left, float from)
        {
            const int steps = 9;
            for (int i = 0; i <= steps; i++)
            {
                var (sin, cos) = MathF.SinCos((from + 90f * i / steps) * MathF.PI / 180);
                outline.Add((new Vector3(ahead * (size.X / 2 - round) + round * cos, left * (size.Y / 2 - round) + round * sin, 0), new Vector3(cos, sin, 0)));
            }
        }
        // The straight stretches between the corners get points of their own, for the fingers.
        Corner(1, 1, 0);
        Corner(-1, 1, 90);
        Corner(-1, -1, 180);
        Corner(1, -1, 270);
        var fine = new List<(Vector3 At, Vector3 Out)>();
        for (int i = 0; i < outline.Count; i++)
        {
            var (a, b) = (outline[i], outline[(i + 1) % outline.Count]);
            int parts = Math.Max(1, (int)MathF.Round(Vector3.Distance(a.At, b.At) / 0.2f));
            for (int k = 0; k < parts; k++)
                fine.Add((Vector3.Lerp(a.At, b.At, (float)k / parts), Vector3.Normalize(Vector3.Lerp(a.Out, b.Out, (float)k / parts))));
        }
        // From the ground up: how high, and how far in from the outermost line.
        float low = -size.Z / 2, high = size.Z / 2;
        var levels = new (float Z, float In)[] { (low, 0.26f), (low + 0.36f * size.Z, 0.06f), (low + 0.42f * size.Z, 0.1f), (low + 0.52f * size.Z, 0.02f), (low + 0.65f * size.Z, 0), (low + 0.8f * size.Z, 0.05f), (high - 0.07f, 0.16f) };
        Vector3 P(int i, float z, float in_) => fine[i % fine.Count].At - in_ * fine[i % fine.Count].Out + z * Vector3.UnitZ;
        for (int i = 0; i < fine.Count; i++)
        {
            var way = fine[i].Out + fine[(i + 1) % fine.Count].Out;
            for (int k = 0; k + 1 < levels.Length; k++)
            {
                // Every other finger stands out a little.
                float a = k == 0 && i % 2 == 0 ? 0.045f : 0;
                model.Facing(P(i, levels[k].Z, levels[k].In + a), P(i + 1, levels[k].Z, levels[k].In + a), P(i + 1, levels[k + 1].Z, levels[k + 1].In), P(i, levels[k + 1].Z, levels[k + 1].In), way, k == 0 && i % 2 == 0 ? GroundPaint.Burnt : GroundPaint.Rubber);
            }
            // The edge of the deck that it hangs from, and in from there to the hull.
            model.Facing(P(i, high - 0.09f, 0.1f), P(i + 1, high - 0.09f, 0.1f), P(i + 1, high, 0.1f), P(i, high, 0.1f), way, GroundPaint.Side);
            model.Facing(P(i, high, 0.1f), P(i + 1, high, 0.1f), P(i + 1, high, 0.95f * round), P(i, high, 0.95f * round), Vector3.UnitZ, GroundPaint.SideDark);
        }
        return model;
    }

    /// <summary>One of the fans that push a hovercraft along, in its duct, with the rudders in the air behind it and a foot on the deck.</summary>
    /// <param name="blades">0 is taken for five.</param>
    public static GroundModel3D MakeThrustFan(Vector3 size, int blades, int left)
    {
        const int sides = 28;
        float round = MathF.Min(size.Y, size.Z) / 2, half = size.X / 2, inner = 0.9f * round, hub = 0.2f * round;
        var model = Fitting(round);
        // From the lip in front round the outside to the rear, and back inside.
        var ring = new (float X, float R)[] { (half, 0.95f * round), (0.8f * half, round), (-0.4f * half, 0.99f * round), (-half, 0.93f * round), (-half, 0.89f * round), (0.8f * half, inner), (half, 0.95f * round) };
        for (int i = 0; i < sides; i++)
        {
            Vector3 P(int k, int turn) { var (sin, cos) = MathF.SinCos(turn * MathF.Tau / sides); return new(ring[k].X, ring[k].R * cos, ring[k].R * sin); }
            var out_ = P(1, i) + P(1, i + 1);
            out_.X = 0;
            for (int k = 0; k + 1 < ring.Length; k++)
                model.Facing(P(k, i), P(k, i + 1), P(k + 1, i + 1), P(k + 1, i), k switch { 0 => out_ + round * Vector3.UnitX, 3 => -Vector3.UnitX, > 3 => -out_, _ => out_ }, k switch { 0 => GroundPaint.Canvas, 3 => GroundPaint.Dark, > 3 => GroundPaint.SideDark, _ => GroundPaint.Side });
        }
        model.Round(new(-0.5f * half, 0, 0), new(0.35f * half, 0, 0), 0.8f * hub, hub, GroundPaint.SideDark, sides: 16).Round(new(0.35f * half, 0, 0), new(0.8f * half, 0, 0), hub, 0.15f * hub, GroundPaint.Side, sides: 16);
        for (int blade = 0; blade < (blades > 0 ? blades : 5); blade++)
        {
            var (sin, cos) = MathF.SinCos(left * (blade * MathF.Tau / (blades > 0 ? blades : 5) + 0.2f));
            Vector3 way = new(0, sin, cos), across = new Vector3(0, cos, -sin) * left;
            Vector3 P(float out_, int edge) => 0.15f * half * Vector3.UnitX + out_ * way + edge * 0.13f * round * (0.8f * across + (0.75f - 0.5f * out_ / round) * Vector3.UnitX);
            foreach (int face in new[] { -1, 1 })
                model.Facing(P(0.9f * hub, -1), P(0.9f * hub, 1), P(0.96f * inner, 1), P(0.96f * inner, -1), face * (Vector3.UnitX - 0.5f * across), GroundPaint.Dark);
        }
        // Stays across the duct, and the rudders.
        foreach (var way in new[] { Vector3.UnitY, Vector3.UnitZ })
            model.Bar(-0.45f * half * Vector3.UnitX - 0.92f * inner * way, -0.45f * half * Vector3.UnitX + 0.92f * inner * way, 0.02f, GroundPaint.SideDark);
        foreach (float y in new[] { -0.42f, 0.42f })
            model.Box(new(-1.75f * half, y * round - 0.018f, -0.78f * round), new(-0.95f * half, y * round + 0.018f, 0.78f * round), GroundPaint.Side);
        return model.Box(new(-0.6f * half, -0.32f * round, -1.12f * round), new(0.6f * half, 0.32f * round, -0.93f * round), GroundPaint.SideDark, front: 0.1f, back: 0.1f, sides: 0.06f);
    }

    // ----- in a battle: X is ahead and the water is at 0 -----

    static GroundModel3D MakePatrolBoat() => new GroundModel3D { Pivot = new(1.1f, 0, 0), Muzzle = new(3.3f, 0, 1.95f), HeightM = 3.4f }
        .VesselHull(-4.4f, 1.2f, 4.8f, 0, 1.35f, -0.7f, -0.5f, 0.9f, 0)
        .Box(new(-2.6f, -0.95f, 0.9f), new(-0.2f, 0.95f, 2.3f), GroundPaint.Side, front: 0.4f, back: 0.2f, sides: 0.15f).Box(new(-2, -0.98f, 1.65f), new(-0.32f, 0.98f, 2.1f), GroundPaint.Glass, front: 0.15f, sides: 0.13f)
        .Pole(new(-1.9f, 0, 2.3f), new(-1.9f, 0, 3.4f), 0.06f, GroundPaint.SideDark).Box(new(-2, -0.7f, 3), new(-1.8f, 0.7f, 3.15f), GroundPaint.Canvas)
        .Box(new(0.5f, -0.6f, 0.9f), new(1.7f, 0.6f, 1.75f), GroundPaint.SideDark, true, 0.35f, 0.2f, 0.15f, GroundPaint.Side).Pole(new(1.4f, 0, 1.45f), new(3.3f, 0, 1.5f), 0.07f, GroundPaint.Metal, true);

    static GroundModel3D MakeGunboat() => new GroundModel3D { Pivot = new(1.7f, 0, 0), Muzzle = new(6, 0, 2.3f), HeightM = 5 }
        .VesselHull(-6.2f, 2.2f, 6.9f, 0, 1.9f, -1.2f, -0.9f, 1.3f, 0)
        .Box(new(-4.2f, -1.4f, 1.3f), new(-0.6f, 1.4f, 2.5f), GroundPaint.Side, front: 0.4f, back: 0.2f, sides: 0.15f).Box(new(-2.8f, -1.1f, 2.5f), new(-1, 1.1f, 3.5f), GroundPaint.Side, front: 0.3f, back: 0.1f, sides: 0.1f)
        .Box(new(-2.5f, -1.12f, 2.85f), new(-1.02f, 1.12f, 3.25f), GroundPaint.Glass, front: 0.12f, sides: 0.05f)
        .Pole(new(-2.6f, 0, 3.5f), new(-2.6f, 0, 5), 0.08f, GroundPaint.SideDark).Box(new(-2.7f, -0.9f, 4.5f), new(-2.5f, 0.9f, 4.7f), GroundPaint.Canvas).Box(new(-4, -0.4f, 2.5f), new(-3.2f, 0.4f, 3.3f), GroundPaint.Dark, back: 0.1f)
        .Box(new(0.5f, -1.15f, 1.3f), new(2.9f, 1.15f, 2.4f), GroundPaint.SideDark, true, 0.7f, 0.3f, 0.3f, GroundPaint.Side).Pole(new(2.5f, 0, 1.95f), new(6, 0, 2.1f), 0.12f, GroundPaint.Metal, true);

    static GroundModel3D MakeHovercraft() => new GroundModel3D { Pivot = new(0.9f, 0, 0), Muzzle = new(3.4f, 0, 2.3f), HeightM = 2.9f }
        .Box(new(-3.6f, -2, 0.05f), new(3.6f, 2, 0.55f), GroundPaint.Dark, front: -0.35f, back: -0.2f, sides: -0.25f).Box(new(-3.8f, -2.25f, 0.55f), new(3.95f, 2.25f, 0.95f), GroundPaint.Rubber, front: 0.5f, back: 0.3f, sides: 0.3f, top: GroundPaint.SideDark)
        .Box(new(-2.6f, -1.3f, 0.95f), new(2.6f, 1.3f, 1.35f), GroundPaint.Side, front: 0.5f, sides: 0.1f).Box(new(-1.2f, -0.9f, 1.35f), new(0.4f, 0.9f, 2.3f), GroundPaint.Side, front: 0.4f, back: 0.15f, sides: 0.12f)
        .Box(new(-0.8f, -0.92f, 1.75f), new(0.33f, 0.92f, 2.12f), GroundPaint.Glass, front: 0.16f, sides: 0.06f)
        .Box(new(0.5f, -0.45f, 1.35f), new(1.4f, 0.45f, 1.95f), GroundPaint.SideDark, true, 0.3f, 0.15f, 0.12f, GroundPaint.Side).Pole(new(1.2f, 0, 1.75f), new(3.2f, 0, 1.8f), 0.06f, GroundPaint.Metal, true)
        .Fan(new(-3, 0.95f, 2), 0.85f).Fan(new(-3, -0.95f, 2), 0.85f);

    /// <summary>A small fan in its duct, for the figures of a battle.</summary>
    GroundModel3D Fan(Vector3 at, float round) => Round(at - 0.35f * Vector3.UnitX, at + 0.35f * Vector3.UnitX, round, round, GroundPaint.SideDark, GroundPaint.Dark, 14).Round(at - 0.4f * Vector3.UnitX, at + 0.5f * Vector3.UnitX, 0.2f * round, 0.2f * round, GroundPaint.Metal, sides: 8);
}
