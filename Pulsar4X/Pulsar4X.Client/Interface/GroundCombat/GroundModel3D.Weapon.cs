using System;
using System.Numerics;

namespace Pulsar4X.Client;

internal sealed partial class GroundModel3D
{
    /// <summary>The weapon that is on the sliders of the kit designer, by itself.</summary>
    public static GroundModel3D MakeWeapon(GroundWeaponShape shape) => shape.Carried ? MakeCarriedWeapon(shape) : shape.OnStand ? MakeOnStand(shape) : MakeGunOnCarriage(shape);

    /// <summary>A pole that is closed at both ends.</summary>
    GroundModel3D Bar(Vector3 from, Vector3 to, float half, GroundPaint paint)
    {
        var middle = (from + to) / 2;
        return Pole(middle, from, half, paint).Pole(middle, to, half, paint);
    }

    /// <summary>With the back of its body over 0 and its feet, if it has any, on the ground.</summary>
    static GroundModel3D MakeCarriedWeapon(GroundWeaponShape shape)
    {
        var body = shape.BodyM;
        // High enough for what hangs under it.
        float axis = MathF.Max(body.Z / 2 + MathF.Max(0.13f, shape.FeedM.Z) + 0.03f, shape.Support == GroundWeaponSupport.Tripod ? 0.42f : 0.3f);
        float top = axis + body.Z / 2, foot = axis - body.Z / 2;
        var front = new Vector3(body.X, 0, axis);
        var model = new GroundModel3D { Muzzle = front + new Vector3(shape.BarrelM, 0, 0), HeightM = top, SeenFromBelow = true }
            .Box(new(0, -body.Y / 2, foot), new(body.X, body.Y / 2, top), GroundPaint.Side, back: 0.02f, sides: 0.15f * body.Y)
            // The stock, with a pad for the shoulder, and the grip.
            .Box(new(-0.2f, -0.016f, axis - 0.035f), new(0, 0.016f, axis + 0.012f), GroundPaint.SideDark)
            .Box(new(-0.27f, -0.02f, axis - 0.115f), new(-0.17f, 0.02f, axis + 0.018f), GroundPaint.SideDark)
            .Box(new(-0.285f, -0.022f, axis - 0.12f), new(-0.27f, 0.022f, axis + 0.022f), GroundPaint.Dark)
            .Bar(new(0.06f, 0, foot + 0.01f), new(0.025f, 0, foot - 0.1f), 0.016f, GroundPaint.Dark);
        model.Front(shape, front, Vector3.UnitX);
        if (shape.Kind == GroundWeaponKind.Gun)
        {
            // Where the other hand goes: round the barrel, or only under that of a weapon with a bolt.
            float guard = MathF.Min(0.45f * shape.BarrelM, 0.35f), half = shape.BarrelThickM / 2 + 0.01f;
            model.Box(new(body.X, -half, axis - half - 0.008f), new(body.X + guard, half, axis + (shape.Bolt ? 0 : half)), GroundPaint.SideDark);
        }
        if (shape.Bolt)
        {
            float bolt = 0.36f * body.X, side = -body.Y / 2;
            model.Bar(new(bolt, side, axis + 0.01f), new(bolt, side - 0.05f, axis - 0.01f), 0.006f, GroundPaint.Metal)
                .Box(new(bolt - 0.011f, side - 0.066f, axis - 0.022f), new(bolt + 0.011f, side - 0.044f, axis), GroundPaint.Dark);
        }
        model.Fed(shape, new(0.68f * body.X, 0, foot));
        model.Sights(shape, top, axis);
        model.Legs(shape, axis);
        return model;
    }

