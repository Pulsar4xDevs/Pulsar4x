using System;
using System.Collections.Generic;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>What guards a place on the body: nothing, fibre, or plates, which may have fibre under them.</summary>
internal enum SoldierGuard : byte { None, Soft, Plate }

/// <summary>What a soldier has on the back.</summary>
internal enum SoldierPack : byte { Supplies, Radio, Charges, Medicine, Tools }

/// <summary>What there is to be seen of what a soldier wears and carries, without anything drawn.</summary>
internal sealed record SoldierLook
{
    /// <summary>Head to legs. The arms are guarded by the sides of a vest too.</summary>
    public SoldierGuard Head { get; init; }
    public SoldierGuard Face { get; init; }
    public SoldierGuard Chest { get; init; }
    public SoldierGuard Back { get; init; }
    public SoldierGuard Belly { get; init; }
    public SoldierGuard Arms { get; init; }
    public SoldierGuard Legs { get; init; }
    /// <summary>There is fibre on the chest, under the plates or alone.</summary>
    public bool Vest { get; init; }
    /// <summary>Of the plate on the chest: a thick one is seen to be thicker.</summary>
    public float PlateMm { get; init; }
    /// <summary>In a suit with air of its own.</summary>
    public bool Sealed { get; init; }
    /// <summary>In power armour: how much further out the arms, the legs and the weapon are.</summary>
    public float BulkM { get; init; }
    /// <summary>What there is on the back before the first pack.</summary>
    public float PackDeepM { get; init; }
    public bool Glasses { get; init; }
    public int Grenades { get; init; }
    public float AmmunitionKg { get; init; }
    public IReadOnlyList<(SoldierPack Kind, float Kg)> Packs { get; init; } = Array.Empty<(SoldierPack, float)>();
}

/// <summary>
/// The soldier of the unit designer from outside: standing with the weapon in both hands, in the armour that the design has and where it has it. It is for the looks
/// only: the damage engine shoots at the body plan, and the cutaway shows that.
/// </summary>
internal sealed partial class GroundModel3D
{
    /// <summary>How tall the soldier is that the lengths here are for.</summary>
    const float InfantryM = 1.8f;
    const float UpperArmM = 0.29f, ForearmM = 0.27f, LongThighM = 0.43f, LongShinM = 0.42f;
    /// <summary>The stance: a little turned to the right, with the left shoulder in front, and leaning ahead by a hair.</summary>
    static readonly Vector3 Hips = new(0, 0, 0.92f), Spine = Vector3.Normalize(new Vector3(0.05f, 0, 1)), ChestLeft = Vector3.Normalize(new Vector3(0.24f, 1, 0)), ChestAhead = Vector3.Normalize(Vector3.Cross(ChestLeft, Spine));

    /// <summary>The limbs of a soldier of the usual height, legs before arms and right before left: what goes on over them is put there.</summary>
    readonly List<(Vector3 From, Vector3 Joint, Vector3 End, Vector3 Side)> _limbs = new();

    /// <summary>A slice through a round body: half as wide and as deep, and how square it is, 2 for an ellipse.</summary>
    readonly record struct Slice(Vector3 At, Vector3 Across, Vector3 Over, float Wide, float Deep, float Square = 2.3f);

    /// <summary>A skin round slices, closed at both ends.</summary>
    GroundModel3D Loft(GroundPaint paint, params Slice[] slices)
    {
        const int sides = 18;
        static Vector3 P(Slice s, int i)
        {
            var (sin, cos) = MathF.SinCos((i + 0.5f) * MathF.Tau / sides);
            float Pushed(float v) => MathF.Sign(v) * MathF.Pow(MathF.Abs(v), 2 / s.Square);
            return s.At + s.Wide * Pushed(cos) * s.Across + s.Deep * Pushed(sin) * s.Over;
        }
        for (int k = 0; k + 1 < slices.Length; k++)
            for (int i = 0; i < sides; i++)
            {
                Vector3 a = P(slices[k], i), b = P(slices[k], i + 1), c = P(slices[k + 1], i + 1), d = P(slices[k + 1], i);
                Facing(a, b, c, d, (a + b + c + d) / 4 - (slices[k].At + slices[k + 1].At) / 2, paint);
            }
        foreach (var (end, next) in new[] { (slices[0], slices[1]), (slices[^1], slices[^2]) })
        {
            var way = Vector3.Normalize(end.At - next.At);
            for (int i = 0; i < sides; i++)
                _faces.Add(new Face(end.At, P(end, i), P(end, i + 1), way, paint, false));
        }
        return this;
    }

