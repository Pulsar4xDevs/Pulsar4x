using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>What there is to be seen of power armour besides what a soldier would show, without anything drawn.</summary>
internal sealed record PoweredLook
{
    /// <summary>The shell can go all round the pilot. An open frame has its struts beside the limbs.</summary>
    public bool Closed { get; init; }
    /// <summary>Of the power pack: how high, wide and deep it is.</summary>
    public Vector3 PackM { get; init; }
    /// <summary>How thick the shell is where it is thickest.</summary>
    public float ShellMm { get; init; }
    /// <summary>What the actuators carry: strong ones are thicker.</summary>
    public float CarriesKg { get; init; }
    /// <summary>There is a mount, with a gun or without.</summary>
    public bool Mount { get; init; }
}

/// <summary>
/// Power armour of the unit designer from outside: the pilot in the stance of the soldier, in an open frame with struts and actuators beside the limbs or in a closed shell.
/// It is for the looks only, as the soldier is. The pack and the actuators are drawn in the cutaway too, where the damage engine has them.
/// </summary>
internal sealed partial class GroundModel3D
{
    /// <summary>The pilot stands on soles of this height.</summary>
    const float SoleM = 0.05f;

    /// <summary>Power armour with the weapon ready, and apart from it the weapon in the hands and the gun on the mount, each where it is.</summary>
    /// <param name="look">What a soldier would show of it: a guard is the shell there.</param>
    public static (GroundModel3D Armour, GroundModel3D? Weapon, GroundModel3D? Mounted) MakePowerArmour(SoldierLook look, PoweredLook powered, GroundPartShape? weapon, GroundPartShape? mounted, float personM)
    {
        bool closed = powered.Closed, helmet = closed && look.Head != SoldierGuard.None, torso = closed && look.Chest != SoldierGuard.None, limbs = closed && look.Legs != SoldierGuard.None;
        // What a closed shell covers is not to be seen under it.
        var under = look with { BulkM = closed ? 0.12f : 0.03f, PackDeepM = powered.PackM.Z + (closed ? 0.12f : 0.05f), Sealed = false };
        if (closed)
            under = under with { Head = SoldierGuard.None, Face = SoldierGuard.None, Chest = SoldierGuard.None, Back = SoldierGuard.None, Belly = SoldierGuard.None, Arms = SoldierGuard.None, Legs = SoldierGuard.None, Vest = false, AmmunitionKg = 0, Glasses = false };
        var (armour, held) = MakeInfantry(under, weapon, InfantryM);
        if (limbs)
            // Gloves.
            for (int i = 0; i < armour._faces.Count; i++)
                if (armour._faces[i].Paint == GroundPaint.Skin && armour._faces[i].A.Z < 1.4f)
                    armour._faces[i] = armour._faces[i] with { Paint = GroundPaint.Dark };
        Vector3 up = Vector3.UnitZ;
        Vector3 T(float x, float y, float z) => Hips + (z - Hips.Z) * Spine + x * ChestAhead + y * ChestLeft;
        Slice Ring(float z, float wide, float deep, float x = 0, float square = 3) => new(T(x, 0, z), ChestLeft, ChestAhead, wide, deep, square);
        void On(float x, float y, float low, float high, float wide, float deep, GroundPaint paint, float narrow = 1) => armour.Limb(T(x, y, low), T(x, y, high), ChestLeft, wide, deep, wide * narrow, deep, paint);

        // Strong actuators and a thick shell are seen to be so.
        float strong = Math.Clamp(powered.CarriesKg / 330, 0.6f, 1.25f), plate = Math.Clamp(powered.ShellMm / 1000, 0, 0.03f);

        // ----- legs and arms: right before left, the legs first -----
        for (int i = 0; i < 4; i++)
        {
            var (from, joint, end, square) = armour._limbs[i];
            bool leg = i < 2;
            float left = i % 2 == 0 ? -1 : 1;
            // The side of the limb that is away from the body, and which way is ahead of it.
            var beside = square * (Vector3.Dot(square, left * ChestLeft) < 0 ? -1 : 1);
            var front = Vector3.Normalize(Vector3.Cross(square, joint - from));
            if (Vector3.Dot(front, leg ? ChestAhead : joint - (from + end) / 2) < 0)
                front = -front;
            Vector3 Upper(float share) => Vector3.Lerp(from, joint, share);
            Vector3 Lower(float share) => Vector3.Lerp(joint, end, share);
            if (limbs)
            {
                float more = plate + (leg ? 0.052f : 0.036f);
                // Dark bellows at the joints, and over them plates that are widest below the hip, the shoulder and the knee.
                armour.Along(GroundPaint.Dark, square, (Upper(0), 0.06f + more), (Upper(0.6f), 0.045f + more), (joint, 0.035f + more), (Lower(0.4f), 0.03f + more), (Lower(0.92f), 0.02f + more));
                if (leg)
                    armour.Along(GroundPaint.Side, square, (Upper(0.12f), 0.08f + more), (Upper(0.2f), 0.093f + more), (Upper(0.68f), 0.078f + more), (Upper(0.78f), 0.064f + more))
                        .Along(GroundPaint.Side, square, (Lower(0.12f), 0.06f + more), (Lower(0.22f), 0.082f + more), (Lower(0.55f), 0.078f + more), (Lower(0.95f), 0.062f + more), (Lower(1), 0.055f + more))
                        .Along(GroundPaint.SideDark, square, (Lower(0.8f), 0.068f + more), (Lower(0.85f), 0.07f + more), (Lower(0.93f), 0.068f + more));
                else
                    armour.Along(GroundPaint.Side, square, (Upper(0.4f), 0.052f + more), (Upper(0.46f), 0.058f + more), (Upper(0.78f), 0.05f + more), (Upper(0.84f), 0.044f + more))
                        .Along(GroundPaint.Side, square, (Lower(0.14f), 0.044f + more), (Lower(0.24f), 0.062f + more), (Lower(0.75f), 0.056f + more), (Lower(0.88f), 0.046f + more))
                        .Along(GroundPaint.Dark, square, (Lower(0.86f), 0.055f), (end + 0.04f * Vector3.Normalize(end - joint), 0.058f), (end + 0.1f * Vector3.Normalize(end - joint), 0.046f));
                // A cap over the knee or the elbow, and the hub of the joint on its outer side.
                var along = Vector3.Normalize(end - from);
                float cap = leg ? 1 : 0.72f, out_ = 0.035f + more;
                armour.Loft(GroundPaint.SideDark, new(joint - 0.1f * cap * along + out_ * front, square, front, 0.045f * cap, 0.02f), new(joint - 0.04f * cap * along + (out_ + 0.012f) * front, square, front, 0.075f * cap, 0.036f), new(joint + 0.05f * cap * along + (out_ + 0.012f) * front, square, front, 0.072f * cap, 0.036f), new(joint + 0.11f * cap * along + out_ * front, square, front, 0.04f * cap, 0.02f))
                    .Round(joint + (out_ - 0.02f) * beside, joint + (out_ + 0.032f) * beside, 0.052f * cap * strong, GroundPaint.Metal, GroundPaint.Dark);
            }
            else
            {
                // Struts beside the limb, a hub at each joint, a piston behind the upper half and cuffs that hold the limb.
                float gap = leg ? 0.115f : 0.082f, thick = (leg ? 0.017f : 0.012f) * (0.7f + 0.5f * strong), hub = (leg ? 0.046f : 0.033f) * (0.7f + 0.5f * strong);
                Vector3 a = Upper(leg ? 0.02f : 0.12f) + gap * beside, b = joint + gap * 0.85f * beside, c = end + (leg ? 0.085f : 0.06f) * beside;
                armour.Bar(a, b, thick, GroundPaint.Metal).Bar(b, c, thick * 0.9f, GroundPaint.Metal);
                foreach (var (at, wide) in new[] { (a, hub), (b, hub), (c, hub * 0.75f) })
                    armour.Round(at - 0.022f * beside, at + 0.026f * beside, wide, GroundPaint.Dark, GroundPaint.Brass);
                var back = 0.05f * front;
                armour.Round(Vector3.Lerp(a, b, 0.12f) - back, Vector3.Lerp(a, b, 0.55f) - back, thick * 1.35f, GroundPaint.SideDark).Round(Vector3.Lerp(a, b, 0.55f) - back, Vector3.Lerp(b, c, 0.1f) - 0.6f * back, thick * 0.6f, GroundPaint.Metal);
                foreach (var (at, wide) in leg ? new[] { (Upper(0.5f), 0.092f), (Lower(0.45f), 0.072f) } : new[] { (Upper(0.62f), 0.066f), (Lower(0.6f), 0.054f) })
                {
                    var way = Vector3.Normalize(at - from);
                    armour.Along(GroundPaint.Dark, square, (at - 0.022f * way, wide), (at + 0.022f * way, wide)).Bar(at + 0.9f * wide * beside, at + gap * beside, 0.012f, GroundPaint.Metal);
                }
            }
            if (!leg)
                continue;
            // The sole under the foot, down to the ground; a shell has a boot on it.
            var toes = Vector3.Normalize(new Vector3(1, 0.22f * left - 0.08f, 0));
            Vector3 across = Vector3.Cross(up, toes), heel = end with { Z = 0 };
            armour.Limb(heel - 0.11f * toes - 0.02f * up, heel + 0.2f * toes - 0.02f * up, across, limbs ? 0.088f : 0.058f, 0.02f, limbs ? 0.082f : 0.052f, 0.02f, GroundPaint.Metal)
                .Limb(heel - 0.105f * toes - 0.045f * up, heel + 0.205f * toes - 0.045f * up, across, limbs ? 0.084f : 0.056f, 0.005f, limbs ? 0.08f : 0.05f, 0.005f, GroundPaint.Rubber);
            if (limbs)
                armour.Loft(GroundPaint.SideDark, new(heel - 0.12f * toes + 0.06f * up, across, up, 0.07f, 0.06f, 4), new(heel - 0.08f * toes + 0.075f * up, across, up, 0.088f, 0.08f, 4), new(heel + 0.08f * toes + 0.07f * up, across, up, 0.09f, 0.072f, 4), new(heel + 0.2f * toes + 0.045f * up, across, up, 0.085f, 0.045f, 4), new(heel + 0.26f * toes + 0.03f * up, across, up, 0.06f, 0.025f, 4));
            else
                armour.Bar(end + 0.085f * beside, heel + 0.075f * beside - 0.02f * up, 0.014f, GroundPaint.Metal);
        }

        // ----- torso -----
        float back_ = -0.135f;
        if (torso)
        {
            float more = plate;
            // Belly plates one over the other under a broad chest that slopes to the collar.
            armour.Loft(GroundPaint.Dark, Ring(0.82f, 0.13f + more, 0.12f + more), Ring(0.9f, 0.19f + more, 0.15f + more), Ring(1.1f, 0.185f + more, 0.15f + more))
                .Loft(GroundPaint.Side, Ring(0.86f, 0.16f + more, 0.14f + more), Ring(0.89f, 0.205f + more, 0.165f + more), Ring(0.985f, 0.21f + more, 0.165f + more), Ring(1, 0.195f + more, 0.155f + more))
                .Loft(GroundPaint.SideDark, Ring(1.01f, 0.19f + more, 0.158f + more), Ring(1.025f, 0.2f + more, 0.165f + more), Ring(1.085f, 0.205f + more, 0.168f + more), Ring(1.1f, 0.195f + more, 0.16f + more))
                .Loft(GroundPaint.Side, Ring(1.095f, 0.195f + more, 0.165f + more), Ring(1.13f, 0.225f + more, 0.195f + more), Ring(1.3f, 0.25f + more, 0.21f + more), Ring(1.41f, 0.245f + more, 0.19f + more), Ring(1.49f, 0.2f + more, 0.155f + more), Ring(1.515f, 0.15f, 0.13f))
                .Loft(GroundPaint.Metal, Ring(1.49f, 0.135f, 0.135f), Ring(1.55f, 0.128f, 0.13f));
            // The breastplate, in two halves with a seam, and lamps at the collar.
            float chest = 0.2f + more;
            foreach (int side in new[] { -1, 1 })
            {
                On(chest - 0.005f, 0.09f * side, 1.16f, 1.31f, 0.08f, 0.02f + more / 2, GroundPaint.Side);
                On(chest - 0.012f, 0.09f * side, 1.31f, 1.4f, 0.08f, 0.02f + more / 2, GroundPaint.Side, 0.72f);
                On(chest + 0.002f, 0.09f * side, 1.147f, 1.162f, 0.084f, 0.024f + more / 2, GroundPaint.Metal);
                armour.Round(T(chest - 0.03f, 0.165f * side, 1.435f), T(chest - 0.002f, 0.165f * side, 1.432f), 0.017f, GroundPaint.Dark, GroundPaint.Lamp);
                // Plates that hang from the hips.
                armour.Limb(T(0.02f, (0.225f + more) * side, 0.97f), T(0.03f, (0.25f + more) * side, 0.78f), ChestAhead, 0.1f, 0.014f, 0.08f, 0.014f, GroundPaint.SideDark);
            }
            back_ = -0.2f - more;
        }
        else
        {
            // A belt of the frame round the hips, struts up the back and over the shoulders to those of the arms.
            armour.Loft(GroundPaint.Metal, Ring(0.93f, 0.192f, 0.14f), Ring(0.965f, 0.192f, 0.14f));
            foreach (int side in new[] { -1, 1 })
                armour.Bar(T(-0.15f, 0.07f * side, 0.95f), T(-0.17f, 0.09f * side, 1.42f), 0.014f, GroundPaint.Metal).Bar(T(-0.17f, 0.09f * side, 1.42f), T(-0.09f, 0.24f * side, 1.47f), 0.015f, GroundPaint.Metal)
                    .Bar(T(-0.09f, 0.24f * side, 1.47f), armour._limbs[side < 0 ? 2 : 3].From + 0.09f * side * ChestLeft, 0.015f, GroundPaint.Metal)
                    .Round(T(-0.09f, 0.215f * side, 1.47f), T(-0.09f, 0.265f * side, 1.47f), 0.034f, GroundPaint.Dark, GroundPaint.Brass);
            back_ = look.Vest || look.Back == SoldierGuard.Plate ? -0.19f : -0.165f;
        }
        if (torso && limbs)
            // Broad plates over the shoulders, higher than the collar on the outside.
            foreach (int side in new[] { -1, 1 })
            {
                var at = armour._limbs[side < 0 ? 2 : 3].From + 0.05f * side * ChestLeft;
                armour.Loft(GroundPaint.Side, new(at + 0.125f * up, ChestAhead, ChestLeft, 0.08f, 0.06f, 3), new(at + 0.1f * up, ChestAhead, ChestLeft, 0.135f + plate, 0.1f + plate, 3), new(at + 0.02f * up + 0.02f * side * ChestLeft, ChestAhead, ChestLeft, 0.15f + plate, 0.112f + plate, 3), new(at - 0.09f * up + 0.035f * side * ChestLeft, ChestAhead, ChestLeft, 0.135f + plate, 0.1f + plate, 3))
                    .Loft(GroundPaint.Metal, new(at - 0.082f * up + 0.034f * side * ChestLeft, ChestAhead, ChestLeft, 0.141f + plate, 0.106f + plate, 3), new(at - 0.1f * up + 0.036f * side * ChestLeft, ChestAhead, ChestLeft, 0.139f + plate, 0.104f + plate, 3));
            }

        // ----- power pack on the back -----
        var pack = MakePowerPack(powered.PackM);
        var middle = T(back_ - powered.PackM.Z / 2, 0, 1.43f - powered.PackM.X / 2);
        foreach (var f in pack._faces)
        {
            Vector3 P(Vector3 v) => middle + v.X * ChestAhead + v.Y * ChestLeft + v.Z * Spine;
            armour._faces.Add(f with { A = P(f.A), B = P(f.B), C = P(f.C), Normal = P(f.Normal) - middle });
        }
        // Cables to the hips.
        foreach (int side in new[] { -1, 1 })
            armour.Bar(T(back_ - powered.PackM.Z / 2, 0.4f * powered.PackM.Y * side, 1.44f - powered.PackM.X), T(back_ + 0.02f, 0.17f * side, 0.99f), 0.011f, GroundPaint.Rubber);

        // ----- helmet -----
        if (helmet)
        {
            var neck = T(0.012f, 0, 1.49f);
            Slice Skull(float z, float wide, float deep, float x = 0, float square = 2.6f) => new(new Vector3(neck.X + x, neck.Y, z), Vector3.UnitY, Vector3.UnitX, wide, deep, square);
            armour.Loft(GroundPaint.Side, Skull(1.535f, 0.1f, 0.105f), Skull(1.57f, 0.125f, 0.145f, 0.01f), Skull(1.7f, 0.132f + plate / 2, 0.155f + plate / 2, 0.004f), Skull(1.78f, 0.118f + plate / 2, 0.137f + plate / 2, -0.004f), Skull(1.83f + plate, 0.08f, 0.095f, -0.01f), Skull(1.845f + plate, 0.03f, 0.04f, -0.01f))
                // The visor: a band round the front, under a brow.
                .Loft(GroundPaint.Glass, Skull(1.638f, 0.1f, 0.09f, 0.075f, 3), Skull(1.65f, 0.116f, 0.1f, 0.078f + plate / 2, 3), Skull(1.705f, 0.116f, 0.098f, 0.078f + plate / 2, 3), Skull(1.718f, 0.1f, 0.09f, 0.072f, 3))
                .Loft(GroundPaint.SideDark, Skull(1.716f, 0.118f, 0.1f, 0.076f + plate / 2, 3), Skull(1.728f, 0.122f, 0.108f, 0.076f + plate / 2, 3), Skull(1.75f, 0.11f, 0.098f, 0.064f + plate / 2, 3))
                .Loft(GroundPaint.SideDark, Skull(1.55f, 0.06f, 0.05f, 0.1f, 3), Skull(1.575f, 0.078f, 0.066f, 0.105f, 3), Skull(1.615f, 0.085f, 0.07f, 0.1f, 3), Skull(1.632f, 0.07f, 0.06f, 0.094f, 3));
            foreach (int side in new[] { -1, 1 })
            {
                var cheek = new Vector3(neck.X + 0.158f, neck.Y + 0.045f * side, 1.582f);
                armour.Round(cheek, cheek + new Vector3(0.022f, 0.008f * side, -0.004f), 0.021f, GroundPaint.Metal, GroundPaint.Dark);
                var ear = new Vector3(neck.X - 0.01f, neck.Y + (0.125f + plate / 2) * side, 1.68f);
                armour.Round(ear, ear + new Vector3(0, 0.022f * side, 0), 0.036f, GroundPaint.SideDark, GroundPaint.Metal);
            }
            if (look.Glasses)
            {
                // Optics at the side of the brow.
                var eye = new Vector3(neck.X + 0.06f, neck.Y + 0.135f, 1.765f);
                armour.Round(eye, eye + new Vector3(0.12f, 0, 0), 0.028f, GroundPaint.Dark, GroundPaint.Lens);
            }
        }
        if (look.Sealed)
            // Air at the sides of the pack, with a hose to the helmet.
            foreach (int side in new[] { -1, 1 })
            {
                float y = (powered.PackM.Y / 2 + 0.04f) * side, x = back_ - 0.055f;
                armour.Round(T(x, y, 1.12f), T(x, y, 1.38f), 0.042f, GroundPaint.Lamp, GroundPaint.Metal).Bar(T(x, y, 1.38f), T(-0.13f, 0.12f * side, 1.55f), 0.013f, GroundPaint.Rubber).Bar(T(-0.13f, 0.12f * side, 1.55f), T(-0.05f, 0.11f * side, 1.6f), 0.013f, GroundPaint.Rubber);
            }
        if (closed && look.AmmunitionKg > 0)
            // A magazine box on the left hip.
            armour.Limb(T(-0.06f, 0.29f + plate, 0.84f), T(-0.06f, 0.285f + plate, 1), ChestAhead, 0.06f, 0.034f, 0.06f, 0.034f, GroundPaint.SideDark).Limb(T(-0.06f, 0.285f + plate, 0.985f), T(-0.06f, 0.285f + plate, 1.01f), ChestAhead, 0.064f, 0.038f, 0.064f, 0.038f, GroundPaint.Dark);

        // ----- mount and its gun -----
        GroundModel3D? gun = null;
        if (powered.Mount)
        {
            // From the back over the left shoulder, for the weapon in the hands is before the right one.
            float over = torso ? 1.68f : 1.6f;
            Vector3 foot = T(back_ - 0.03f, 0.16f, 1.36f), elbow = T(back_ - 0.02f, 0.3f, over - 0.04f), head = T(-0.02f, 0.3f, over);
            armour.Bar(foot, elbow, 0.024f, GroundPaint.Metal).Bar(elbow, head, 0.022f, GroundPaint.Metal).Round(elbow - 0.04f * ChestLeft, elbow + 0.04f * ChestLeft, 0.036f, GroundPaint.Dark).Round(head - 0.03f * up, head + 0.02f * up, 0.045f, GroundPaint.Dark);
            if (mounted != null)
            {
                var made = MakePart(mounted.InHand());
                float low = made._faces.Min(f => MathF.Min(f.A.Z, MathF.Min(f.B.Z, f.C.Z))), rear = made._faces.Min(f => MathF.Min(f.A.X, MathF.Min(f.B.X, f.C.X)));
                // It lies on the head of the mount with a third of its body behind that.
                Vector3 G(Vector3 v) => head + new Vector3(v.X - rear - 0.65f * mounted.BodyM.X, v.Y, v.Z - low + 0.015f);
                gun = new GroundModel3D { HeightM = made.HeightM, SeenFromBelow = true, Muzzle = G(made.Muzzle) };
                foreach (var f in made._faces)
                    gun._faces.Add(f with { A = G(f.A), B = G(f.B), C = G(f.C) });
            }
        }

        // On its soles, and as tall as the pilot makes it. The guns are as large as they are.
        float size = personM / InfantryM;
        foreach (var part in new[] { armour, held, gun }.OfType<GroundModel3D>())
            for (int i = 0; i < part._faces.Count; i++)
            {
                Vector3 P(Vector3 v) => size * (v + SoleM * up);
                part._faces[i] = part._faces[i] with { A = P(part._faces[i].A), B = P(part._faces[i].B), C = P(part._faces[i].C) };
            }
        return (armour, held, gun);
    }

