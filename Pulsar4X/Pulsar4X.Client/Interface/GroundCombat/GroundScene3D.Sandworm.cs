using System;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// The sandworms of a clash. A body is a chain of stiff rings with a joint between each two, and the joints follow the way that it goes: along its path under the sand, as a ridge with dust over
/// it, and out of the sand and back in an arch where it comes up at somebody.
/// </summary>
internal sealed partial class GroundScene3D
{
    const int Round_ = 14;
    static readonly Vector3 Hide = new(0.50f, 0.37f, 0.25f), Belly = new(0.66f, 0.54f, 0.39f), Gum = new(0.52f, 0.20f, 0.16f), Tooth = new(0.95f, 0.91f, 0.78f), Sand = new(0.80f, 0.66f, 0.44f);
    /// <summary>Along a ring from its front joint: where, and how thick it is there against the body. It is drawn in at the joint, and has two folds.</summary>
    static readonly (float At, float Thick)[] Folds = { (0, 0.80f), (0.10f, 0.97f), (0.22f, 1), (0.36f, 1), (0.41f, 0.94f), (0.46f, 1), (0.66f, 1), (0.71f, 0.94f), (0.76f, 1), (0.92f, 0.97f) };

    /// <summary>How many times its true size a worm is drawn. It is large enough to be seen from afar, so this grows less than that of the others.</summary>
    float WormSize => MathF.Max(1, 0.3f * _size);

    void Sandworms(float seconds)
    {
        foreach (var (at, age) in _player.Wormsign())
        {
            float size = WormSize, turn = GroundRelief.Chance((int)(at.XM * 7 + at.YM * 3)), aside = GroundRelief.Chance((int)(at.XM * 3 + at.YM * 11), 1) - 0.5f;
            var puff = _relief.On((float)at.XM + 14 * aside * size, (float)at.YM + 14 * (turn - 0.5f) * size, (3 + 26 * age) * size);
            _raster.Cloud(puff, (7 + 17 * age) * size, new Vector4(Sand, 0.62f * (1 - age) * MathF.Min(1, 0.35f + 8 * age)), turn);
        }
        for (int i = 0; i < _clash.Groups.Count; i++)
        {
            if (_clash.Groups[i].Beast is not { } beast)
                continue;
            double at = _player.At;
            bool dead = _clash.Frames[Math.Min((int)Math.Floor(at + 0.45), _clash.Beats)][i].Fit == 0;
            float size = WormSize, length = (float)beast.LengthM * size;
            // The first is the head.
            var behind = Enumerable.Range(0, beast.Rings + 2).Select(joint => joint * (double)length / (beast.Rings + 1)).ToArray();
            if (_player.Breach(i, at) is { } breach)
                ComesUp(beast, breach, behind, length, at, seconds, dead);
            else if (_player.Burrows(i, at))
            {
                // It comes up from deeper down, and goes there again.
                double near = _clash.Breaches.Where(b => b.Group == i).Select(b => at < b.From ? b.From - at : at - b.To).Append(1).Min();
                float up = Math.Clamp((float)near / 0.08f, 0, 1);
                var lies = _player.WormLies(i, at, behind);
                Body(beast, lies.Select((p, j) => _relief.On(p.X, p.Y, -(1.05f - 0.42f * up) * Thick(beast, j * length / (behind.Length - 1)))).ToArray(), length, 1, 0);
            }
            else if (_placed.TryGetValue(i, out var placed) && !placed.Shown.LastSeen)
            {
                var lies = _player.WormLies(i, at, behind);
                Body(beast, lies.Select((p, j) => Winds(beast, p, j, behind.Length, length, seconds)).ToArray(), length, 0, 0.3f);
            }
        }
    }

    /// <summary>Half of how thick it is, as it is drawn, so far behind its mouth.</summary>
    float Thick(GroundBeastView beast, float behind)
    {
        double at = Math.Clamp(behind / WormSize, 0, beast.LengthM);
        for (int i = 1; i < beast.Girth.Count; i++)
            if (at <= beast.Girth[i].BehindM + 1e-3)
            {
                var (a, b) = (beast.Girth[i - 1], beast.Girth[i]);
                return WormSize * (float)(a.RadiusM + (b.RadiusM - a.RadiusM) * (at - a.BehindM) / (b.BehindM - a.BehindM));
            }
        return WormSize * (float)beast.Girth[^1].RadiusM;
    }

