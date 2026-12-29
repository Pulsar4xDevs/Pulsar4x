using System;
using System.Linq;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>Walker legs, fans in tilting ducts, wings that beat, and the small rotor at the tail of a helicopter: what moves a unit and reaches far out of its hull.</summary>
internal sealed partial class GroundModel3D
{
    /// <summary>
    /// The legs of one side: each with a hip on the side of the hull, a thigh down to a knee, a shin back under the hip, and a foot flat on the ground. Those in front bend forward and
    /// those behind to the rear, and the ones between them outwards, so that none is in the way of another. A leg alone on its side bends forward.
    /// </summary>
    /// <param name="size">The room for them: from the hull outwards, and from the ground to the top of the hips.</param>
    /// <param name="apart">From one hip to the next.</param>
    /// <param name="hip">The height of the hips over the ground.</param>
    /// <param name="footM">How long a foot is; it is 0.7 of that wide.</param>
    /// <summary>How much of the old outward bend of the knees and feet is kept.</summary>
    const float Tuck = 0.35f;

    /// <summary>How far the middle of a hip is from the side of the hull: just enough for the hip and the thigh round it, and never further out than it was.</summary>
    public static float HipOutM(float hip) => MathF.Min(0.42f * (0.3f + 0.24f * hip), 1.05f * (0.055f * hip + 0.05f) + 0.01f);