    /// <summary>One half of the pilot, upright and round the middle, for the cutaway: the parts that are shot at are seen before it.</summary>
    /// <param name="left">1 for the left half, -1 for the right.</param>
    public static GroundModel3D MakePilot(float personM, float left)
    {
        float size = personM / SoldierM;
        // Upright, with the arms down.
        var pose = PoseOf(Api.CrewPosture.Standing) with { UpperArm = At(-90), Forearm = At(-90) };
        var whole = new GroundModel3D().Person(new Vector3(0, 0, pose.HipM * size - personM / 2), Vector3.UnitX, size, 1, pose);
        var half = new GroundModel3D { HeightM = personM, SeenFromBelow = true };
        Vector3 Cut(Vector3 v) => v with { Y = left * MathF.Max(0, left * v.Y) };
        foreach (var f in whole._faces)
            if (MathF.Max(left * f.A.Y, MathF.Max(left * f.B.Y, left * f.C.Y)) > 0.001f)
            {
                var cut = f with { A = Cut(f.A), B = Cut(f.B), C = Cut(f.C) };
                half._faces.Add(cut);
                // It is hollow, and seen from within.
                half._faces.Add(cut with { B = cut.C, C = cut.B, Normal = -cut.Normal });
            }
        return half;
    }

    /// <summary>A power pack round its middle: a case with cooling ribs behind, a rim and its switches on top.</summary>
    /// <param name="sizeM">Up, across and from the front to the back.</param>
    public static GroundModel3D MakePowerPack(Vector3 sizeM)
    {
        float high = sizeM.X / 2, wide = sizeM.Y / 2, deep = sizeM.Z / 2;
        var pack = new GroundModel3D { HeightM = sizeM.X, SeenFromBelow = true };
        pack.Loft(GroundPaint.SideDark, new(new(0, 0, -high), Vector3.UnitY, Vector3.UnitX, 0.88f * wide, 0.8f * deep, 6), new(new(0, 0, -0.9f * high), Vector3.UnitY, Vector3.UnitX, wide, 0.9f * deep, 6), new(new(0, 0, 0.9f * high), Vector3.UnitY, Vector3.UnitX, wide, 0.9f * deep, 6), new(new(0, 0, high), Vector3.UnitY, Vector3.UnitX, 0.88f * wide, 0.8f * deep, 6));
        for (int i = 0; i < 6; i++)
        {
            float z = high * (-0.62f + 0.2f * i);
            pack.Box(new(-deep, -0.72f * wide, z), new(-0.85f * deep, 0.72f * wide, z + 0.09f * high), GroundPaint.Metal);
        }
        pack.Box(new(-0.98f * deep, -0.5f * wide, 0.66f * high), new(-0.85f * deep, 0.1f * wide, 0.8f * high), GroundPaint.Dark).Box(new(-deep, 0.3f * wide, 0.68f * high), new(-0.85f * deep, 0.44f * wide, 0.78f * high), GroundPaint.Glow);
        foreach (int side in new[] { -1, 1 })
            pack.Box(new(-0.94f * deep, side * wide * 0.99f - 0.006f, -0.7f * high), new(0.94f * deep, side * wide * 0.99f + 0.006f, -0.6f * high), GroundPaint.Brass)
                .Box(new(-0.94f * deep, side * wide * 0.99f - 0.006f, 0.6f * high), new(0.94f * deep, side * wide * 0.99f + 0.006f, 0.7f * high), GroundPaint.Brass);
        return pack;
    }

    /// <summary>An actuator round its middle, upright: a cylinder with its rod, and an eye at each end.</summary>
    public static GroundModel3D MakeActuator(float longM, float thickM)
    {
        float half = longM / 2, thick = thickM / 2;
        return new GroundModel3D { HeightM = longM, SeenFromBelow = true }
            .Round(new(0, 0, -0.1f * half), new(0, 0, 0.82f * half), thick, GroundPaint.SideDark, GroundPaint.Metal).Round(new(0, 0, -0.16f * half), new(0, 0, -0.06f * half), 1.1f * thick, GroundPaint.Brass).Round(new(0, 0, -0.84f * half), new(0, 0, -0.1f * half), 0.45f * thick, GroundPaint.Metal)
            .Round(new(0, -0.8f * thick, 0.9f * half), new(0, 0.8f * thick, 0.9f * half), 0.8f * thick, GroundPaint.Metal, GroundPaint.Dark).Round(new(0, -0.8f * thick, -0.9f * half), new(0, 0.8f * thick, -0.9f * half), 0.8f * thick, GroundPaint.Metal, GroundPaint.Dark);
    }
}