    /// <summary>A joint of one that lies on the ground, half sunk into it.</summary>
    Vector3 Winds(GroundBeastView beast, Vector2 at, int joint, int joints, float length, float seconds)
    {
        float along = (float)joint / (joints - 1);
        return _relief.On(at.X, at.Y, 0.7f * Thick(beast, along * length) + 0.02f * length * MathF.Max(0, MathF.Sin(along * 9 - seconds * 1.5f)) * (1 - along));
    }

    /// <summary>Out of the sand under its prey, over in an arch and down again head first. One that can no longer go down falls over, and lies there.</summary>
    void ComesUp(GroundBeastView beast, GroundBreachView breach, double[] behind, float length, double at, float seconds, bool dead)
    {
        float since = (float)(at - breach.From), lasts = double.IsInfinity(breach.To) ? 0.6f : (float)Math.Max(0.05, breach.To - breach.From), falls = double.IsInfinity(breach.To) ? Smooth((since - 0.3f) / 0.15f) : 0;
        var ahead = _player.Ahead(breach.Group, breach.From);
        var from = new Vector2((float)breach.XM, (float)breach.YM);
        float half = 0.25f * length, high = 0.29f * length;
        Vector2 to = from + 2 * half * ahead;
        float groundFrom = _relief.HeightAt(from.X, from.Y), groundTo = _relief.HeightAt(to.X, to.Y);

        // How long the arch is, up to each part of it.
        const int parts = 48;
        Vector3 Arch(float turn) => new Vector3(from + ahead * half * (1 - MathF.Cos(turn)), groundFrom + (groundTo - groundFrom) * (1 - MathF.Cos(turn)) / 2 + high * MathF.Sin(turn));
        var along = new float[parts + 1];
        for (int i = 1; i <= parts; i++)
            along[i] = along[i - 1] + Vector3.Distance(Arch((i - 1) * MathF.PI / parts), Arch(i * MathF.PI / parts));
        float whole = along[parts];
        Vector3 On(float way)
        {
            if (way <= 0)
                return new Vector3(from, groundFrom + way);
            if (way >= whole)
                return new Vector3(to, groundTo - (way - whole));
            int i = Array.FindIndex(along, l => l >= way);
            return Arch((i - 1 + (way - along[i - 1]) / (along[i] - along[i - 1])) * MathF.PI / parts);
        }

        float rise = MathF.Min(0.14f, 0.3f * lasts), plunge = 0.62f * lasts;
        float head = since < rise ? -0.06f * length + (0.66f * whole + 0.06f * length) * Smooth(since / rise)
            : since < plunge || double.IsInfinity(breach.To) ? whole * (0.66f + 0.12f * MathF.Min(1, (since - rise) / (plunge - rise)))
            : whole * 0.78f + (0.22f * whole + length) * MathF.Pow((since - plunge) / (lasts - plunge), 1.4f);
        float open = since < rise ? 1 : MathF.Max(0.25f, 1 - (since - rise) / 0.1f);
        var across = new Vector2(-ahead.Y, ahead.X);
        var joints = behind.Select((b, j) =>
        {
            var arch = On(head - (float)b);
            if (falls <= 0)
                return arch;
            var place = from + ahead * (0.45f * length - (float)b) + across * 0.045f * length * MathF.Sin((float)b / length * 7 + (dead ? 0 : 0.25f * MathF.Sin(seconds)));
            return Vector3.Lerp(arch, Winds(beast, place, j, behind.Length, length, dead ? 0 : seconds), falls);
        }).ToArray();
        Body(beast, joints, length, 0, dead ? 0.5f : open, dead);

        // Sand is thrown up where it comes out, runs down its sides, and again where it goes in.
        void Throws(Vector2 place, float ground, float age, int salt)
        {
            if (age is < 0 or > 1)
                return;
            for (int i = 0; i < 20; i++)
            {
                float turn = (i + GroundRelief.Chance(salt, i)) * MathF.Tau / 20, off = (0.05f + 0.17f * MathF.Sqrt(age) * (0.5f + GroundRelief.Chance(salt + 1, i))) * length, up = (0.02f + 0.55f * GroundRelief.Chance(salt + 2, i) * (age - 0.9f * age * age)) * length;
                _raster.Cloud(new Vector3(place.X + off * MathF.Cos(turn), place.Y + off * MathF.Sin(turn), ground + up), (0.035f + 0.07f * age) * length, new Vector4(Sand, 0.75f * (1 - age)), GroundRelief.Chance(salt, i + 40));
            }
        }
        Throws(from, groundFrom, since / 0.3f, breach.Group * 31 + (int)breach.From);
        if (!double.IsInfinity(breach.To))
            Throws(to, groundTo, (since - plunge) / 0.3f, breach.Group * 37 + (int)breach.From);
        if (falls <= 0)
            for (int i = 0; i < 8; i++)
            {
                float turn = i * MathF.Tau / 8, r = 1.1f * Thick(beast, 0.3f * length);
                _raster.Cloud(new Vector3(from.X + r * MathF.Cos(turn), from.Y + r * MathF.Sin(turn), groundFrom + 0.2f * r), 0.7f * r, new Vector4(Sand, 0.5f), GroundRelief.Chance(i, 77));
            }
    }