    /// <summary>An arm or a leg that reaches for a place: where its joint and its end are, and the way that is square to both halves of it.</summary>
    /// <param name="toward">Where the joint sticks out to.</param>
    static (Vector3 Joint, Vector3 End, Vector3 Side) Bend(Vector3 from, Vector3 to, float upper, float lower, Vector3 toward)
    {
        var way = Vector3.Normalize(to - from);
        float reach = Math.Clamp((to - from).Length(), MathF.Abs(upper - lower) + 0.01f, upper + lower - 0.002f), cos = (upper * upper + reach * reach - lower * lower) / (2 * upper * reach);
        var out_ = Vector3.Normalize(toward - Vector3.Dot(toward, way) * way);
        return (from + upper * (cos * way + MathF.Sqrt(MathF.Max(0, 1 - cos * cos)) * out_), from + reach * way, Vector3.Normalize(Vector3.Cross(way, out_)));
    }

    /// <summary>A round limb through some points, with its thickness at each.</summary>
    GroundModel3D Along(GroundPaint paint, Vector3 side, params (Vector3 At, float Thick)[] points)
    {
        var slices = new Slice[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            var way = Vector3.Normalize(points[Math.Min(i + 1, points.Length - 1)].At - points[Math.Max(i - 1, 0)].At);
            slices[i] = new(points[i].At, side, Vector3.Normalize(Vector3.Cross(way, side)), points[i].Thick, points[i].Thick, 2);
        }
        return Loft(paint, slices);
    }

