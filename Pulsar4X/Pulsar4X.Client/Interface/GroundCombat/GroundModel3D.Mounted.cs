using System;
using System.Linq;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>
/// The weapons and engines of vehicles and aircraft, bare: what holds them is the vehicle. The middle of the part, by its size, is at 0, so that the
/// unit designer puts the same model where the part is. Only barrels, rails, tubes, missiles and what hangs from a rack reach out of that size.
/// </summary>
internal sealed partial class GroundModel3D
{
    static GroundModel3D MakeMounted(GroundPartShape shape)
    {
        var half = shape.BodyM / 2;
        // Ahead of the part, where most have their muzzle.
        var model = new GroundModel3D { Muzzle = new(MuzzleOf(shape), 0, 0), HeightM = half.Z, SeenFromBelow = true };
        switch (shape.Kind)
        {
            case GroundPartForm.Gun: model.BareGun(shape, half); break;
            case GroundPartForm.Laser: model.BareLaser(shape, half); break;
            case GroundPartForm.Railgun: model.BareRailgun(shape, half); break;
            case GroundPartForm.Launcher: model.Launcher(shape, half); break;
            case GroundPartForm.Rack: model.Rack(shape, half); break;
            case GroundPartForm.Pod: model.Pods(shape, half); break;
            case GroundPartForm.Jet: model.JetEngine(shape, half); break;
            case GroundPartForm.Turboshaft: model.Turboshaft(half); break;
            case GroundPartForm.RocketPumps: model.RocketPumps(half); break;
            default: model.GroundEngine(shape, half); break;
        }
        if (shape.Cased)
            // Plates round the middle of it.
            foreach (int side in new[] { -1, 1 })
                model.Box(new(-0.55f * half.X, side < 0 ? -half.Y : 0.94f * half.Y, -0.8f * half.Z), new(0.55f * half.X, side < 0 ? -0.94f * half.Y : half.Y, 0.55f * half.Z), GroundPaint.Side);
        return model;
    }

    /// <summary>
    /// A barrel begins in the breech, a part of the way along the body. A short one, or a short tube, is drawn longer: as far as it takes to come out of
    /// the armour that the unit designer puts in front of it.
    /// </summary>
    static float MuzzleOf(GroundPartShape shape) => shape.Kind switch
    {
        GroundPartForm.Gun => MathF.Max(-0.14f * shape.BodyM.X + shape.BarrelM, shape.BodyM.X / 2 + 0.45f),
        GroundPartForm.Laser => shape.BodyM.X / 2 + shape.BarrelM,
        GroundPartForm.Railgun => MathF.Max(-0.1f * shape.BodyM.X + shape.BarrelM, shape.BodyM.X / 2 + 0.2f),
        GroundPartForm.Launcher => MathF.Max(-0.45f * shape.BodyM.X + shape.BarrelM, 0.5f * shape.BodyM.X + 0.4f + 0.6f * shape.BodyM.Z),
        GroundPartForm.Rack or GroundPartForm.Pod => -0.5f * shape.BodyM.X + shape.BarrelM,
        _ => shape.BodyM.X / 2,
    };

    /// <summary>A round body, closed at both ends, that may be narrower at one of them.</summary>
    GroundModel3D Round(Vector3 from, Vector3 to, float radius, float radiusTo, GroundPaint paint, GroundPaint? ends = null)
    {
        const int sides = 12;
        var way = Vector3.Normalize(to - from);
        var across = Vector3.Normalize(Vector3.Cross(MathF.Abs(way.Z) > 0.9f ? Vector3.UnitX : Vector3.UnitZ, way));
        var up = Vector3.Cross(way, across);
        Vector3 Rim(int i) => across * MathF.Cos(i * MathF.Tau / sides) + up * MathF.Sin(i * MathF.Tau / sides);
        for (int i = 0; i < sides; i++)
        {
            Vector3 a = Rim(i), b = Rim(i + 1);
            Quad(from + a * radius, from + b * radius, to + b * radiusTo, to + a * radiusTo, paint, false);
            _faces.Add(new Face(to, to + a * radiusTo, to + b * radiusTo, way, ends ?? paint, false));
            _faces.Add(new Face(from, from + b * radius, from + a * radius, -way, ends ?? paint, false));
        }
        return this;
    }