    /// <summary>The barrel, the rails or the tube with the lens.</summary>
    void Front(GroundWeaponShape shape, Vector3 from, Vector3 way)
    {
        float thick = shape.BarrelThickM, half = thick / 2;
        var end = from + way * shape.BarrelM;
        if (shape.Kind == GroundWeaponKind.Laser)
        {
            Bar(from, end, half, GroundPaint.Dark).Bar(end - way * 0.02f, end + way * 0.06f * shape.LensM, shape.LensM / 2, GroundPaint.Lens);
            return;
        }
        if (shape.Kind == GroundWeaponKind.Gun)
        {
            if (shape.Number > 1)
            {
                Vector3 side = Vector3.UnitY, over = Vector3.Cross(way, side);
                for (int i = 0; i < shape.Number; i++)
                {
                    var (sin, cos) = MathF.SinCos(i * MathF.Tau / shape.Number);
                    var off = (side * cos + over * sin) * shape.RingM;
                    Bar(from + off, end + off, half, GroundPaint.Metal);
                }
                // The ring that holds them together.
                Bar(end - way * 0.2f * shape.BarrelM, end - way * 0.16f * shape.BarrelM, shape.RingM + half, GroundPaint.Dark);
                return;
            }
            Bar(from, end, half, GroundPaint.Metal).Bar(end - way * MathF.Min(0.12f * shape.BarrelM, 5 * thick), end + way * 0.1f * half, 1.4f * half, GroundPaint.Dark);
            return;
        }
        if (shape.Kind == GroundWeaponKind.Tube)
        {
            // It goes back over the shoulder as far as ahead of it. A cap on each end.
            var back = from - way * 0.5f * shape.BarrelM;
            end = from + way * 0.5f * shape.BarrelM;
            var over = new Vector3(0, 0, shape.BodyM.Z / 2 + half);
            Bar(back + over, end + over, half, GroundPaint.Side);
            foreach (var cap in new[] { back + over, end + over })
                Bar(cap - way * 0.03f, cap + way * 0.03f, 1.12f * half, GroundPaint.Dark);
            return;
        }
        var rail = new Vector3(0, 0, shape.GapM / 2 + half);
        Bar(from + rail, end + rail, half, GroundPaint.Metal).Bar(from - rail, end - rail, half, GroundPaint.Metal);
        // The clamps that hold them together.
        int clamps = Math.Clamp((int)(shape.BarrelM / (12 * thick)), 3, 8);
        var clamp = new Vector3(thick / 2, 0.8f * thick, shape.GapM / 2 + 1.25f * thick);
        for (int i = 1; i <= clamps; i++)
        {
            var at = Vector3.Lerp(from, end, (float)i / clamps) - way * thick;
            Box(at - clamp, at + clamp, GroundPaint.SideDark);
        }
    }

    /// <summary>On two trestles: the gun of an aircraft, or munitions side by side with their noses ahead.</summary>
    static GroundModel3D MakeOnStand(GroundWeaponShape shape)
    {
        bool gun = shape.Kind == GroundWeaponKind.Gun;
        float half = gun ? shape.BodyM.Z / 2 : shape.BarrelThickM / 2, back = gun ? shape.BodyM.X : 0, apart = 1.15f * MathF.Max(shape.FinsM, shape.BarrelThickM);
        float length = back + shape.BarrelM, axis = 0.25f * length + MathF.Max(half, shape.FinsM / 2), wide = gun ? half : (shape.Number - 1) / 2f * apart + half, leg = 0.012f * length + 0.005f;
        var model = new GroundModel3D { Muzzle = new(length, 0, axis), HeightM = axis + MathF.Max(half, shape.FinsM / 2), SeenFromBelow = true };
        foreach (float x in gun ? new[] { 0.15f * back, 0.85f * back } : new[] { 0.35f * length, 0.7f * length })
        {
            model.Bar(new(x, -wide - 2 * leg, axis - half - leg), new(x, wide + 2 * leg, axis - half - leg), leg, GroundPaint.SideDark);
            foreach (int side in new[] { -1, 1 })
                model.Bar(new(x, side * wide, axis - half - leg), new(x, side * (wide + 0.1f * length), leg), leg, GroundPaint.SideDark);
        }
        if (gun)
        {
            model.Bar(new(0, 0, axis), new(back, 0, axis), half, GroundPaint.Side).Bar(new(-0.12f * back, 0, axis), new(0, 0, axis), 0.7f * half, GroundPaint.Metal);
            model.Front(shape, new(back, 0, axis), Vector3.UnitX);
            return model;
        }
        for (int i = 0; i < shape.Number; i++)
        {
            float y = (i - (shape.Number - 1) / 2f) * apart, fin = shape.FinsM / 2, thin = 0.04f * shape.BarrelThickM;
            Vector3 At(float x) => new(x, y, axis);
            // The body, a nose in steps, the nozzle or tail, and the fins, crossed.
            model.Bar(At(0.04f * length), At(length - 4 * half), half, GroundPaint.Side).Bar(At(length - 4 * half), At(length - 2 * half), 0.8f * half, GroundPaint.SideDark)
                .Bar(At(length - 2 * half), At(length), 0.45f * half, GroundPaint.Metal).Bar(At(0), At(0.04f * length), 0.7f * half, GroundPaint.Dark)
                .Box(new(0.03f * length, y - fin, axis - thin), new(0.18f * length, y + fin, axis + thin), GroundPaint.SideDark)
                .Box(new(0.03f * length, y - thin, axis - fin), new(0.18f * length, y + thin, axis + fin), GroundPaint.SideDark);
        }
        return model;
    }