    /// <summary>A soldier at ease with the weapon ready: the soldier, and apart from that the weapon where it is held.</summary>
    /// <param name="weapon">Null: with empty hands.</param>
    /// <param name="personM">How tall the soldier is. The weapon is as large as it is.</param>
    public static (GroundModel3D Soldier, GroundModel3D? Weapon) MakeInfantry(SoldierLook look, GroundPartShape? weapon, float personM)
    {
        float size = personM / InfantryM;
        var soldier = new GroundModel3D { HeightM = personM, SeenFromBelow = true };
        Vector3 up = Vector3.UnitZ, ahead = Vector3.UnitX, left = Vector3.UnitY;

        Vector3 hips = Hips, spine = Spine, chestLeft = ChestLeft, chestAhead = ChestAhead;
        Vector3 T(float x, float y, float z) => hips + (z - hips.Z) * spine + x * chestAhead + y * chestLeft;
        Slice Ring(float z, float wide, float deep, float x = 0, float square = 2.5f) => new(T(x, 0, z), chestLeft, chestAhead, wide, deep, square);
        // A box on the torso, by its middle, that can be narrower at its top.
        void On(float x, float y, float low, float high, float wide, float deep, GroundPaint paint, float narrow = 1) => soldier.Limb(T(x, y, low), T(x, y, high), chestLeft, wide, deep, wide * narrow, deep, paint);

        var vest = GroundPaint.Canvas;
        var cloth = GroundPaint.Side;
        static GroundPaint Of(SoldierGuard guard) => guard == SoldierGuard.Plate ? GroundPaint.Metal : GroundPaint.Canvas;

        // ----- legs -----
        foreach (int side in new[] { -1, 1 })
        {
            Vector3 hip = T(0, (0.095f + 0.35f * look.BulkM) * side, 0.92f), ankle = new(side > 0 ? 0.13f : -0.13f, (0.14f + 0.6f * look.BulkM) * side, 0.1f);
            var toes = Vector3.Normalize(new Vector3(1, 0.22f * side - 0.08f, 0));
            var (knee, foot, square) = Bend(hip, ankle, LongThighM, LongShinM, toes);
            soldier._limbs.Add((hip, knee, foot, square));
            soldier.Along(cloth, square, (hip + 0.02f * up, 0.093f), (Vector3.Lerp(hip, knee, 0.35f), 0.09f), (Vector3.Lerp(hip, knee, 0.8f), 0.07f), (knee, 0.064f), (Vector3.Lerp(knee, foot, 0.3f), 0.066f), (Vector3.Lerp(knee, foot, 0.7f), 0.056f));
            // The boot: its shaft, the foot and the sole.
            var across = Vector3.Cross(up, toes);
            soldier.Along(GroundPaint.Dark, square, (Vector3.Lerp(knee, foot, 0.62f), 0.058f), (Vector3.Lerp(knee, foot, 0.66f), 0.061f), (foot + 0.01f * up, 0.05f), (foot - 0.03f * up, 0.05f));
            var heel = foot with { Z = 0 };
            soldier.Loft(GroundPaint.Dark, new(heel - 0.07f * toes + 0.05f * up, across, up, 0.036f, 0.035f, 3), new(heel - 0.05f * toes + 0.06f * up, across, up, 0.042f, 0.046f, 3), new(heel + 0.05f * toes + 0.062f * up, across, up, 0.046f, 0.048f, 3),
                    new(heel + 0.13f * toes + 0.045f * up, across, up, 0.05f, 0.032f, 3), new(heel + 0.19f * toes + 0.036f * up, across, up, 0.036f, 0.022f, 3))
                .Limb(heel - 0.078f * toes + 0.009f * up, heel + 0.12f * toes + 0.009f * up, across, 0.043f, 0.009f, 0.053f, 0.009f, GroundPaint.Rubber).Limb(heel + 0.12f * toes + 0.009f * up, heel + 0.2f * toes + 0.009f * up, across, 0.053f, 0.009f, 0.034f, 0.009f, GroundPaint.Rubber);
            if (look.Legs != SoldierGuard.None)
            {
                // Round the thigh, over the knee and on the shin, with gaps where it bends.
                Vector3 outOf = Vector3.Normalize(Vector3.Cross(square, knee - hip)), shin = Vector3.Normalize(foot - knee);
                if (Vector3.Dot(outOf, toes) < 0)
                    outOf = -outOf;
                soldier.Along(Of(look.Legs), square, (Vector3.Lerp(hip, knee, 0.24f), 0.1f), (Vector3.Lerp(hip, knee, 0.3f), 0.104f), (Vector3.Lerp(hip, knee, 0.76f), 0.084f), (Vector3.Lerp(hip, knee, 0.8f), 0.08f))
                    .Along(Of(look.Legs), square, (Vector3.Lerp(knee, foot, 0.2f), 0.072f), (Vector3.Lerp(knee, foot, 0.25f), 0.076f), (Vector3.Lerp(knee, foot, 0.62f), 0.068f), (Vector3.Lerp(knee, foot, 0.66f), 0.064f))
                    .Loft(GroundPaint.Dark, new(knee - 0.055f * shin + 0.055f * outOf, square, outOf, 0.03f, 0.018f), new(knee - 0.02f * shin + 0.06f * outOf, square, outOf, 0.052f, 0.028f), new(knee + 0.03f * shin + 0.06f * outOf, square, outOf, 0.052f, 0.028f), new(knee + 0.065f * shin + 0.055f * outOf, square, outOf, 0.03f, 0.018f));
            }
        }

        // ----- torso -----
        soldier.Loft(cloth, Ring(0.83f, 0.1f, 0.08f), Ring(0.88f, 0.16f, 0.112f), Ring(0.95f, 0.165f, 0.113f), Ring(1.05f, 0.152f, 0.104f), Ring(1.2f, 0.168f, 0.117f), Ring(1.33f, 0.182f, 0.123f), Ring(1.41f, 0.184f, 0.108f), Ring(1.455f, 0.152f, 0.09f), Ring(1.485f, 0.098f, 0.076f), Ring(1.51f, 0.066f, 0.066f));
        // The belt with its buckle.
        soldier.Loft(GroundPaint.Dark, Ring(0.965f, 0.17f, 0.119f), Ring(1.005f, 0.168f, 0.117f));
        On(0.12f, 0, 0.963f, 1.007f, 0.026f, 0.006f, GroundPaint.Metal);

        // The vest is as long as what it guards: to the ribs, or to the belt.
        bool plateFront = look.Chest == SoldierGuard.Plate, plateBack = look.Back == SoldierGuard.Plate;
        float front = 0.123f, rear = -0.123f;
        if (look.Vest)
        {
            float low = look.Belly != SoldierGuard.None ? 0.98f : 1.06f;
            soldier.Loft(vest, Ring(low, 0.182f, 0.13f), Ring(low + 0.012f, 0.19f, 0.137f), Ring(1.2f, 0.194f, 0.143f), Ring(1.33f, 0.2f, 0.147f), Ring(1.4f, 0.17f, 0.132f, 0, 3), Ring(1.415f, 0.15f, 0.12f, 0, 3));
            (front, rear) = (0.146f, -0.146f);
            // Collar and the seams that the pouches hang from.
            soldier.Loft(vest, Ring(1.45f, 0.092f, 0.088f), Ring(1.475f, 0.096f, 0.092f), Ring(1.53f, 0.086f, 0.084f));
            foreach (float z in new[] { 1.03f, 1.09f, 1.15f })
                if (z > low)
                    soldier.Loft(GroundPaint.SideDark, Ring(z, 0.194f, 0.144f), Ring(z + 0.012f, 0.194f, 0.144f));
        }
        else if (plateFront || plateBack)
            // Without a vest a band holds the plates.
            soldier.Loft(GroundPaint.Dark, Ring(1.1f, 0.172f, 0.121f), Ring(1.17f, 0.178f, 0.126f));
        if (look.Vest || plateFront || plateBack)
            // Straps over the shoulders, from the front to the back.
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 a = T(front - 0.01f, 0.095f * side, 1.36f), b = T(0.06f, 0.1f * side, 1.485f), c = T(-0.05f, 0.1f * side, 1.485f), d = T(rear + 0.01f, 0.095f * side, 1.36f);
                var strap = look.Vest ? vest : GroundPaint.Dark;
                soldier.Limb(a, b, chestLeft, 0.032f, 0.014f, 0.032f, 0.014f, strap).Limb(b, c, chestLeft, 0.032f, 0.014f, 0.032f, 0.014f, strap).Limb(c, d, chestLeft, 0.032f, 0.014f, 0.032f, 0.014f, strap);
            }
        // Plates on the chest and the back, with their corners off at the arms, and those on the sides.
        float thick = 0.008f + 0.0012f * look.PlateMm;
        foreach (var (there, x, way) in new[] { (plateFront, front, 1), (plateBack, rear, -1) })
            if (there)
            {
                On(x + way * 0.6f * thick, 0, 1.075f, 1.31f, 0.132f, thick, GroundPaint.Metal);
                On(x + way * 0.6f * thick, 0, 1.31f, 1.4f, 0.132f, thick, GroundPaint.Metal, 0.62f);
                // Its rim, and two straps across it.
                On(x + way * 0.6f * thick, 0, 1.065f, 1.079f, 0.137f, thick + 0.003f, GroundPaint.Dark);
                foreach (float y in new[] { -0.075f, 0.075f })
                    On(x + way * 0.6f * thick, y, 1.07f, 1.34f, 0.011f, thick + 0.004f, GroundPaint.Dark);
            }
        if (look.Arms != SoldierGuard.None && (look.Vest || plateFront))
            foreach (int side in new[] { -1, 1 })
                soldier.Limb(T(0, 0.2f * side, 1.08f), T(0, 0.2f * side, 1.25f), chestAhead, 0.085f, 0.014f, 0.075f, 0.014f, Of(look.Arms));