    static float Smooth(float share) => Math.Clamp(share, 0, 1) is var s ? s * s * (3 - 2 * s) : 0;

    /// <summary>The whole body, through its joints from the mouth to the tail. Each ring is straight, and bends against the next.</summary>
    /// <param name="sand">How much sand is over it, 0 to 1.</param>
    /// <param name="open">How wide its mouth is open, 0 to 1.</param>
    void Body(GroundBeastView beast, Vector3[] joints, float length, float sand, float open, bool dead = false)
    {
        int rings = joints.Length - 1;
        var ways = Enumerable.Range(0, rings).Select(i => Vector3.Normalize(joints[i] - joints[i + 1])).ToArray();
        var left = Vector3.Cross(Vector3.UnitZ, ways[0]);
        left = left.Length() > 0.2f ? Vector3.Normalize(left) : Vector3.UnitY;
        var before = new Vector3[Round_];
        var now = new Vector3[Round_];
        (Vector3 Left, Vector3 Up) mouth = default;
        float last = 1;
        for (int ring = 0, section = 0; ring < rings; ring++)
            foreach (var (at, thick) in ring < rings - 1 ? Folds : Folds.Append((1f, 0.3f)))
            {
                var way = at == 0 && ring > 0 ? Vector3.Normalize(ways[ring - 1] + ways[ring]) : ways[ring];
                // It does not twist from one to the next.
                left = Vector3.Normalize(left - way * Vector3.Dot(left, way));
                var up = Vector3.Cross(way, left);
                if (section == 0)
                    mouth = (left, up);
                var middle = Vector3.Lerp(joints[ring], joints[ring + 1], at);
                float radius = Thick(beast, (ring + at) * length / rings) * (section == 0 ? 1 : thick);
                for (int k = 0; k < Round_; k++)
                {
                    float turn = k * MathF.Tau / Round_;
                    now[k] = middle + radius * (MathF.Cos(turn) * left + MathF.Sin(turn) * up);
                }
                for (int k = 0; k < Round_ && section > 0; k++)
                {
                    int next = (k + 1) % Round_;
                    var normal = Vector3.Normalize(Vector3.Cross(now[k] - before[k], now[next] - before[k]));
                    var colour = Vector3.Lerp(Belly, Hide, Math.Clamp(0.5f + 0.9f * normal.Z, 0, 1)) * (0.9f + 0.2f * GroundRelief.Chance(section * 17 + k, 3)) * (MathF.Min(thick, last) < 0.96f ? 0.66f : 1) * (dead ? 0.6f : 1);
                    colour = Vector3.Lerp(colour, Sand * (0.96f + 0.08f * GroundRelief.Chance(section + 31 * k, 4)), sand) * (GroundRelief.Light(normal) * 1.15f);
                    _raster.Solid(before[k], now[k], now[next], colour);
                    _raster.Solid(before[k], now[next], before[next], colour);
                }
                (before, now, last) = (now, before, thick);
                section++;
            }
        if (sand < 1)
            Maw(joints[0], ways[0], mouth.Left, mouth.Up, Thick(beast, 0), open);
    }