    /// <summary>What feeds it.</summary>
    /// <param name="at">The middle of its top; of the capacitors on a carriage, which stand up, that of their feet.</param>
    void Fed(GroundWeaponShape shape, Vector3 at)
    {
        var size = shape.FeedM;
        // A little way up into the body, so that no gap shows.
        Vector3 min = at - new Vector3(size.X / 2, size.Y / 2, size.Z), max = at + new Vector3(size.X / 2, size.Y / 2, 0.01f);
        switch (shape.Feed)
        {
            case GroundWeaponFeed.Magazine:
                Box(min, max, GroundPaint.Dark);
                break;
            case GroundWeaponFeed.PowerPack:
                var strip = new Vector3(0.2f * size.X, -0.004f, 0.35f * size.Z);
                Box(min, max, GroundPaint.Metal).Box(min + strip, max - strip, GroundPaint.Glass);
                break;
            case GroundWeaponFeed.BeltBox:
                Box(min, max, GroundPaint.SideDark, top: GroundPaint.Dark);
                // The cartridges of the belt, up the side from a box that hangs below, or down it from one on top.
                float high = shape.BodyM.Z, side = shape.BodyM.Y / 2 + 0.1f * high, from = shape.Carried ? 0 : -size.Z - 0.5f * high;
                for (int i = 0; i < 4; i++)
                    Box(at + new Vector3(-0.3f * size.X, -side, from + 0.14f * i * high), at + new Vector3(0.3f * size.X, side, from + (0.14f * i + 0.07f) * high), GroundPaint.Metal);
                break;
            case GroundWeaponFeed.Capacitors:
                float length = (shape.Carried ? 0.6f : 0.84f) * shape.BodyM.X;
                for (int i = 0; i < shape.Capacitors; i++)
                {
                    var foot = at + new Vector3(length * ((i + 0.5f) / shape.Capacitors - 0.5f), 0, 0);
                    Bar(foot, foot + new Vector3(0, 0, shape.Carried ? -size.Z : size.Z), size.X / 2, i % 2 == 0 ? GroundPaint.Metal : GroundPaint.Canvas);
                }
                break;
        }
    }