    public static GroundModel3D MakeLegs(Vector3 size, int legs, float apart, float hip, float footM, int left)
    {
        var model = Fitting(size.Z / 2);
        float ground = -size.Z / 2, wall = -left * size.Y / 2, thick = 0.055f * hip + 0.05f;
        // How far out from the side of the hull each part of a leg stands: the hip close beside it, and the knees and feet only a little further out.
        float splay = 0.3f + 0.24f * hip, hipOut = HipOutM(hip);
        float joint = 1.45f * thick, ankle = 0.16f * footM + 0.8f * thick;
        for (int i = 0; i < legs; i++)
        {
            float x = ((legs - 1) / 2f - i) * apart, bend = legs == 1 ? 1 : 1 - 2f * i / (legs - 1);
            float step = 0.26f * hip * bend;
            if (legs > 1)
                step = Math.Clamp(step, -0.42f * apart, 0.42f * apart);
            float Out(float share) => wall + left * (hipOut + (share - 0.42f) * splay * Tuck);
            var top = new Vector3(x, Out(0.42f), ground + hip);
            var knee = new Vector3(x + step, Out(0.62f + 0.2f * (1 - MathF.Abs(bend))), ground + 0.54f * hip);
            var foot = new Vector3(x + 0.12f * step, Out(0.56f), ground + ankle);

            // The hip turns in a housing on the side of the hull.
            model.Drum(x, top.Z, wall - left * 0.052f, Out(0.2f), 1.35f * joint, GroundPaint.SideDark, GroundPaint.Metal).Drum(x, top.Z, Out(0.18f), top.Y + left * 1.25f * thick, joint, GroundPaint.Side, GroundPaint.Metal);
            // The thigh, broad at the hip, in a plate of armour, and the shin with one in front of it.
            Vector3 down = Vector3.Normalize(knee - top), on = Vector3.Normalize(foot - knee);
            model.Round(top, knee, 1.05f * thick, 0.8f * thick, GroundPaint.SideDark, sides: 14).Round(top + 0.16f * (knee - top), top + 0.78f * (knee - top), 1.5f * thick, 1.15f * thick, GroundPaint.Side, GroundPaint.SideDark, 8)
                .Round(knee, foot, 0.8f * thick, 0.6f * thick, GroundPaint.SideDark, sides: 14).Round(knee + 0.16f * (foot - knee), knee + 0.74f * (foot - knee), 1.15f * thick, 0.85f * thick, GroundPaint.Side, GroundPaint.SideDark, 8);
            // The knee, and the pistons that move it.
            model.Drum(knee.X, knee.Z, knee.Y - 1.2f * thick, knee.Y + 1.2f * thick, joint, GroundPaint.Metal, GroundPaint.SideDark);
            float behind = bend < 0 ? 1 : -1;
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 off = new(behind * 1.35f * thick, side * 0.55f * thick, 0), from = top + 0.32f * (knee - top) + off, to = knee + 0.34f * (foot - knee) + off;
                model.Round(from, Vector3.Lerp(from, to, 0.55f), 0.34f * thick, GroundPaint.SideDark).Round(Vector3.Lerp(from, to, 0.5f), to, 0.2f * thick, GroundPaint.Metal)
                    .Bar(from, from - off with { Y = 0 }, 0.16f * thick, GroundPaint.Metal).Bar(to, to - off with { Y = 0 }, 0.16f * thick, GroundPaint.Metal);
            }
            // The foot: a pad with toes in front and a heel, on a joint of its own.
            float half = footM / 2, across = 0.35f * footM, sole = ground + 0.07f * footM, pad = ground + 0.2f * footM;
            model.Drum(foot.X, foot.Z, foot.Y - 1.05f * thick, foot.Y + 1.05f * thick, 0.85f * thick, GroundPaint.Metal, GroundPaint.SideDark)
                .Box(new(foot.X - half, foot.Y - across, ground), new(foot.X + half, foot.Y + across, sole), GroundPaint.Dark)
                .Box(new(foot.X - 0.94f * half, foot.Y - 0.94f * across, sole), new(foot.X + 0.94f * half, foot.Y + 0.94f * across, pad), GroundPaint.Side, front: 0.5f * half, back: 0.4f * half, sides: 0.3f * across);
            foreach (int toe in new[] { -1, 0, 1 })
                model.Box(new(foot.X + 0.7f * half, foot.Y + (0.62f * toe - 0.22f) * across, ground), new(foot.X + 1.18f * half, foot.Y + (0.62f * toe + 0.22f) * across, ground + 0.13f * footM), GroundPaint.SideDark, front: 0.25f * half);
        }
        return model;
    }

    /// <summary>A fan in its duct, which hangs on the stub of a wing and tilts about it: blowing down, as it hovers.</summary>
    /// <param name="size">The duct over all: ahead, across and high.</param>
    /// <param name="hub">Of the housing in the middle, with the gears.</param>
    /// <param name="reverse">Its fan turns the other way.</param>
    public static GroundModel3D MakeFanPod(Vector3 size, Vector3 hub, float bladeM, int blades, int left, bool reverse)
    {
        float round = size.X / 2, half = size.Z / 2, inside = bladeM + 0.015f;
        var model = Fitting(half);
        // The section of the duct, from its lip over the outside down and back up inside. It draws in air over a round lip.
        float wall = round - inside;
        Vector2[] section = { new(inside + 0.55f * wall, half), new(inside + 0.85f * wall, 0.86f * half), new(round, 0.55f * half), new(round, -0.1f * half), new(inside + 0.45f * wall, -half), new(inside + 0.2f * wall, -half),
            new(inside, -0.4f * half), new(inside, 0.45f * half), new(inside + 0.12f * wall, 0.8f * half), new(inside + 0.3f * wall, 0.95f * half) };
        const int around = 40;
        for (int i = 0; i < around; i++)
        {
            var (sinA, cosA) = MathF.SinCos(i * MathF.Tau / around);
            var (sinB, cosB) = MathF.SinCos((i + 1) * MathF.Tau / around);
            for (int k = 0; k < section.Length; k++)
            {
                Vector2 a = section[k], b = section[(k + 1) % section.Length], along = b - a;
                // The section goes round with its outside to the left of the way down.
                Vector3 outwards = new(-along.Y * (cosA + cosB), -along.Y * (sinA + sinB), 2 * along.X);
                model.Facing(new(a.X * cosA, a.X * sinA, a.Y), new(b.X * cosA, b.X * sinA, b.Y), new(b.X * cosB, b.X * sinB, b.Y), new(a.X * cosB, a.X * sinB, a.Y), outwards,
                    k is 0 or 9 ? GroundPaint.Metal : k is 5 or 6 or 7 or 8 ? GroundPaint.Dark : k == 2 && i % 10 is 0 ? GroundPaint.SideDark : GroundPaint.Side);
            }
        }
        // The hub with its spinner, on four struts under the fan.
        float middle = MathF.Min(hub.X / 2, 0.3f * bladeM), disc = 0.32f * half;
        model.Round(new(0, 0, -0.75f * half), new(0, 0, disc - 0.1f * half), 0.75f * middle, middle, GroundPaint.SideDark, sides: 20).Round(new(0, 0, disc - 0.1f * half), new(0, 0, disc + 0.2f * half), middle, 0.9f * middle, GroundPaint.Metal, sides: 20)
            .Round(new(0, 0, disc + 0.2f * half), new(0, 0, disc + 0.62f * half), 0.9f * middle, 0.15f * middle, GroundPaint.Side, sides: 20).Round(new(0, 0, -0.75f * half), new(0, 0, -1.05f * half), 0.75f * middle, 0.2f * middle, GroundPaint.SideDark, sides: 20);
        for (int i = 0; i < 4; i++)
        {
            var (sin, cos) = MathF.SinCos((i + 0.5f) * MathF.Tau / 4);
            model.Bar(new(0.6f * middle * cos, 0.6f * middle * sin, -0.45f * half), new((inside + 0.2f * wall) * cos, (inside + 0.2f * wall) * sin, -0.45f * half), 0.09f * half, GroundPaint.Metal);
        }
        int turn = reverse ? -1 : 1;
        for (int blade = 0; blade < blades; blade++)
        {
            var (sin, cos) = MathF.SinCos(blade * MathF.Tau / blades + 0.2f);
            Vector3 way = new(cos, sin, 0), across = turn * new Vector3(-sin, cos, 0);
            float chord = MathF.Min(0.34f * bladeM, 2.4f * bladeM / blades);
            // Broad and twisted: flatter at its tip.
            (Vector3 Middle, Vector3 Edge, Vector3 Up) Section(float along)
            {
                float out_ = 0.85f * middle + along * (bladeM - 0.85f * middle);
                var (up, flat) = MathF.SinCos(0.8f - 0.45f * along);
                return (way * out_ + new Vector3(0, 0, disc), chord * (0.4f + 0.12f * along) * (flat * across + up * Vector3.UnitZ), 0.018f * bladeM * (1 - 0.6f * along) * (flat * Vector3.UnitZ - up * across));
            }
            const int stretches = 3;
            for (int k = 0; k < stretches; k++)
            {
                var (from, to) = (Section((float)k / stretches), Section((k + 1f) / stretches));
                foreach (int edge in new[] { -1, 1 })
                    foreach (int up in new[] { -1, 1 })
                        model.Facing(from.Middle + edge * from.Edge, to.Middle + edge * to.Edge, to.Middle + up * to.Up, from.Middle + up * from.Up, 0.02f * edge * from.Edge + up * from.Up, k == stretches - 1 ? GroundPaint.Canvas : GroundPaint.Metal);
            }
        }
        // What tilts it, where the stub of the wing ends.
        float inner = -left * round;
        return model.Drum(0, 0, inner - left * 0.02f, inner + left * 0.9f * wall, 0.42f * half, GroundPaint.Metal, GroundPaint.SideDark).Box(new(-0.2f * round, MathF.Min(inner, inner + left * 0.5f * wall), -0.5f * half), new(0.2f * round, MathF.Max(inner, inner + left * 0.5f * wall), 0.5f * half), GroundPaint.SideDark);
    }

    /// <summary>
    /// A wing that beats, seen as it goes up: a shoulder on the back of the body, an arm to a joint, and beyond it a long slender blade of thin skin between a spar at the front and ribs.
    /// </summary>
    /// <param name="root">The size of the shoulder, whose middle is at 0.</param>
    /// <param name="chordM">How deep the blade is where it is deepest.</param>
    /// <param name="sweep">How far ahead its tip is, for each metre out. Less than 0: to the rear.</param>
    /// <param name="rise">How steeply it goes up from the shoulder, for each metre out.</param>
    public static GroundModel3D MakeBeatingWing(Vector3 root, float spanM, float chordM, float sweep, float rise, int left)
    {
        var half = root / 2;
        float thick = 0.011f * spanM + 0.012f, elbow = 0.2f;
        var model = Fitting(half.Z).Box(new(-half.X, -half.Y, -half.Z), new(half.X, half.Y, 0.35f * half.Z), GroundPaint.SideDark, front: 0.25f * half.X, back: 0.25f * half.X, sides: 0.1f * half.Y)
            // The shaft that it beats about lies along the body.
            .Round(new(-0.8f * half.X, 0, 0.45f * half.Z), new(0.8f * half.X, 0, 0.45f * half.Z), 0.36f * half.Z, 0.36f * half.Z, GroundPaint.Metal, GroundPaint.SideDark, 16);
        foreach (float x in new[] { -0.62f, 0.62f })
            model.Round(new((x - 0.12f) * half.X, 0, 0.45f * half.Z), new((x + 0.12f) * half.X, 0, 0.45f * half.Z), 0.52f * half.Z, 0.52f * half.Z, GroundPaint.Side, sides: 16);

        // Straight as far as the joint and bent down a little beyond it, like the wing of an insect under load.
        Vector3 At(float along) => new(sweep * spanM * along, left * spanM * along, 0.45f * half.Z + spanM * (rise * along - 0.55f * rise * MathF.Max(0, along - elbow) * MathF.Max(0, along - elbow)));
        float Chord(float along) => chordM * (0.28f + 0.72f * MathF.Sin(MathF.PI * MathF.Min(1, 0.12f + 0.62f * (along - elbow) / (1 - elbow))));
        // The arm: two bars that twist the blade, and the joint.
        Vector3 joint = At(elbow), fore = new(0.3f * half.X, 0, 0);
        model.Round(At(0.01f) + fore, joint + 0.3f * fore, 1.9f * thick, 1.4f * thick, GroundPaint.SideDark).Round(At(0.01f) - 1.6f * fore, joint - new Vector3(0.45f * Chord(elbow), 0, 0), 1.1f * thick, 0.9f * thick, GroundPaint.Metal)
            .Round(joint - new Vector3(0.55f * Chord(elbow), 0, 0), joint + new Vector3(0.18f * Chord(elbow) + thick, 0, 0), 1.7f * thick, 1.7f * thick, GroundPaint.Metal, GroundPaint.SideDark, 14);

        // A quarter of the blade is before the line that it turns about, where the spar is. It is arched, so that it holds air.
        const int stretches = 14;
        Vector3 On(float along, float back)
        {
            float chord = Chord(along);
            return At(along) + new Vector3((0.22f - back) * chord, 0, 0.09f * chord * MathF.Sin(MathF.PI * back) - 0.1f * chord * back);
        }
        float Along(int k) => elbow + (1 - elbow) * k / stretches;
        float skin = 0.12f * thick;
        for (int k = 0; k < stretches; k++)
        {
            float a = Along(k), b = Along(k + 1);
            for (int i = 0; i < 4; i++)
                foreach (int up in new[] { -1, 1 })
                {
                    Vector3 off = new(0, 0, up * skin);
                    model.Facing(On(a, i / 4f) + off, On(b, i / 4f) + off, On(b, (i + 1) / 4f) + off, On(a, (i + 1) / 4f) + off, new(0, 0, up), k == stretches - 1 ? GroundPaint.Side : GroundPaint.Canvas);
                }
            // The spar gets thinner to the tip; the rear edge is a wire.
            model.Round(On(a, 0.05f), On(b, 0.05f), thick * (1.25f - 0.9f * k / stretches), thick * (1.25f - 0.9f * (k + 1) / stretches), GroundPaint.SideDark, sides: 8).Pole(On(a, 1), On(b, 1), 0.22f * thick, GroundPaint.SideDark);
        }
        for (int k = 0; k <= stretches; k++)
            for (int i = 0; i < 4; i++)
                model.Pole(On(Along(k), 0.05f + 0.95f * i / 4), On(Along(k), 0.05f + 0.95f * (i + 1) / 4), 0.36f * thick, GroundPaint.SideDark);
        // Two veins that run out along it.
        foreach (float back in new[] { 0.35f, 0.65f })
            for (int k = 0; k < stretches; k++)
                model.Pole(On(Along(k), back), On(Along(k + 1), back), 0.26f * thick, GroundPaint.Dark);
        return model;
    }

    /// <summary>The small rotor on the side of a tail boom, whose blades go round in the plane of the boom.</summary>
    public static GroundModel3D MakeTailRotor(float radius, int left)
    {
        var model = Fitting(radius).Drum(0, 0, -left * 0.12f, left * 0.03f, 0.13f * radius, GroundPaint.SideDark).Drum(0, 0, left * 0.03f, left * 0.07f, 0.09f * radius, GroundPaint.Metal);
        for (int i = 0; i < 4; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 4 + 0.35f);
            Vector3 way = new(cos, 0, sin), across = new Vector3(-sin, 0, cos) * 0.1f * radius, thin = new(0, 0.012f * radius + 0.003f, 0);
            foreach (var (from, to, paint) in new[] { (0.08f, 0.86f, GroundPaint.Dark), (0.86f, 1f, GroundPaint.Canvas) })
            {
                foreach (int side in new[] { -1, 1 })
                {
                    model.Facing(way * from * radius - across + side * thin, way * to * radius - across + side * thin, way * to * radius + across + side * thin, way * from * radius + across + side * thin, side * Vector3.UnitY, paint);
                    model.Facing(way * from * radius + side * across - thin, way * to * radius + side * across - thin, way * to * radius + side * across + thin, way * from * radius + side * across + thin, side * across, paint);
                }
            }
            model.Facing(way * radius - across - thin, way * radius + across - thin, way * radius + across + thin, way * radius - across + thin, way, GroundPaint.Canvas);
        }
        return model;
    }
}