    /// <summary>The mouth: a throat with rows of teeth all round, behind three lips that open.</summary>
    void Maw(Vector3 at, Vector3 way, Vector3 left, Vector3 up, float radius, float open)
    {
        const int round = 24;
        // Ahead of the mouth, and out from its middle, as shares of how wide it is.
        Vector3 On(float ahead, float out_, float turn) => at + radius * (ahead * way + out_ * (MathF.Cos(turn) * left + MathF.Sin(turn) * up));
        void Both(Vector3 a, Vector3 b, Vector3 c, Vector3 outside, Vector3 inside)
        {
            float light = GroundRelief.Light(Vector3.Normalize(Vector3.Cross(b - a, c - a)));
            _raster.Solid(a, b, c, outside * (light * 1.1f));
            _raster.Solid(a, c, b, inside * (light * 1.1f));
        }
        (float Ahead, float Out, Vector3 Colour)[] throat = { (0, 1, Hide), (0.10f, 0.88f, Gum), (-0.35f, 0.74f, Gum * 0.75f), (-0.9f, 0.55f, Gum * 0.4f), (-1.6f, 0.3f, Gum * 0.12f), (-1.7f, 0, Vector3.Zero) };
        for (int i = 1; i < throat.Length; i++)
            for (int k = 0; k < round; k++)
            {
                float a = k * MathF.Tau / round, b = (k + 1) * MathF.Tau / round;
                Vector3 p = On(throat[i - 1].Ahead, throat[i - 1].Out, a), q = On(throat[i - 1].Ahead, throat[i - 1].Out, b), r = On(throat[i].Ahead, throat[i].Out, b), s = On(throat[i].Ahead, throat[i].Out, a);
                _raster.Solid(p, q, r, throat[i].Colour);
                _raster.Solid(p, r, s, throat[i].Colour);
            }
        foreach (var (ahead, out_, teeth) in new[] { (0.08f, 0.88f, 30), (-0.2f, 0.78f, 24), (-0.55f, 0.66f, 18) })
            for (int i = 0; i < teeth; i++)
            {
                float turn = i * MathF.Tau / teeth, wide = 0.36f * MathF.Tau / teeth;
                Both(On(ahead, out_, turn - wide), On(ahead, out_, turn + wide), On(ahead + 0.26f, out_ - 0.34f, turn), Tooth, Tooth * 0.85f);
            }
        for (int lip = 0; lip < 3; lip++)
        {
            float middle = MathF.PI / 2 + lip * MathF.Tau / 3;
            // From the rim to its tip: shut, the three meet before the mouth.
            Vector3 Lip(float share, float aside) => On(1.15f * share * (1 - 0.35f * open * share), 1 + share * (-0.95f + 1.6f * open) - 0.12f * share * share, middle + aside * MathF.Tau / 6.2f * (1 - MathF.Pow(share, 1.8f) * 0.93f));
            const int steps = 4, wide = 6;
            for (int i = 0; i < steps; i++)
                for (int j = 0; j < wide; j++)
                {
                    float s = (float)i / steps, t = (i + 1f) / steps, a = 2f * j / wide - 1, b = 2f * (j + 1) / wide - 1;
                    Vector3 p = Lip(s, a), q = Lip(s, b), r = Lip(t, b), u = Lip(t, a);
                    Both(p, r, q, Gum, Hide);
                    Both(p, u, r, Gum, Hide);
                }
            // Smaller teeth along the edges of the lips, which point in.
            for (int i = 0; i < 9; i++)
                foreach (int edge in new[] { -1, 1 })
                {
                    float s = 0.05f + i * 0.1f;
                    Vector3 root = Lip(s, edge * 0.97f), further = Lip(s + 0.07f, edge * 0.97f), axis = at + radius * (0.5f + s) * way;
                    Both(root, further, (root + further) / 2 + 0.17f * radius * Vector3.Normalize(axis - root), Tooth, Tooth * 0.85f);
                }
        }
    }
}