    GroundModel3D Round(Vector3 from, Vector3 to, float radius, GroundPaint paint, GroundPaint? ends = null) => Round(from, to, radius, radius, paint, ends);

    /// <summary>A breech in a cradle with what takes up the recoil, the block that closes the armour in front, and the barrel.</summary>
    void BareGun(GroundPartShape shape, Vector3 half)
    {
        float back = -half.X, front = half.X, muzzle = Muzzle.X, thick = shape.BarrelThickM / 2, bore = (shape.BarrelThickM - 0.008f) / 1.7f;
        float breech = back + 0.36f * shape.BodyM.X;
        // Lower where it is fed from above.
        float top = shape.Feed == GroundWeaponFeed.None ? 0.92f * half.Z : 0.35f * half.Z;
        Box(new(back + 0.08f * shape.BodyM.X, -0.9f * half.Y, -0.9f * half.Z), new(breech, 0.9f * half.Y, top), GroundPaint.Side, sides: 0.12f * half.Y);
        // The block that is opened to load it, with its handle.
        Box(new(back, -0.55f * half.Y, -0.65f * half.Z), new(back + 0.09f * shape.BodyM.X, 0.55f * half.Y, MathF.Min(0.65f * half.Z, top)), GroundPaint.Metal);
        Bar(new(back + 0.04f * shape.BodyM.X, -0.5f * half.Y, 0), new(back + 0.04f * shape.BodyM.X, -0.95f * half.Y, 0.25f * half.Z), 0.05f * half.Z, GroundPaint.Dark);
        if (shape.Feed != GroundWeaponFeed.None)
        {
            bool belt = shape.Feed == GroundWeaponFeed.BeltBox;
            float from = back + 0.12f * shape.BodyM.X, wide = (belt ? 0.95f : 0.6f) * half.Y;
            Box(new(from, -wide, 0.33f * half.Z), new(breech, wide, half.Z), belt ? GroundPaint.SideDark : GroundPaint.Dark);
            // The cartridges of the belt, that come up from below.
            for (int i = 0; belt && i < 5; i++)
                Box(new(from + 0.02f * shape.BodyM.X, 0.88f * half.Y, (-0.75f + 0.22f * i) * half.Z), new(breech - 0.02f * shape.BodyM.X, half.Y, (-0.64f + 0.22f * i) * half.Z), GroundPaint.Metal);
        }
        // The cradle: a tray under the barrel with cheeks and a pin on each side to tilt it by.
        Box(new(breech, -0.7f * half.Y, -0.85f * half.Z), new(front - 0.12f * half.X, 0.7f * half.Y, -0.6f * half.Z), GroundPaint.SideDark);
        foreach (int side in new[] { -1, 1 })
        {
            Box(new(breech, (side < 0 ? -0.75f : 0.6f) * half.Y, -0.85f * half.Z), new(front - 0.12f * half.X, (side < 0 ? -0.6f : 0.75f) * half.Y, 0.05f * half.Z), GroundPaint.SideDark);
            Round(new(0.3f * half.X, side * 0.72f * half.Y, 0), new(0.3f * half.X, side * half.Y, 0), 0.22f * half.Z, GroundPaint.Metal);
            Round(new(breech - 0.02f * half.X, side * 0.42f * half.Y, 0.72f * half.Z), new(front - 0.08f * half.X, side * 0.42f * half.Y, 0.72f * half.Z), 0.19f * half.Z, GroundPaint.Metal, GroundPaint.Dark);
        }
        Box(new(front - 0.14f * shape.BodyM.X, -half.Y, -half.Z), new(front, half.Y, half.Z), GroundPaint.Side, front: 0.07f * shape.BodyM.X, sides: 0.1f * half.Y);
        if (shape.Indirect)
            // The recoil of a howitzer needs more way: one cylinder over the barrel and one under it.
            foreach (int over in new[] { -1, 1 })
                Round(new(front - 0.02f * half.X, 0, over * (0.12f * half.Z + 1.9f * thick)), new(front + 0.4f * (muzzle - front), 0, over * (0.12f * half.Z + 1.9f * thick)), 0.8f * thick, GroundPaint.SideDark, GroundPaint.Metal);

        // The barrels: one, two side by side, or a ring that turns.
        for (int i = 0; i < shape.Number; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / shape.Number);
            Vector3 At(float x) => new(x, cos * shape.RingM, sin * shape.RingM);
            Round(At(breech), At(front + 0.02f * shape.BodyM.X), MathF.Min(1.5f * thick, 0.6f * half.Z), GroundPaint.SideDark);
            Round(At(front), At(muzzle), 1.2f * thick, thick, GroundPaint.Metal, GroundPaint.Dark);
            if (bore < 0.05f)
            {
                // It hides the flash.
                Round(At(muzzle - 5 * thick), At(muzzle), 1.15f * thick, 1.7f * thick, GroundPaint.Dark);
                continue;
            }
            // The brake turns the gas aside between its two rings.
            Round(At(muzzle - 1.6f * thick), At(muzzle), 1.65f * thick, GroundPaint.SideDark, GroundPaint.Dark);
            Round(At(muzzle - 5 * thick), At(muzzle - 3 * thick), 1.65f * thick, GroundPaint.SideDark, GroundPaint.Dark);
            // What sucks the gas out of the barrel, so that none comes into the turret.
            float middle = front + 0.55f * (muzzle - front);
            if (bore >= 0.07f && !shape.Indirect && muzzle - front > 30 * thick)
                Round(At(middle - 5 * thick), At(middle + 5 * thick), 1.55f * thick, GroundPaint.SideDark);
        }
        if (shape.Number > 2)
            foreach (float along in new[] { 0.45f, 0.85f })
                Round(new(front + along * (muzzle - front), 0, 0), new(front + along * (muzzle - front) + 0.03f, 0, 0), shape.RingM + 1.3f * thick, GroundPaint.Dark);
        else if (shape.Number == 2)
            Box(new(front + 0.45f * (muzzle - front), -shape.RingM, -0.5f * thick), new(front + 0.45f * (muzzle - front) + 0.04f, shape.RingM, 0.5f * thick), GroundPaint.Dark);
    }

    void BareLaser(GroundPartShape shape, Vector3 half)
    {
        float middle = -0.35f * half.X;
        // The pack that feeds it, then the housing with the fins that cool it.
        Box(new(-half.X, -0.95f * half.Y, -0.95f * half.Z), new(middle - 0.06f * half.X, 0.95f * half.Y, 0.8f * half.Z), GroundPaint.Metal)
            .Box(new(-0.9f * half.X, -half.Y, -0.3f * half.Z), new(middle - 0.16f * half.X, half.Y, 0.2f * half.Z), GroundPaint.Glass)
            .Box(new(middle, -0.9f * half.Y, -0.9f * half.Z), new(half.X, 0.9f * half.Y, 0.8f * half.Z), GroundPaint.Side, front: 0.1f * half.X, sides: 0.2f * half.Y)
            .Bar(new(middle - 0.1f * half.X, 0, 0), new(middle + 0.02f * half.X, 0, 0), 0.6f * half.Z, GroundPaint.Dark);
        for (int i = 0; i < 7; i++)
            Box(new(middle + (0.12f + 0.13f * i) * half.X, -0.6f * half.Y, 0.7f * half.Z), new(middle + (0.17f + 0.13f * i) * half.X, 0.6f * half.Y, half.Z), GroundPaint.SideDark);
        float tube = shape.BarrelThickM / 2;
        Round(new(half.X - 0.02f, 0, 0), new(Muzzle.X, 0, 0), 0.85f * tube, tube, GroundPaint.Dark)
            .Round(new(Muzzle.X - 0.06f, 0, 0), new(Muzzle.X, 0, 0), 1.12f * tube, GroundPaint.SideDark)
            .Round(new(Muzzle.X - 0.02f, 0, 0), new(Muzzle.X + 0.02f * shape.LensM + 0.002f, 0, 0), shape.LensM / 2, GroundPaint.Lens);
    }

    void BareRailgun(GroundPartShape shape, Vector3 half)
    {
        float breech = -0.1f * shape.BodyM.X;
        Box(new(-half.X, -0.95f * half.Y, -0.95f * half.Z), new(breech, 0.95f * half.Y, 0.15f * half.Z), GroundPaint.Side)
            .Box(new(breech, -0.85f * half.Y, -0.95f * half.Z), new(half.X, 0.85f * half.Y, -0.6f * half.Z), GroundPaint.SideDark)
            .Box(new(0.82f * half.X, -half.Y, -half.Z), new(half.X, half.Y, half.Z), GroundPaint.Side, front: 0.08f * half.X);
        // The capacitors stand on the breech.
        float room = (breech + half.X) / shape.Capacitors, wide = MathF.Min(0.42f * room, 0.42f * half.Y);
        for (int i = 0; i < shape.Capacitors; i++)
            foreach (int side in new[] { -1, 1 })
                Round(new(-half.X + (i + 0.5f) * room, side * 0.48f * half.Y, 0.1f * half.Z), new(-half.X + (i + 0.5f) * room, side * 0.48f * half.Y, 0.95f * half.Z), wide, i % 2 == 0 ? GroundPaint.Metal : GroundPaint.Canvas, GroundPaint.Dark);
        Front(shape, new(Muzzle.X - shape.BarrelM, 0, 0), Vector3.UnitX);
    }

    /// <summary>A missile, bomb or rocket with its tail at a point.</summary>
    void Munition(GroundPartShape shape, Vector3 tail)
    {
        float length = shape.BarrelM, half = shape.BarrelThickM / 2, fin = 0.7071f * shape.FinsM / 2;
        Vector3 At(float x) => tail + new Vector3(x, 0, 0);
        Round(At(0.04f * length), At(length - 4 * half), half, GroundPaint.Side).Round(At(length - 4 * half), At(length - 1.6f * half), half, 0.7f * half, GroundPaint.SideDark)
            .Round(At(length - 1.6f * half), At(length), 0.7f * half, 0.2f * half, GroundPaint.Metal).Round(At(0), At(0.04f * length), 0.7f * half, GroundPaint.Dark);
        // Four fins, crossed so that they are clear of what it hangs from. Each is seen from both sides.
        foreach (var way in new Vector3[] { new(0, fin, fin), new(0, -fin, fin), new(0, -fin, -fin), new(0, fin, -fin) })
        {
            Vector3 a = At(0.02f * length), b = At(0.2f * length), c = At(0.12f * length) + way, d = At(0.02f * length) + way, thin = Vector3.Normalize(Vector3.Cross(b - a, way)) * 0.002f;
            Quad(a + thin, b + thin, c + thin, d + thin, GroundPaint.SideDark, false);
            Quad(d - thin, c - thin, b - thin, a - thin, GroundPaint.SideDark, false);
        }
    }

    /// <summary>Tubes side by side and one over the other in a frame, each with the nose of its missile at the front.</summary>
    void Launcher(GroundPartShape shape, Vector3 half)
    {
        int across = shape.Number == 4 ? 2 : Math.Min(3, shape.Number), over = (shape.Number + across - 1) / across;
        float wide = 1.84f * half.Y / across, high = 1.6f * half.Z / over, tube = MathF.Min(0.47f * MathF.Min(wide, high), 0.8f * shape.BarrelThickM), back = -0.9f * half.X, front = Muzzle.X;
        Box(new(-half.X, -half.Y, -half.Z), new(half.X, half.Y, -0.82f * half.Z), GroundPaint.SideDark)
            .Box(new(-half.X, -0.9f * half.Y, -0.82f * half.Z), new(back, 0.9f * half.Y, 0.85f * half.Z), GroundPaint.Dark);
        foreach (float x in new[] { -0.55f * half.X, 0.6f * half.X })
        {
            // A frame that holds the tubes.
            foreach (int side in new[] { -1, 1 })
                Box(new(x, side < 0 ? -half.Y : 0.92f * half.Y, -0.82f * half.Z), new(x + 0.14f * half.X, side < 0 ? -0.92f * half.Y : half.Y, half.Z), GroundPaint.Side);
            Box(new(x, -0.92f * half.Y, 0.88f * half.Z), new(x + 0.14f * half.X, 0.92f * half.Y, half.Z), GroundPaint.Side);
        }
        for (int i = 0; i < shape.Number; i++)
        {
            int row = i / across, inRow = Math.Min(across, shape.Number - row * across);
            float y = (i % across - (inRow - 1) / 2f) * wide, z = (row - (over - 1) / 2f) * high + 0.03f * half.Z;
            Round(new(back, y, z), new(front - 0.8f * tube, y, z), tube, GroundPaint.Side, GroundPaint.Dark)
                .Round(new(front - 0.9f * tube - 0.05f, y, z), new(front - 0.8f * tube + 0.004f, y, z), 1.1f * tube, GroundPaint.SideDark, GroundPaint.Dark)
                .Round(new(front - 0.8f * tube, y, z), new(front, y, z), 0.62f * tube, 0.15f * tube, GroundPaint.Metal);
        }
    }

    /// <summary>A rack that goes against the aircraft, a beam ahead from it, and under that what it lets go: never more than two side by side.</summary>
    void Rack(GroundPartShape shape, Vector3 half)
    {
        int across = Math.Min(2, shape.Number);
        float apart = MathF.Max(1.25f * shape.BarrelThickM, 0.72f * shape.FinsM), beam = -half.X + 0.62f * shape.BarrelM;
        Box(new(-half.X, -half.Y, 0), new(half.X, half.Y, half.Z), GroundPaint.SideDark);
        for (int i = 0; i < shape.Number; i++)
        {
            int row = i / across, inRow = Math.Min(across, shape.Number - row * across);
            float y = (i % across - (inRow - 1) / 2f) * apart, z = -MathF.Max(shape.BarrelThickM / 2, 0.36f * shape.FinsM) - 0.015f - row * apart;
            Munition(shape, new(-half.X, y, z));
            // What holds it, from the rack or from the one above.
            Box(new(-half.X + 0.25f * shape.BarrelM, y - 0.03f, z + 0.4f * shape.BarrelThickM), new(beam, y + 0.03f, row == 0 ? 0.6f * half.Z : z + apart - 0.4f * shape.BarrelThickM), GroundPaint.Dark);
        }
    }

    /// <summary>Two round pods with the noses of the rockets in front.</summary>
    void Pods(GroundPartShape shape, Vector3 half)
    {
        float rocket = shape.BarrelThickM / 2, pod = shape.Number == 1 ? 1.5f * rocket : 1.25f * rocket * (1 + MathF.Sqrt(shape.Number)), back = -half.X, front = Muzzle.X - 1.5f * rocket;
        Box(new(-half.X, -half.Y, 0), new(half.X, half.Y, half.Z), GroundPaint.SideDark);
        foreach (int side in new[] { -1, 1 })
        {
            Vector3 At(float x) => new(x, side * 1.05f * pod, -pod);
            Round(At(back), At(back + 0.12f * shape.BarrelM), 0.7f * pod, pod, GroundPaint.SideDark, GroundPaint.Dark).Round(At(back + 0.12f * shape.BarrelM), At(front), pod, GroundPaint.Side, GroundPaint.Dark)
                .Round(At(front - 0.05f), At(front + 0.003f), 1.04f * pod, GroundPaint.SideDark, GroundPaint.Dark);
            for (int i = 0; i < shape.Number; i++)
            {
                // Like the seeds of a sunflower, which leaves the same room to each.
                float out_ = shape.Number == 1 ? 0 : (pod - 1.35f * rocket) * MathF.Sqrt((i + 0.3f) / (shape.Number - 0.7f)), turn = i * 2.39996f;
                var off = new Vector3(0, out_ * MathF.Cos(turn), out_ * MathF.Sin(turn));
                Round(At(front) + off, At(Muzzle.X) + off, 0.8f * rocket, 0.2f * rocket, GroundPaint.Metal);
            }
        }
    }

    /// <summary>The engine of a ground vehicle: the machine in front, its fuel tanks behind, on a bed.</summary>
    void GroundEngine(GroundPartShape shape, Vector3 half)
    {
        float tanks = -half.X + shape.TankShare * shape.BodyM.X, room = half.X - tanks, floor = -0.86f * half.Z;
        Vector3 At(float along, float y, float z) => new(tanks + along * room, y * half.Y, z * half.Z);
        foreach (int side in new[] { -1, 1 })
            Box(new(-half.X, side < 0 ? -0.75f * half.Y : 0.55f * half.Y, -half.Z), new(half.X, side < 0 ? -0.55f * half.Y : 0.75f * half.Y, floor), GroundPaint.Dark);
        if (shape.TankShare > 0)
        {
            Box(new(-half.X, -half.Y, floor), new(tanks - 0.03f * half.X, half.Y, 0.8f * half.Z), GroundPaint.SideDark, sides: 0.08f * half.Y);
            float wide = tanks + half.X;
            // The straps round the tank, and its cap.
            foreach (float along in new[] { 0.22f, 0.7f })
                Box(new(-half.X + along * wide, -1.0f * half.Y, floor), new(-half.X + along * wide + 0.05f * half.X, half.Y, 0.83f * half.Z), GroundPaint.Metal, sides: 0.08f * half.Y);
            Round(new(-half.X + 0.5f * wide, 0.5f * half.Y, 0.8f * half.Z), new(-half.X + 0.5f * wide, 0.5f * half.Y, 0.95f * half.Z), 0.12f * half.Y, GroundPaint.Metal);
        }
        switch (shape.Kind)
        {
            case GroundPartForm.Piston:
                Box(At(0.16f, -0.5f, -0.86f), At(0.84f, 0.5f, 0.1f), GroundPaint.Side).Box(At(0.02f, -0.35f, -0.7f), At(0.16f, 0.35f, 0.15f), GroundPaint.SideDark);
                for (int side = -1; side <= 1; side += 2)
                {
                    // A row of cylinders under its cover, and the pipe that takes the exhaust away.
                    Box(At(0.16f, side < 0 ? -0.72f : 0.14f, 0.1f), At(0.84f, side < 0 ? -0.14f : 0.72f, 0.45f), GroundPaint.SideDark);
                    for (int i = 0; i < shape.Number; i++)
                    {
                        float along = 0.16f + 0.68f * (i + 0.5f) / shape.Number;
                        Round(At(along, side * 0.43f, 0.45f), At(along, side * 0.43f, 0.68f), MathF.Min(0.27f * room / shape.Number, 0.22f * half.Y), GroundPaint.Metal);
                        Bar(At(along, side * 0.7f, 0.28f), At(along, side * 0.88f, 0.12f), 0.05f * half.Z, GroundPaint.Metal);
                    }
                    Round(At(0.02f, side * 0.88f, 0.1f), At(0.84f, side * 0.88f, 0.1f), 0.1f * half.Y, GroundPaint.Metal, GroundPaint.Dark);
                }
                Round(At(0.22f, 0, 0.72f), At(0.78f, 0, 0.72f), 0.16f * half.Y, GroundPaint.Side);
                // The radiator with its fan.
                Box(At(0.9f, -0.85f, -0.86f), At(1, 0.85f, 0.6f), GroundPaint.Dark).Round(At(0.84f, 0, -0.1f), At(0.9f, 0, -0.1f), 0.65f * MathF.Min(half.Y, half.Z), GroundPaint.Metal);
                break;
            case GroundPartForm.Turbine:
                float core = 0.5f * MathF.Min(half.Y, half.Z);
                Round(At(0.72f, 0, -0.1f), At(1, 0, -0.1f), core, 1.5f * core, GroundPaint.Side, GroundPaint.Dark).Round(At(0.36f, 0, -0.1f), At(0.72f, 0, -0.1f), 1.1f * core, core, GroundPaint.Metal)
                    .Round(At(0.02f, 0, -0.1f), At(0.36f, 0, -0.1f), 1.45f * core, 1.1f * core, GroundPaint.SideDark, GroundPaint.Dark)
                    .Box(At(0.3f, -0.4f, -0.86f), At(0.8f, 0.4f, -0.45f), GroundPaint.SideDark).Bar(At(0.16f, 0, 0.4f), At(0.16f, 0, 0.98f), 0.5f * core, GroundPaint.Dark);
                if (shape.Wide > 0)
                    // Drums that warm the air with the exhaust.
                    foreach (int side in new[] { -1, 1 })
                        Round(At(0.3f, side * 0.75f, 0.1f), At(0.3f + 0.6f * shape.Wide + 0.05f, side * 0.75f, 0.1f), 0.24f * half.Y, GroundPaint.Canvas, GroundPaint.Metal);
                break;
            case GroundPartForm.FuelCell:
                for (int i = 0; i < shape.Number; i++)
                    Box(At(0.03f + 0.62f * i / shape.Number, -0.9f, -0.5f), At(0.03f + 0.62f * (i + 0.8f) / shape.Number, 0.9f, 0.8f), i % 2 == 0 ? GroundPaint.Side : GroundPaint.Metal);
                Box(At(0.03f, -0.8f, -0.86f), At(0.65f, 0.8f, -0.5f), GroundPaint.SideDark).Bar(At(0.03f, 0, 0.88f), At(0.8f, 0, 0.88f), 0.08f * half.Z, GroundPaint.Canvas);
                Motor();
                break;
            case GroundPartForm.Reactor:
                float drum = MathF.Min(0.3f * room, 0.9f * half.Y);
                Round(new(tanks + 0.33f * room, 0, floor), new(tanks + 0.33f * room, 0, 0.7f * half.Z), drum, GroundPaint.Side, GroundPaint.SideDark)
                    .Round(new(tanks + 0.33f * room, 0, 0.7f * half.Z), new(tanks + 0.33f * room, 0, 0.98f * half.Z), 0.7f * drum, 0.45f * drum, GroundPaint.Metal);
                foreach (int side in new[] { -1, 1 })
                    Round(At(0.33f, side * 0.6f, 0.3f), At(0.9f, side * 0.6f, 0.3f), 0.12f * half.Y, GroundPaint.Canvas).Round(At(0.05f, side * 0.85f, -0.6f), At(0.9f, side * 0.85f, -0.6f), 0.1f * half.Y, GroundPaint.Metal);
                Motor();
                break;
        }

        void Motor() => Round(At(0.7f, 0, -0.2f), At(0.94f, 0, -0.2f), 0.62f * MathF.Min(half.Y, half.Z), GroundPaint.Metal, GroundPaint.Dark)
            .Round(At(0.94f, 0, -0.2f), At(1, 0, -0.2f), 0.18f * half.Z, GroundPaint.Dark).Box(At(0.72f, -0.5f, 0.35f), At(0.9f, 0.5f, 0.75f), GroundPaint.SideDark);
    }

    void JetEngine(GroundPartShape shape, Vector3 half)
    {
        float across = MathF.Min(half.Y, half.Z), core = (0.78f - 0.25f * shape.Wide) * across, fan = -0.15f + 0.3f * (1 - shape.Wide);
        Vector3 At(float x) => new(x * half.X, 0, 0);
        // The fan in its cowl, the core, the turbine and the nozzle; with no bypass the cowl is short.
        Round(At(fan), At(0.93f), 0.98f * across, across, GroundPaint.Side, GroundPaint.Dark).Round(At(0.93f), At(0.95f), across, 0.95f * across, GroundPaint.Metal, GroundPaint.Dark)
            .Round(At(0.95f), At(1), 0.3f * across, 0.05f * across, GroundPaint.Side)
            .Round(At(-0.45f), At(fan), core, GroundPaint.SideDark).Round(At(-0.72f), At(-0.45f), 1.08f * core, GroundPaint.Metal).Round(At(-1), At(-0.72f), 0.72f * core, core, GroundPaint.Dark);
        for (int i = 0; i < 8; i++)
        {
            var (sin, cos) = MathF.SinCos((i + 0.5f) * MathF.Tau / 8);
            Bar(new(-0.42f * half.X, cos * 1.04f * core, sin * 1.04f * core), new(fan * half.X, cos * 1.04f * core, sin * 1.04f * core), 0.04f * across, GroundPaint.Metal);
        }
        // The blades of the fan.
        for (int i = 0; i < 14; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 14);
            Bar(new(0.952f * half.X, 0.28f * across * cos, 0.28f * across * sin), new(0.952f * half.X, 0.85f * across * cos, 0.85f * across * sin), 0.02f * across, GroundPaint.Metal);
        }
        // What it drives beside thrust: pumps and a generator under it.
        Box(new(-0.3f * half.X, -0.4f * across, -across), new(0.05f * half.X, 0.4f * across, -0.6f * core), GroundPaint.SideDark);
    }

    void Turboshaft(Vector3 half)
    {
        Vector3 At(float x, float y, float z) => new(x * half.X, y * half.Y, z * half.Z);
        float core = 0.6f * MathF.Min(half.Y, half.Z);
        Round(At(-0.35f, 0, 0), At(0.4f, 0, 0), core, 0.85f * core, GroundPaint.Side).Round(At(0.4f, 0, 0), At(0.55f, 0, 0), 1.35f * core, GroundPaint.SideDark, GroundPaint.Dark)
            .Box(At(0.55f, -0.55f, -0.6f), At(0.85f, 0.55f, 0.6f), GroundPaint.SideDark).Round(At(0.85f, 0, 0), At(1, 0, 0), 0.2f * core, GroundPaint.Metal)
            .Round(At(-0.6f, 0, 0), At(-0.35f, 0, 0), 1.25f * core, GroundPaint.Metal).Box(At(-0.25f, -0.35f, 0.5f), At(0.35f, 0.35f, 0.95f), GroundPaint.Dark);
        // The exhaust goes out to both sides.
        foreach (int side in new[] { -1, 1 })
            Round(At(-0.55f, side * 0.25f, 0), At(-0.86f, side * 0.7f, 0), 0.5f * core, 0.42f * core, GroundPaint.Metal, GroundPaint.Dark);
        Bar(At(-0.3f, 0, -0.85f), At(0.7f, 0, -0.85f), 0.12f * half.Z, GroundPaint.SideDark);
    }

    /// <summary>A tank of fuel and one of oxidiser, with the turbopump and its pipes before them. The nozzles are in the thrusters.</summary>
    void RocketPumps(Vector3 half)
    {
        Vector3 At(float x, float y, float z) => new(x * half.X, y * half.Y, z * half.Z);
        float tank = MathF.Min(0.48f * half.Y, 0.9f * half.Z), pump = 0.3f * half.Z;
        foreach (int side in new[] { -1, 1 })
        {
            var paint = side < 0 ? GroundPaint.Side : GroundPaint.Canvas;
            Round(At(-0.8f, side * 0.5f, 0), At(0.2f, side * 0.5f, 0), tank, paint).Round(At(0.2f, side * 0.5f, 0), At(0.42f, side * 0.5f, 0), tank, 0.45f * tank, paint).Round(At(-1, side * 0.5f, 0), At(-0.8f, side * 0.5f, 0), 0.45f * tank, tank, paint);
            Bar(At(0.4f, side * 0.5f, 0), At(0.7f, side * 0.5f, 0), 0.1f * half.Z, GroundPaint.Metal).Bar(At(0.7f, side * 0.5f, 0), At(0.7f, side * 0.1f, 0), 0.1f * half.Z, GroundPaint.Metal);
        }
        Round(At(0.72f, 0, -0.6f), At(0.72f, 0, 0.6f), pump, GroundPaint.SideDark, GroundPaint.Metal).Round(At(0.72f, 0, -0.95f), At(0.72f, 0, -0.6f), 0.5f * pump, 1.4f * pump, GroundPaint.Metal)
            .Round(At(0.72f, 0, 0), At(1, 0, 0), 0.6f * pump, GroundPaint.Metal, GroundPaint.Dark);
        foreach (float x in new[] { -0.6f, 0.05f })
            Box(At(x, -1, -1), At(x + 0.08f, 1, -0.75f), GroundPaint.Dark);
    }
}