    void Sights(GroundWeaponShape shape, float top, float axis)
    {
        float middle = 0.5f * shape.BodyM.X, eye = top + 0.04f;
        void Mounts(float apart)
        {
            foreach (float x in new[] { middle - apart, middle + apart })
                Box(new(x - 0.01f, -0.01f, top - 0.004f), new(x + 0.01f, 0.01f, eye), GroundPaint.Metal);
        }
        // From one place along it to another, seen from the middle of the body.
        void Tube(float from, float to, float half, GroundPaint paint) => Bar(new(middle + from, 0, eye), new(middle + to, 0, eye), half, paint);

        switch (shape.Optic)
        {
            case GroundWeaponOptic.IronSights:
                // The tube of a laser is as high as its body, so there the post is on that.
                float front = shape.Kind == GroundWeaponKind.Laser ? shape.BodyM.X - 0.03f : shape.BodyM.X + 0.8f * shape.BarrelM;
                Box(new(0.03f, -0.012f, top - 0.004f), new(0.05f, 0.012f, top + 0.02f), GroundPaint.Dark)
                    .Box(new(front - 0.006f, -0.004f, axis), new(front + 0.006f, 0.004f, top + 0.02f), GroundPaint.Dark);
                break;
            case GroundWeaponOptic.RedDot:
                Box(new(middle - 0.03f, -0.014f, top - 0.004f), new(middle + 0.03f, 0.014f, top + 0.014f), GroundPaint.Dark)
                    .Box(new(middle - 0.025f, -0.02f, top + 0.014f), new(middle + 0.025f, 0.02f, top + 0.056f), GroundPaint.Dark)
                    .Box(new(middle - 0.027f, -0.014f, top + 0.02f), new(middle + 0.027f, 0.014f, top + 0.05f), GroundPaint.Glass)
                    .Box(new(middle - 0.029f, -0.003f, top + 0.032f), new(middle + 0.029f, 0.003f, top + 0.038f), GroundPaint.Lens);
                break;
            case GroundWeaponOptic.Scope:
                Mounts(0.05f);
                Tube(-0.12f, 0.12f, 0.013f, GroundPaint.Dark);
                Tube(-0.13f, -0.08f, 0.018f, GroundPaint.Dark);
                Tube(0.07f, 0.15f, 0.021f, GroundPaint.Dark);
                Tube(-0.132f, 0.152f, 0.012f, GroundPaint.Glass);
                Box(new(middle - 0.012f, -0.012f, eye), new(middle + 0.012f, 0.012f, eye + 0.028f), GroundPaint.Metal);
                break;
            case GroundWeaponOptic.Ballistic:
                eye += 0.012f;
                Mounts(0.08f);
                Tube(-0.16f, 0.19f, 0.02f, GroundPaint.Dark);
                Tube(-0.17f, -0.11f, 0.025f, GroundPaint.Dark);
                Tube(0.08f, 0.2f, 0.032f, GroundPaint.Dark);
                Tube(-0.172f, 0.202f, 0.018f, GroundPaint.Glass);
                // The computer, and the eye of its rangefinder.
                Box(new(middle - 0.08f, -0.034f, eye - 0.01f), new(middle + 0.05f, 0.034f, eye + 0.045f), GroundPaint.SideDark, front: 0.02f, back: 0.01f, sides: 0.006f)
                    .Box(new(middle + 0.04f, -0.026f, eye + 0.008f), new(middle + 0.052f, -0.006f, eye + 0.028f), GroundPaint.Lens);
                break;
        }
    }

    void Legs(GroundWeaponShape shape, float axis)
    {
        if (shape.Support == GroundWeaponSupport.None)
            return;
        bool tripod = shape.Support == GroundWeaponSupport.Tripod;
        float half = tripod ? 0.012f : 0.007f, at = shape.BodyM.X + (tripod ? 0.06f : MathF.Min(0.6f * shape.BarrelM, 0.5f)), high = axis - shape.BarrelThickM / 2 - 0.01f;
        void Leg(float x, float y) => Bar(new(at, 0, high), new(x, y, half), half, GroundPaint.Metal).Box(new(x - 0.02f, y - 0.014f, 0), new(x + 0.02f, y + 0.014f, 0.01f), GroundPaint.Dark);
        Box(new(at - 0.02f, -0.02f, high - 0.015f), new(at + 0.02f, 0.02f, axis), GroundPaint.Dark);
        foreach (int side in new[] { -1, 1 })
            Leg(at + (tripod ? 0.2f : 0.03f), side * (tripod ? 0.24f : 0.13f));
        // The third leg goes back, to one side of the magazine.
        if (tripod)
            Leg(at - 0.42f, 0.2f);
    }