        // ----- what hangs on it -----
        float chest = (plateFront ? front + 1.6f * thick : front) + look.BulkM;
        if (look.AmmunitionKg > 0)
        {
            // Pouches on the belly, more of them for more.
            int pouches = Math.Clamp((int)MathF.Ceiling(look.AmmunitionKg / 1.4f), 2, 5);
            float wide = 0.034f, high = weapon?.Feed == GroundWeaponFeed.BeltBox ? 0.13f : 0.11f;
            for (int i = 0; i < pouches; i++)
            {
                float turn = (i - (pouches - 1) / 2f) * 0.42f, x = (look.Vest ? 0.15f : 0.125f) * MathF.Cos(turn), y = (look.Vest ? 0.2f : 0.18f) * MathF.Sin(turn);
                Vector3 way = MathF.Cos(turn) * chestAhead + MathF.Sin(turn) * chestLeft, along = Vector3.Normalize(Vector3.Cross(spine, way)), foot = T(x, y, 0.94f) + 0.022f * way;
                soldier.Limb(foot, foot + high * spine, along, wide, 0.026f, wide, 0.024f, GroundPaint.SideDark).Limb(foot + (high - 0.025f) * spine, foot + (high + 0.006f) * spine, along, wide + 0.003f, 0.03f, wide + 0.003f, 0.028f, GroundPaint.Dark);
            }
        }
        for (int i = 0; i < Math.Min(look.Grenades, 3) * 2; i++)
        {
            // On the belt at the left hip and behind it.
            float turn = 1.35f + 0.3f * i;
            var at = T(0.145f * MathF.Cos(turn), 0.195f * MathF.Sin(turn), 0.93f);
            soldier.Round(at, at + 0.1f * spine, 0.026f, GroundPaint.SideDark).Round(at + 0.1f * spine, at + 0.125f * spine, 0.012f, GroundPaint.Metal);
        }
        if (look.Glasses)
        {
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 eye = T(chest + 0.03f, 0.034f * side, 1.31f), lens = T(chest + 0.035f, 0.04f * side, 1.19f);
                soldier.Round(eye, lens, 0.018f, 0.03f, GroundPaint.Dark, GroundPaint.Glass).Bar(eye, T(0.06f, 0.075f * side, 1.49f), 0.004f, GroundPaint.Dark);
            }
            On(chest + 0.03f, 0, 1.24f, 1.28f, 0.03f, 0.012f, GroundPaint.Dark);
        }

        // ----- the back -----
        float behind = rear - (plateBack ? 1.8f * thick : 0) - look.PackDeepM, over = 1.44f;
        if (look.Sealed)
        {
            // Air and cooling, with a hose to the helmet on each side.
            On(behind - 0.05f, 0, 1.12f, 1.43f, 0.13f, 0.05f, GroundPaint.SideDark, 0.9f);
            foreach (int side in new[] { -1, 1 })
            {
                soldier.Round(T(behind - 0.105f, 0.06f * side, 1.14f), T(behind - 0.105f, 0.06f * side, 1.4f), 0.045f, GroundPaint.Metal)
                    .Bar(T(behind - 0.05f, 0.11f * side, 1.41f), T(-0.06f, 0.12f * side, 1.52f), 0.012f, GroundPaint.Rubber).Bar(T(-0.06f, 0.12f * side, 1.52f), T(0.01f, 0.09f * side, 1.57f), 0.012f, GroundPaint.Rubber);
            }
            behind -= 0.15f;
        }
        foreach (var (kind, kg) in look.Packs)
        {
            float third = MathF.Cbrt(MathF.Max(1, kg)), high = Math.Clamp(0.165f * third, 0.18f, 0.5f), deep = Math.Clamp(0.036f * third, 0.045f, 0.1f), wide = Math.Clamp(0.062f * third, 0.1f, 0.17f);
            // One under the other, and behind them where there is no more room.
            if (over - high < 0.72f && over < 1.44f)
                (over, behind) = (1.44f, behind - 0.2f);
            var paint = kind is SoldierPack.Radio or SoldierPack.Tools ? GroundPaint.SideDark : GroundPaint.Canvas;
            float x = behind - deep, foot = over - high;
            soldier.Loft(paint, Ring(foot, 0.86f * wide, 0.8f * deep, x, 5), Ring(foot + 0.02f, wide, deep, x, 5), Ring(over - 0.03f, 0.95f * wide, 0.92f * deep, x, 5), Ring(over, 0.8f * wide, 0.7f * deep, x, 5));
            // Its lid, and the straps over that.
            soldier.Loft(GroundPaint.Dark, Ring(over - 0.3f * high, 0.985f * wide, 0.985f * deep, x, 5), Ring(over - 0.3f * high + 0.012f, 0.985f * wide, 0.985f * deep, x, 5));
            foreach (int side in new[] { -1, 1 })
                On(x - 0.96f * deep, 0.5f * side * wide, foot + 0.04f, over - 0.03f, 0.011f, 0.008f, GroundPaint.Dark);
            switch (kind)
            {
                case SoldierPack.Supplies:
                    // A bedroll on top of it.
                    soldier.Round(T(x, -1.05f * wide, over + 0.045f), T(x, 1.05f * wide, over + 0.045f), 0.05f, GroundPaint.SideDark, GroundPaint.Canvas);
                    break;
                case SoldierPack.Radio:
                    On(x, 0.4f * wide, over - 0.005f, over + 0.02f, 0.4f * wide, 0.6f * deep, GroundPaint.Metal);
                    soldier.Bar(T(x, -0.6f * wide, over - 0.01f), T(x, -0.6f * wide, over + 0.06f), 0.012f, GroundPaint.Dark).Bar(T(x, -0.6f * wide, over + 0.05f), T(x - 0.09f, -0.6f * wide, over + 0.72f), 0.004f, GroundPaint.Dark);
                    break;
                case SoldierPack.Charges:
                    foreach (int side in new[] { -1, 1 })
                        soldier.Round(T(x - 1.05f * deep, 0.42f * side * wide, foot + 0.03f), T(x - 1.05f * deep, 0.42f * side * wide, over - 0.05f), 0.026f, GroundPaint.Brass, GroundPaint.Dark);
                    break;
                case SoldierPack.Medicine:
                    // A light panel, so that it is found.
                    On(x - 1.02f * deep, 0, foot + 0.3f * high, foot + 0.62f * high, 0.4f * wide, 0.005f, GroundPaint.Lamp);
                    break;
                case SoldierPack.Tools:
                    foreach (int side in new[] { -1, 1 })
                        soldier.Bar(T(x, 0.45f * side * wide, over - 0.02f), T(x, 0.45f * side * wide, over + 0.1f), 0.01f, GroundPaint.Metal);
                    On(x, -0.45f * wide, over + 0.09f, over + 0.12f, 0.026f, 0.012f, GroundPaint.Metal);
                    break;
            }
            over = foot - 0.02f;
        }

        // ----- head -----
        var neck = T(0.012f, 0, 1.49f);
        Vector3 H(float x, float y, float z) => new(neck.X + x, neck.Y + y, z);
        Slice Skull(float z, float wide, float deep, float x = 0, float lean = 0, float square = 2.2f) => new(H(x, 0, z), left, Vector3.Normalize(new Vector3(1, 0, lean)), wide, deep, square);
        soldier.Loft(look.Sealed ? cloth : GroundPaint.Skin, Skull(1.46f, 0.064f, 0.064f), Skull(1.52f, 0.056f, 0.058f), Skull(1.6f, 0.056f, 0.06f, 0.004f));
        soldier.Loft(look.Sealed ? cloth : GroundPaint.Skin, Skull(1.562f, 0.036f, 0.034f, 0.052f), Skull(1.578f, 0.05f, 0.062f, 0.032f), Skull(1.615f, 0.064f, 0.084f, 0.018f), Skull(1.66f, 0.072f, 0.094f, 0.01f), Skull(1.71f, 0.075f, 0.098f, 0.004f), Skull(1.755f, 0.067f, 0.086f, 0.002f), Skull(1.785f, 0.043f, 0.056f, 0), Skull(1.795f, 0.018f, 0.025f, 0));
        if (look.Sealed)
            // The seal at the neck, and a window from the brow to the chin.
            soldier.Loft(GroundPaint.Metal, Skull(1.5f, 0.092f, 0.092f), Skull(1.53f, 0.092f, 0.094f))
                .Loft(cloth, Skull(1.525f, 0.082f, 0.088f), Skull(1.6f, 0.092f, 0.106f, 0.008f), Skull(1.7f, 0.094f, 0.112f, 0.006f), Skull(1.77f, 0.074f, 0.09f, 0.002f), Skull(1.805f, 0.03f, 0.04f))
                .Loft(GroundPaint.Glass, Skull(1.585f, 0.05f, 0.05f, 0.062f), Skull(1.6f, 0.074f, 0.066f, 0.06f), Skull(1.69f, 0.078f, 0.07f, 0.058f), Skull(1.705f, 0.06f, 0.055f, 0.056f));
        else
        {
            soldier.Limb(H(0.106f, 0, 1.672f), H(0.116f, 0, 1.633f), left, 0.007f, 0.008f, 0.013f, 0.012f, GroundPaint.Skin);
            foreach (int side in new[] { -1, 1 })
                soldier.Limb(H(0.094f, 0.031f * side, 1.675f), H(0.094f, 0.031f * side, 1.685f), left, 0.013f, 0.006f, 0.013f, 0.006f, GroundPaint.Dark)
                    .Limb(H(0, 0.075f * side, 1.635f), H(0, 0.075f * side, 1.695f), ahead, 0.017f, 0.009f, 0.02f, 0.011f, GroundPaint.Skin);
            soldier.Limb(H(0.096f, 0, 1.603f), H(0.096f, 0, 1.607f), left, 0.02f, 0.005f, 0.02f, 0.005f, GroundPaint.Dark);
            if (look.Face != SoldierGuard.None)
                soldier.Loft(Of(look.Face), Skull(1.545f, 0.05f, 0.05f, 0.05f), Skull(1.575f, 0.07f, 0.074f, 0.036f), Skull(1.65f, 0.078f, 0.086f, 0.03f));
        }
        if (look.Head != SoldierGuard.None)
        {
            // Lower behind than in front, and the front rim is up over the brow. One with plates is larger and has them on its brow and its sides.
            bool heavy = look.Head == SoldierGuard.Plate;
            float more = (heavy ? 0.01f : 0) + (look.Sealed ? 0.012f : 0);
            soldier.Loft(cloth, Skull(1.678f, 0.1f + more, 0.127f + more, -0.006f, 0.33f), Skull(1.692f, 0.105f + more, 0.13f + more, -0.006f, 0.33f), Skull(1.735f, 0.1f + more, 0.122f + more, -0.004f, 0.14f), Skull(1.785f, 0.082f + more, 0.099f + more, -0.004f, 0.06f), Skull(1.82f + more, 0.052f + more, 0.064f + more, -0.004f), Skull(1.834f + more, 0.018f, 0.022f, -0.004f))
                .Loft(GroundPaint.SideDark, Skull(1.67f, 0.101f + more, 0.128f + more, -0.006f, 0.33f), Skull(1.682f, 0.107f + more, 0.133f + more, -0.006f, 0.33f));
            soldier.Limb(H(0.117f + more, 0, 1.735f), H(0.11f + more, 0, 1.768f), left, 0.018f, 0.01f, 0.015f, 0.01f, GroundPaint.Dark);
            foreach (int side in new[] { -1, 1 })
            {
                // Over the ears, and the strap under the chin.
                soldier.Limb(H(-0.012f, side * (0.09f + more), 1.615f), H(-0.012f, side * (0.098f + more), 1.68f), ahead, 0.026f, 0.012f, 0.04f, 0.013f, GroundPaint.SideDark);
                if (!look.Sealed)
                    soldier.Bar(H(0.01f, 0.086f * side, 1.63f), H(0.05f, 0.03f * side, 1.555f), 0.005f, GroundPaint.Dark);
                if (heavy)
                    soldier.Limb(H(-0.015f, side * (0.108f + more), 1.69f), H(-0.015f, side * (0.096f + more), 1.76f), ahead, 0.065f, 0.007f, 0.045f, 0.007f, GroundPaint.Metal);
            }
            if (heavy)
                soldier.Loft(GroundPaint.Metal, Skull(1.715f, 0.078f, 0.05f, 0.09f, 0, 3), Skull(1.75f, 0.074f, 0.05f, 0.083f, 0, 3), Skull(1.775f, 0.05f, 0.04f, 0.072f, 0, 3));
        }
        else if (!look.Sealed)
            // A cap with a peak.
            soldier.Loft(cloth, Skull(1.708f, 0.082f, 0.106f, 0.002f, 0.06f), Skull(1.76f, 0.083f, 0.105f, 0, 0.04f), Skull(1.795f, 0.074f, 0.093f, -0.002f, 0, 2.6f), Skull(1.803f, 0.05f, 0.065f, -0.002f, 0, 2.6f))
                .Loft(GroundPaint.SideDark, Skull(1.705f, 0.084f, 0.108f, 0.002f, 0.06f), Skull(1.722f, 0.084f, 0.108f, 0.002f, 0.06f))
                .Limb(H(0.09f, 0, 1.716f), H(0.165f, 0, 1.7f), left, 0.062f, 0.004f, 0.04f, 0.003f, cloth);

        // ----- weapon and arms -----
        float wideM = 0.19f + 0.5f * look.BulkM, upperArm = UpperArmM * (1 + look.BulkM), forearm = ForearmM * (1 + look.BulkM);
        Vector3[] shoulders = { T(0, -wideM, 1.41f), T(0, wideM, 1.41f) }, hands = { T(0.09f, -0.1f - wideM - look.BulkM, 0.9f), T(0.11f, 0.1f + wideM + look.BulkM, 0.9f) };
        GroundModel3D? held = null;
        if (weapon != null)
        {
            // A launcher is level on the right shoulder. Any other weapon is across the chest, with the butt before that shoulder and the muzzle down.
            bool level = weapon.Kind == GroundPartForm.Tube;
            var made = MakePart(weapon.InHand());
            Vector3 way = level ? Vector3.Normalize(new Vector3(1, 0.1f, 0.05f)) : Vector3.Normalize(new Vector3(0.64f, 0.62f, -0.5f)), side = Vector3.Normalize(Vector3.Cross(up, way)), top = Vector3.Cross(way, side);
            float axis = made.Muzzle.Z, foot = axis - weapon.BodyM.Z / 2;
            var butt = level ? T(-0.15f, -0.215f, 1.4f) : T(chest + 0.03f, -0.135f, 1.37f);
            // In metres of a soldier of the usual height.
            Vector3 W(Vector3 v) => butt + ((v.X + 0.285f) * way + v.Y * side + (v.Z - axis + 0.05f) * top) / size;
            held = new GroundModel3D { HeightM = made.HeightM, SeenFromBelow = true, Muzzle = size * W(made.Muzzle) };
            foreach (var f in made.Faces)
                held.Faces.Add(f with { A = size * W(f.A), B = size * W(f.B), C = size * W(f.C), Normal = f.Normal.X * way + f.Normal.Y * side + f.Normal.Z * top });
            hands[0] = W(new(0.04f, 0, foot - 0.05f));
            // As far ahead as the arm reaches: under what is round the barrel, or under the body.
            float half = weapon.Kind switch { GroundPartForm.Railgun => weapon.GapM / 2 + weapon.BarrelThickM, GroundPartForm.Tube => 0, _ => weapon.BarrelThickM / 2 + 0.01f }, most = weapon.BodyM.X + (level ? -0.05f : MathF.Min(0.3f * weapon.BarrelM, 0.2f));
            Vector3 Under(float x) => W(new(x, 0, (x > weapon.BodyM.X ? axis - half : foot) - 0.025f));
            float at = most;
            while (at > 0.12f && Vector3.Distance(shoulders[1], Under(at)) > upperArm + forearm + 0.05f)
                at -= 0.02f;
            hands[1] = Under(at);
        }
        foreach (int i in new[] { 0, 1 })
        {
            int side = i == 0 ? -1 : 1;
            Vector3 shoulder = shoulders[i], palm = hands[i];
            var wrist = palm - 0.06f * Vector3.Normalize(palm - shoulder);
            var (elbow, end, square) = Bend(shoulder, wrist, upperArm, forearm, weapon == null ? new Vector3(-1, 0.3f * side, 0) : new Vector3(-0.25f, 0.75f * side, -1));
            soldier._limbs.Add((shoulder, elbow, end, square));
            Vector3 Upper(float share) => Vector3.Lerp(shoulder, elbow, share);
            Vector3 Lower(float share) => Vector3.Lerp(elbow, end, share);
            soldier.Along(cloth, square, (Upper(-0.22f), 0.016f), (Upper(-0.18f), 0.041f), (Upper(-0.1f), 0.058f), (Upper(0.03f), 0.065f), (Upper(0.2f), 0.064f), (Upper(0.7f), 0.053f), (elbow, 0.048f), (Lower(0.25f), 0.05f), (Lower(0.9f), 0.037f), (Lower(0.93f), 0.034f));
            var glove = look.Sealed || look.Arms == SoldierGuard.Plate ? GroundPaint.Dark : GroundPaint.Skin;
            var reach = Vector3.Normalize(palm - end);
            if (Vector3.Distance(palm, end) > 0.12f || Vector3.Distance(palm, end) < 0.01f)
                reach = Vector3.Normalize(end - elbow);
            var thumb = Vector3.Normalize(Vector3.Cross(reach, square));
            soldier.Loft(glove, new(end - 0.03f * reach, square, thumb, 0.028f, 0.024f), new(end + 0.01f * reach, square, thumb, 0.034f, 0.026f, 2.6f), new(end + 0.06f * reach, square, thumb, 0.04f, 0.03f, 3), new(end + 0.095f * reach, square, thumb, 0.032f, 0.026f, 3));
            if (look.Arms == SoldierGuard.None)
                continue;
            // The sides of a vest go on over the shoulder. Those of plates, or worn alone, also over the forearm.
            soldier.Along(Of(look.Arms), square, (Upper(-0.27f), 0.02f), (Upper(-0.22f), 0.05f), (Upper(-0.12f), 0.069f), (Upper(0.05f), 0.077f), (Upper(0.55f), 0.066f), (Upper(0.6f), 0.062f));
            if (look.Arms == SoldierGuard.Plate || !look.Vest)
                soldier.Along(Of(look.Arms), square, (Lower(0.22f), 0.056f), (Lower(0.28f), 0.06f), (Lower(0.78f), 0.047f), (Lower(0.82f), 0.043f));
        }

        if (size != 1)
            for (int i = 0; i < soldier._faces.Count; i++)
                soldier._faces[i] = soldier._faces[i] with { A = size * soldier._faces[i].A, B = size * soldier._faces[i].B, C = size * soldier._faces[i].C };
        return (soldier, held);
    }
}