    /// <summary>As the guns in a battle, without their crew: two wheels, a trail that opens, and a shield unless it would hide a lens.</summary>
    static GroundModel3D MakeGunOnCarriage(GroundWeaponShape shape)
    {
        float size = shape.Carriage, wheel = 0.48f * size, half = shape.BodyM.Z / 2, cheek = half + 0.03f * size;
        var way = shape.Indirect ? Vector3.Normalize(new Vector3(4.1f, 0, 3)) : Vector3.UnitX;
        Vector3 front = new Vector3(0, 0, 1.1f * size) + way * 0.3f * size, back = front - way * shape.BodyM.X, up = Vector3.Cross(way, Vector3.UnitY), muzzle = front + way * shape.BarrelM;
        var model = new GroundModel3D { Muzzle = muzzle, HeightM = MathF.Max(muzzle.Z, 1.75f * size), SeenFromBelow = true }
            .Bar(new(0, -1.05f * size, wheel), new(0, 1.05f * size, wheel), 0.07f * size, GroundPaint.Dark)
            .Box(new(-0.16f * size, -cheek - 0.05f * size, 0.4f * size), new(0.16f * size, cheek + 0.05f * size, 0.65f * size), GroundPaint.SideDark)
            .Wheel(new(0, 1.05f * size, wheel), wheel, 0.12f * size).Wheel(new(0, -1.05f * size, wheel), wheel, 0.12f * size);
        foreach (int side in new[] { -1, 1 })
        {
            // One leg of the trail with its spade, and the cheek that holds the gun.
            model.Bar(new(0, 0.3f * size * side, 0.6f * size), new(-3 * size, 1.5f * size * side, 0.12f * size), 0.09f * size, GroundPaint.SideDark)
                .Bar(new(-3 * size, 1.5f * size * side, 0.32f * size), new(-3.1f * size, 1.54f * size * side, 0.07f * size), 0.13f * size, GroundPaint.Dark)
                .Box(new(-0.14f * size, side * cheek - 0.03f * size, 0.6f * size), new(0.14f * size, side * cheek + 0.03f * size, 1.2f * size), GroundPaint.SideDark, front: 0.06f * size, back: 0.06f * size);
            if (shape.Kind == GroundWeaponKind.Laser)
                continue;
            // The shield is in two halves, with a slot for the barrel.
            float inner = 0.7f * shape.BarrelThickM + shape.RingM + 0.03f * size, outer = 0.95f * size;
            model.Box(new(0.36f * size, side < 0 ? -outer : inner, 0.45f * size), new(0.42f * size, side < 0 ? -inner : outer, 1.75f * size), GroundPaint.Side, back: -0.2f * size, front: 0.2f * size);
        }
        model.Bar(back, front, half, GroundPaint.Side).Bar(back - way * 0.12f * size, back, 0.7f * half, GroundPaint.Metal);
        model.Front(shape, front, way);
        if (shape.Kind == GroundWeaponKind.Gun)
        {
            // What takes up the recoil.
            var over = up * (shape.BarrelThickM / 2 + shape.RingM + 0.07f * size);
            model.Bar(front + over, front + over + way * 0.35f * shape.BarrelM, 0.06f * size, GroundPaint.SideDark);
        }
        var top = (back + front) / 2 + up * half;
        model.Fed(shape, shape.Feed switch
        {
            GroundWeaponFeed.Capacitors => top,
            GroundWeaponFeed.PowerPack => back + way * 0.35f * shape.BodyM.X - up * half,
            // On the breech, where the trail does not hide it; down into one that is tilted, so that no gap shows.
            _ => top + new Vector3(0, 0, shape.FeedM.Z - way.Z * shape.FeedM.X / 2),
        });
        return model;
    }
}
