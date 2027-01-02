using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>
/// The parts of vehicles and aircraft that are adjusted on the unit, each by the figures that it has there: with all its road wheels, blades, seats and rounds. The middle of a part,
/// by its size, is at 0. What is on one side of the hull is made for that side: <c>left</c> is 1 there and -1 on the right.
/// </summary>
internal sealed partial class GroundModel3D
{
    static GroundModel3D Fitting(float height) => new() { HeightM = height, SeenFromBelow = true };

    /// <summary>A flat face that is seen from one side, whichever way round its corners are.</summary>
    void Facing(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outwards, GroundPaint paint)
    {
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), outwards) >= 0)
            Quad(a, b, c, d, paint, false);
        else
            Quad(d, c, b, a, paint, false);
    }

    /// <summary>A round body across the way ahead: a wheel, a drum, a hub.</summary>
    /// <param name="y">From its one end to the other.</param>
    GroundModel3D Drum(float x, float z, float y, float to, float radius, GroundPaint paint, GroundPaint? ends = null) => Round(new(x, y, z), new(x, to, z), radius, radius, paint, ends, 24);

    // ----- tracks and wheels -----

    /// <summary>
    /// A track with its road wheels on the ground, a sprocket in front and an idler behind them, both higher up, and rollers that carry the way back where there is room for them. The belt
    /// is one closed band that lies against all of these. A frame on the side of the hull holds them together.
    /// </summary>
    /// <param name="size">Over all, the belt with it.</param>
    public static GroundModel3D MakeTrack(Vector3 size, int wheels, float wheelM, int left, float stretch = 1, int rollers = 3, bool rearDrive = false)
    {
        var model = Fitting(size.Z);
        float wheel = wheelM / 2, wide = size.Y / 2, ground = -size.Z / 2, belt = 0.09f * wheelM, end = 0.38f * wheelM;
        float low = ground + belt + wheel, high = size.Z / 2 - belt - end, reach = size.X / 2 - belt - end;
        // The outermost road wheels are clear of the sprocket and the idler.
        float clear = end + wheel + 0.02f, up = high - low, last = reach - MathF.Sqrt(MathF.Max(0, clear * clear - up * up));
        float apart = wheels < 2 ? 0 : MathF.Min(1.04f * wheelM * stretch, 2 * last / (wheels - 1));
        last = apart * (wheels - 1) / 2;

        var way = Belt(new[] { (last, low, wheel), (-last, low, wheel), (reach, high, end), (-reach, high, end) });
        model.BeltOn(way, belt, wide);

        for (int i = 0; i < wheels; i++)
            model.RoadWheel(last - i * apart, low, wheel, wide, left);
        // The sprocket: two toothed rings on a drum. Its teeth go into the belt.
        float drive = rearDrive ? -reach : reach;
        model.Drum(drive, high, -0.8f * wide, 0.8f * wide, 0.62f * end, GroundPaint.SideDark).Drum(drive, high, -0.86f * wide, 0.86f * wide, 0.3f * end, GroundPaint.Metal);
        foreach (int side in new[] { -1, 1 })
        {
            float ring = side * 0.62f * wide;
            model.Drum(drive, high, ring - 0.09f * wide, ring + 0.09f * wide, 0.88f * end, GroundPaint.Metal);
            for (int i = 0; i < 12; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / 12);
                model.Pole(new(drive + 0.8f * end * cos, ring, high + 0.8f * end * sin), new(drive + (end + 0.4f * belt) * cos, ring, high + (end + 0.4f * belt) * sin), 0.09f * end, GroundPaint.Metal);
            }
        }
        // The idler is a smooth wheel.
        model.RoadWheel(-drive, high, end, wide, left);

        float roller = 0.13f * wheelM, over = size.Z / 2 - belt - roller;
        if (over - roller > low + wheel + 0.01f)
            for (int i = 0; i < rollers; i++)
            {
                float x = 2 * (reach - end) * ((i + 0.5f) / rollers - 0.5f);
                model.Drum(x, over, -0.7f * wide, 0.7f * wide, roller, GroundPaint.SideDark, GroundPaint.Metal).Stub(x, over, 0.5f * roller, wide, left);
            }

        // The frame, against the hull, and an axle from it to each wheel.
        float inside = -left * wide, hull = -left * (wide + 0.052f);
        model.Box(new(-last - 0.3f * wheel, MathF.Min(inside, hull), low - 0.2f * wheel), new(last + 0.3f * wheel, MathF.Max(inside, hull), high + 0.3f * end), GroundPaint.SideDark, front: last + 0.3f * wheel - reach, back: last + 0.3f * wheel - reach);
        for (int i = 0; i < wheels; i++)
            model.Stub(last - i * apart, low, 0.16f * wheel, wide, left);
        return model.Stub(reach, high, 0.2f * end, wide, left).Stub(-reach, high, 0.2f * end, wide, left);
    }

    /// <summary>An axle from a wheel to the frame or the hull beside it.</summary>
    GroundModel3D Stub(float x, float z, float radius, float wide, int left) => Drum(x, z, -left * (wide + 0.052f), -left * 0.5f * wide, radius, GroundPaint.Metal);

    /// <summary>Two discs with rubber round them, and the hub.</summary>
    void RoadWheel(float x, float z, float radius, float wide, int left)
    {
        foreach (int side in new[] { -1, 1 })
            Drum(x, z, side * 0.14f * wide, side * 0.8f * wide, radius, GroundPaint.Dark).Drum(x, z, side * 0.2f * wide, side * 0.84f * wide, 0.8f * radius, GroundPaint.Side).Drum(x, z, side * 0.2f * wide, side * 0.88f * wide, 0.55f * radius, GroundPaint.SideDark)
                .Drum(x, z, 0, side * 0.94f * wide, 0.24f * radius, GroundPaint.Metal);
    }

    /// <summary>The shortest band round some circles, seen from the side: where it is, and which way is out there.</summary>
    static List<(Vector2 At, Vector2 Out)> Belt(IEnumerable<(float X, float Z, float Radius)> round)
    {
        // Straight up and down are among these, so the band is flat on the ground.
        const int around = 40;
        var points = round.SelectMany(c => Enumerable.Range(0, around).Select(i => MathF.SinCos(i * MathF.Tau / around)).Select(a => (At: new Vector2(c.X + c.Radius * a.Cos, c.Z + c.Radius * a.Sin), Out: new Vector2(a.Cos, a.Sin))))
            .OrderBy(p => p.At.X).ThenBy(p => p.At.Y).ToList();
        static float Turn(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        List<(Vector2 At, Vector2 Out)> Half(IEnumerable<(Vector2 At, Vector2 Out)> along)
        {
            var half = new List<(Vector2 At, Vector2 Out)>();
            foreach (var p in along)
            {
                while (half.Count > 1 && Turn(half[^2].At, half[^1].At, p.At) <= 1e-7f)
                    half.RemoveAt(half.Count - 1);
                half.Add(p);
            }
            half.RemoveAt(half.Count - 1);
            return half;
        }
        return Half(points).Concat(Half(Enumerable.Reverse(points))).ToList();
    }

    /// <summary>A closed band of rubber, with steel shoes on it at even distances.</summary>
    void BeltOn(List<(Vector2 At, Vector2 Out)> way, float thick, float wide)
    {
        void Slab((Vector2 At, Vector2 Out) a, (Vector2 At, Vector2 Out) b, float from, float to, float half, GroundPaint paint, bool ends)
        {
            Vector3 P((Vector2 At, Vector2 Out) p, float off, float y) => new(p.At.X + off * p.Out.X, y, p.At.Y + off * p.Out.Y);
            var middle = a.Out + b.Out;
            var outwards = new Vector3(middle.X, 0, middle.Y);
            Facing(P(a, to, -half), P(b, to, -half), P(b, to, half), P(a, to, half), outwards, paint);
            Facing(P(a, from, -half), P(b, from, -half), P(b, from, half), P(a, from, half), -outwards, paint);
            foreach (int side in new[] { -1, 1 })
                Facing(P(a, from, side * half), P(b, from, side * half), P(b, to, side * half), P(a, to, side * half), side * Vector3.UnitY, paint);
            if (!ends)
                return;
            var along = new Vector3(b.At.X - a.At.X, 0, b.At.Y - a.At.Y);
            Facing(P(a, from, -half), P(a, to, -half), P(a, to, half), P(a, from, half), -along, paint);
            Facing(P(b, from, -half), P(b, to, -half), P(b, to, half), P(b, from, half), along, paint);
        }
        var gone = new List<float> { 0 };
        for (int i = 0; i < way.Count; i++)
        {
            Slab(way[i], way[(i + 1) % way.Count], 0, 0.6f * thick, 0.94f * wide, GroundPaint.Dark, false);
            gone.Add(gone[^1] + Vector2.Distance(way[i].At, way[(i + 1) % way.Count].At));
        }
        (Vector2, Vector2) Along(float metres)
        {
            int i = Math.Clamp(gone.FindIndex(g => g > metres) - 1, 0, way.Count - 1);
            var (a, b) = (way[i], way[(i + 1) % way.Count]);
            float t = (metres - gone[i]) / MathF.Max(1e-6f, gone[i + 1] - gone[i]);
            return (Vector2.Lerp(a.At, b.At, t), Vector2.Normalize(Vector2.Lerp(a.Out, b.Out, t)));
        }
        int shoes = Math.Max(12, (int)MathF.Round(gone[^1] / (2.6f * thick)));
        for (int i = 0; i < shoes; i++)
            Slab(Along(gone[^1] * (i + 0.09f) / shoes), Along(gone[^1] * (i + 0.91f) / shoes), 0.45f * thick, thick, wide, GroundPaint.Metal, true);
    }

    /// <summary>A tyre on its rim, round a line across: two of them side by side when it is very wide.</summary>
    /// <param name="y">Its middle.</param>
    void Tyre(float y, float radius, float wide)
    {
        if (wide > 1.2f * radius)
        {
            Tyre(y - 0.26f * wide, radius, 0.48f * wide);
            Tyre(y + 0.26f * wide, radius, 0.48f * wide);
            return;
        }
        float half = wide / 2;
        Drum(0, 0, y - 0.72f * half, y + 0.72f * half, radius, GroundPaint.Dark);
        foreach (int side in new[] { -1, 1 })
        {
            Round(new(0, y + side * 0.72f * half, 0), new(0, y + side * half, 0), radius, 0.84f * radius, GroundPaint.Dark, sides: 24);
            Drum(0, 0, y, y + side * (half + 0.012f), 0.56f * radius, GroundPaint.Side);
            Drum(0, 0, y, y + side * (half + 0.024f), 0.4f * radius, GroundPaint.SideDark);
            Drum(0, 0, y, y + side * (half + 0.045f), 0.16f * radius, GroundPaint.Metal);
        }
        // The tread.
        for (int i = 0; i < 20; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 20);
            var at = new Vector3(cos, 0, sin) * 0.985f * radius;
            Pole(at + new Vector3(0, y - 0.74f * half, 0), at + new Vector3(0, y + 0.74f * half, 0), 0.035f * radius, GroundPaint.SideDark);
        }
    }

    /// <summary>An axle with a wheel at each end.</summary>
    /// <param name="across">From the outside of one tyre to that of the other.</param>
    public static GroundModel3D MakeAxle(float across, float wheelM, float tyreM)
    {
        var model = Fitting(wheelM);
        float out_ = (across - tyreM) / 2;
        model.Tyre(out_, wheelM / 2, tyreM);
        model.Tyre(-out_, wheelM / 2, tyreM);
        // The beam, with the gears that drive it in the middle.
        model.Drum(0, 0, -out_, out_, 0.07f * wheelM, GroundPaint.Metal).Drum(0, 0, -0.14f * wheelM, 0.14f * wheelM, 0.19f * wheelM, GroundPaint.SideDark)
            .Round(new(0, 0, 0), new(0.32f * wheelM, 0, 0), 0.12f * wheelM, 0.07f * wheelM, GroundPaint.SideDark);
        return model;
    }

    /// <summary>One wheel, and the stub that it turns on.</summary>
    public static GroundModel3D MakeWheel(float wheelM, float tyreM, int left)
    {
        var model = Fitting(wheelM);
        model.Tyre(0, wheelM / 2, tyreM);
        return model.Stub(0, 0, 0.09f * wheelM, tyreM / 2, left);
    }

    // ----- what holds an aircraft up -----

    /// <summary>A gearbox with a mast, and the rotor on top of it.</summary>
    /// <param name="hub">The height of the blades over the middle of the gearbox.</param>
    /// <param name="reverse">It turns the other way, against the one beside it.</param>
    public static GroundModel3D MakeRotor(Vector3 size, float bladeM, int blades, float hub, bool reverse = false)
    {
        var half = size / 2;
        // The lid of its housing, which the damage engine has a blade on instead.
        float lid = hub - 0.06f - 0.05f * bladeM, round = 0.9f * (lid - half.Z);
        float mast = 0.28f * half.Y, chord = 0.03f * bladeM + 0.06f, thin = 0.006f * bladeM;
        var model = Fitting(hub).Box(new(-half.X, -0.9f * half.Y, -half.Z), new(half.X, 0.9f * half.Y, 0.1f * half.Z), GroundPaint.Side, front: 0.3f * half.X, back: 0.3f * half.X, sides: 0.15f * half.Y)
            .Round(new(0, 0, 0.1f * half.Z), new(0, 0, half.Z), 0.8f * half.Y, 0.5f * half.Y, GroundPaint.SideDark).Round(new(0, 0, half.Z), new(0, 0, hub), mast, GroundPaint.Metal)
            .Box(new(-half.X - round, -0.27f, lid - 0.02f), new(half.X + round, 0.27f, lid), GroundPaint.Side).Round(new(0, 0, lid), new(0, 0, lid + 0.03f), 1.6f * mast, GroundPaint.SideDark)
            .Round(new(0, 0, hub - 0.03f * bladeM), new(0, 0, hub - 0.022f * bladeM), 0.05f * bladeM, GroundPaint.Metal)
            .Round(new(0, 0, hub - 0.012f * bladeM), new(0, 0, hub + 0.014f * bladeM), 0.045f * bladeM, 0.035f * bladeM, GroundPaint.SideDark);
        for (int i = 0; i < blades; i++)
        {
            // Not straight ahead, where the gun is.
            int turn = reverse ? -1 : 1;
            var (sin, cos) = MathF.SinCos(turn * (i * MathF.Tau / blades + 0.3f));
            Vector3 way = new(cos, sin, 0), across = turn * new Vector3(-sin, cos, 0);
            Vector3 P(float out_, float to, float up) => way * out_ * bladeM + across * to * chord + new Vector3(0, 0, hub + 0.02f * out_ * out_ * bladeM + up * thin);
            model.Bar(P(0.03f, 0, 0), P(0.13f, 0, 0), 0.4f * chord, GroundPaint.Metal);
            // The front edge is thicker, and the tip is light.
            foreach (var (from, to, paint) in new[] { (0.11f, 0.5f, GroundPaint.Dark), (0.5f, 0.93f, GroundPaint.Dark), (0.93f, 1f, GroundPaint.Canvas) })
            {
                foreach (int up in new[] { -1, 1 })
                    model.Facing(P(from, 0.5f, up), P(to, 0.5f, up), P(to, -0.5f, 0.25f * up), P(from, -0.5f, 0.25f * up), new(0, 0, up), paint);
                model.Facing(P(from, 0.5f, -1), P(to, 0.5f, -1), P(to, 0.5f, 1), P(from, 0.5f, 1), across, paint);
                model.Facing(P(from, -0.5f, -0.25f), P(to, -0.5f, -0.25f), P(to, -0.5f, 0.25f), P(from, -0.5f, 0.25f), -across, paint);
            }
            model.Facing(P(1, 0.5f, -1), P(1, 0.5f, 1), P(1, -0.5f, 0.25f), P(1, -0.5f, -0.25f), way, GroundPaint.Canvas);
            model.Facing(P(0.11f, 0.5f, -1), P(0.11f, 0.5f, 1), P(0.11f, -0.5f, 0.25f), P(0.11f, -0.5f, -0.25f), -way, GroundPaint.Dark);
        }
        return model;
    }

    // ----- what pushes an aircraft along -----

    /// <summary>A propeller with its spinner ahead, and behind it the nacelle that holds it when it is on a wing.</summary>
    /// <param name="size">Over all: from the tip of the spinner to the end of the nacelle, and as wide and high as its blades go round.</param>
    /// <param name="nacelle">How much of the length that is.</param>
    public static GroundModel3D MakePropeller(Vector3 size, int blades, float nacelle)
    {
        float reach = size.Y / 2, front = size.X / 2, own = size.X - nacelle, round = Math.Clamp(0.2f * reach, 0.12f, 0.34f), disc = front - 0.72f * own;
        Vector3 At(float x) => new(x, 0, 0);
        var model = Fitting(reach)
            .Round(At(disc + 0.16f * own), At(front - 0.22f * own), round, 0.72f * round, GroundPaint.Side, sides: 20).Round(At(front - 0.22f * own), At(front), 0.72f * round, 0.12f * round, GroundPaint.Side, sides: 20)
            .Round(At(disc - 0.16f * own), At(disc + 0.16f * own), round, round, GroundPaint.SideDark, sides: 20).Round(At(front - own), At(disc - 0.16f * own), 0.8f * round, 0.8f * round, GroundPaint.Metal, sides: 20);
        if (nacelle > 0)
        {
            float back = -front, cowl = 1.35f * round;
            model.Round(At(front - own - 0.12f * nacelle), At(front - own), cowl, 1.1f * round, GroundPaint.SideDark, GroundPaint.Dark, 20)
                .Round(At(back + 0.45f * nacelle), At(front - own - 0.12f * nacelle), cowl, cowl, GroundPaint.Side, sides: 20).Round(At(back), At(back + 0.45f * nacelle), 0.45f * cowl, cowl, GroundPaint.Side, sides: 20)
                .Box(new(back + 0.5f * nacelle, -0.45f * cowl, -1.3f * cowl), new(front - own - 0.05f * nacelle, 0.45f * cowl, -0.7f * cowl), GroundPaint.SideDark, front: -0.1f * nacelle);
        }
        const int stretches = 6;
        float chord = 0.13f * reach + 0.05f, thick = 0.012f * reach + 0.006f;
        for (int blade = 0; blade < blades; blade++)
        {
            // The first one is up.
            var (sin, cos) = MathF.SinCos(blade * MathF.Tau / blades);
            Vector3 way = new(0, sin, cos), across = new(0, cos, -sin);
            model.Round(At(disc) + 0.8f * round * way, At(disc) + 1.25f * round * way, 0.28f * round, 0.22f * round, GroundPaint.Metal);
            // Broad in the middle and twisted: the tip goes round faster, and lies flatter against its way.
            (Vector3 Middle, Vector3 Edge, Vector3 Up) Section(int k)
            {
                float along = (float)k / stretches, out_ = 1.1f * round + along * (reach - 1.1f * round);
                var (up, flat) = MathF.SinCos(0.95f - 0.65f * along);
                float wide = chord * (0.55f + 0.45f * MathF.Sin(MathF.PI * (0.1f + 0.75f * along))) / 2, high = thick * (1 - 0.7f * along);
                return (At(disc) + out_ * way, wide * (flat * across + up * Vector3.UnitX), high * (flat * Vector3.UnitX - up * across));
            }
            for (int k = 0; k < stretches; k++)
            {
                var (from, to) = (Section(k), Section(k + 1));
                foreach (int edge in new[] { -1, 1 })
                    foreach (int up in new[] { -1, 1 })
                        model.Facing(from.Middle + edge * from.Edge, to.Middle + edge * to.Edge, to.Middle + up * to.Up, from.Middle + up * from.Up, 0.02f * edge * from.Edge + up * from.Up, k == stretches - 1 ? GroundPaint.Canvas : GroundPaint.Dark);
            }
            var (tip, tipEdge, tipUp) = Section(stretches);
            model.Facing(tip - tipEdge, tip - tipUp, tip + tipEdge, tip + tipUp, way, GroundPaint.Canvas);
        }
        return model;
    }

    /// <summary>The nozzle of a jet with its petals, open to the rear. With an afterburner there is a long pipe before it with rings round it, and it glows and burns.</summary>
    public static GroundModel3D MakeExhaust(Vector3 size, bool afterburner)
    {
        const int petals = 16;
        float front = size.X / 2, back = -front, round = MathF.Min(size.Y, size.Z) / 2, throat = afterburner ? back + 0.32f * size.X : back + 0.6f * size.X, mouth = (afterburner ? 0.9f : 0.76f) * round;
        Vector3 At(float x) => new(x, 0, 0);
        var model = Fitting(round).Round(At(throat), At(front), 0.94f * round, 0.94f * round, afterburner ? GroundPaint.Metal : GroundPaint.SideDark, afterburner ? GroundPaint.Glow : GroundPaint.Dark, 20)
            .Round(At(throat - 0.02f * size.X), At(throat + 0.05f * size.X), round, round, GroundPaint.SideDark, GroundPaint.Dark, 20);
        if (afterburner)
            foreach (float along in new[] { 0.3f, 0.55f, 0.8f })
                model.Round(At(throat + along * (front - throat)), At(throat + along * (front - throat) + 0.035f * size.X), round, round, GroundPaint.SideDark, sides: 20);
        // Each petal has an outside and an inside, and is dark along one edge.
        for (int i = 0; i < petals; i++)
        {
            Vector3 P(float x, float radius, float turn) => new(x, radius * MathF.Cos(turn), radius * MathF.Sin(turn));
            float from = i * MathF.Tau / petals, to = (i + 0.86f) * MathF.Tau / petals, next = (i + 1) * MathF.Tau / petals;
            var outwards = P(0, 1, (from + to) / 2);
            model.Facing(P(throat, 0.96f * round, from), P(throat, 0.96f * round, to), P(back, mouth, to), P(back, mouth, from), outwards, i % 2 == 0 ? GroundPaint.Metal : GroundPaint.SideDark);
            model.Facing(P(throat, 0.94f * round, to), P(throat, 0.94f * round, next), P(back, 0.97f * mouth, next), P(back, 0.97f * mouth, to), outwards, GroundPaint.Dark);
            model.Facing(P(throat, 0.86f * round, from), P(throat, 0.86f * round, next), P(back, 0.92f * mouth, next), P(back, 0.92f * mouth, from), -outwards, afterburner ? GroundPaint.Glow : GroundPaint.Burnt);
            model.Facing(P(back, mouth, from), P(back, mouth, to), P(back, 0.92f * mouth, to), P(back, 0.92f * mouth, from), -Vector3.UnitX, GroundPaint.Dark);
        }
        if (!afterburner)
            // The cone in the middle of the turbine.
            return model.Round(At(throat - 0.03f * size.X), At(back + 0.12f * size.X), 0.42f * round, 0.06f * round, GroundPaint.Metal);
        // The flame, brightest in its middle, with the knots that a fast one has.
        model.Round(At(throat - 0.03f * size.X), At(back - 0.6f * round), 0.8f * mouth, 0.62f * mouth, GroundPaint.Glow, sides: 16).Round(At(back - 0.6f * round), At(back - 3.4f * round), 0.62f * mouth, 0.06f * mouth, GroundPaint.Glow, sides: 16);
        foreach (float along in new[] { 0.7f, 1.6f, 2.4f })
            model.Round(At(back - (along + 0.28f) * round), At(back - along * round), 0.1f * mouth, (0.8f - 0.17f * along) * mouth, GroundPaint.Flame).Round(At(back - along * round), At(back - (along - 0.28f) * round), (0.8f - 0.17f * along) * mouth, 0.1f * mouth, GroundPaint.Flame);
        return model;
    }

    /// <summary>A rocket chamber on its frame, with the nozzle down out of its housing.</summary>
    public static GroundModel3D MakeThruster(Vector3 size)
    {
        var half = size / 2;
        float round = 0.92f * MathF.Min(half.X, half.Y);
        var model = Fitting(half.Z);
        model.Round(new(0, 0, 0.25f * half.Z), new(0, 0, 0.8f * half.Z), 0.5f * round, 0.42f * round, GroundPaint.Side).Round(new(0, 0, 0.8f * half.Z), new(0, 0, half.Z), 0.3f * round, 0.18f * round, GroundPaint.Metal)
            .Round(new(0, 0, -0.05f * half.Z), new(0, 0, 0.25f * half.Z), 0.3f * round, 0.5f * round, GroundPaint.SideDark)
            .Round(new(0, 0, -0.05f * half.Z), new(0, 0, -0.55f * half.Z), 0.3f * round, 0.66f * round, GroundPaint.Metal).Round(new(0, 0, -0.55f * half.Z), new(0, 0, -1.3f * half.Z), 0.66f * round, 0.88f * round, GroundPaint.Metal, GroundPaint.Burnt)
            .Round(new(0, 0, -1.22f * half.Z), new(0, 0, -1.31f * half.Z), 0.9f * round, GroundPaint.SideDark, GroundPaint.Burnt);
        foreach (int side in new[] { -1, 1 })
        {
            // Its valves before and behind it, and the struts that push the aircraft up.
            model.Box(new(side < 0 ? -half.X : 0.66f * half.X, -0.5f * half.Y, 0.2f * half.Z), new(side < 0 ? -0.66f * half.X : half.X, 0.5f * half.Y, 0.9f * half.Z), GroundPaint.SideDark)
                .Bar(new(side * 0.7f * half.X, 0, 0.5f * half.Z), new(side * 0.2f * round, 0, 0.5f * half.Z), 0.08f * half.Z, GroundPaint.Metal);
            foreach (int along in new[] { -1, 1 })
                model.Bar(new(along * 0.8f * half.X, side * 0.85f * half.Y, 0.95f * half.Z), new(0, side * 0.4f * round, 0.3f * half.Z), 0.05f * half.Z, GroundPaint.Metal);
        }
        return model;
    }

    // ----- what goes inside -----

    /// <summary>A bench along the side of the hull with a soldier on each of its seats, who looks inwards. Their legs are in the room of it.</summary>
    /// <param name="personM">How tall they are.</param>
    public static GroundModel3D MakeBench(Vector3 size, int seats, int left, float personM)
    {
        var half = size / 2;
        var pose = PoseOf(null);
        float person = personM / SoldierM, each = size.X / seats, wall = left * half.Y, pan = -half.Z + (pose.HipM - ThighM) * person, front = wall - left * (0.07f + 0.55f * person), top = pan + 0.56f * person;
        var model = Fitting(half.Z);
        GroundModel3D Between(float x0, float x1, float y0, float y1, float z0, float z1, GroundPaint paint) => model.Box(new(x0, MathF.Min(y0, y1), z0), new(x1, MathF.Max(y0, y1), z1), paint);
        Between(-half.X, half.X, wall, wall - left * 0.02f, -half.Z, top + 0.04f, GroundPaint.SideDark);
        Between(-half.X, half.X, front, front + left * 0.04f, pan - 0.1f, pan - 0.05f, GroundPaint.Metal);
        for (int i = 0; i <= seats; i++)
        {
            float x = Math.Clamp(-half.X + i * each, -half.X + 0.02f, half.X - 0.02f);
            Between(x - 0.02f, x + 0.02f, front + left * 0.02f, wall, -half.Z, pan - 0.05f, GroundPaint.Metal);
        }
        for (int i = 0; i < seats; i++)
        {
            float from = -half.X + (i + 0.04f) * each, to = -half.X + (i + 0.96f) * each;
            Between(from, to, front, wall - left * 0.07f, pan - 0.05f, pan, GroundPaint.Canvas);
            Between(from, to, wall - left * 0.02f, wall - left * 0.07f, pan - 0.05f, top, GroundPaint.Canvas);
            model.Person(new((from + to) / 2, wall - left * (0.07f + BackM * person), -half.Z + pose.HipM * person), -left * Vector3.UnitY, person, MathF.Min(1, 0.96f * each / (2 * ElbowM * person)), pose);
        }
        return model;
    }

    /// <summary>Crates on a pallet, one or two high.</summary>
    public static GroundModel3D MakeCrates(Vector3 size, int crates)
    {
        var half = size / 2;
        int high = crates > 2 ? 2 : 1, along = (crates + high - 1) / high;
        float floor = -half.Z + 0.1f * size.Z, tall = (half.Z - floor) / high, each = size.X / along;
        var model = Fitting(half.Z);
        foreach (int i in new[] { -1, 0, 1 })
            model.Box(new(-half.X, i * 0.8f * half.Y - 0.08f * size.Y, -half.Z), new(half.X, i * 0.8f * half.Y + 0.08f * size.Y, floor), GroundPaint.Dark);
        for (int i = 0; i < crates; i++)
        {
            Vector3 low = new(-half.X + (i / high + 0.02f) * each, -half.Y, floor + i % high * tall), top = low + new Vector3(0.96f * each, size.Y, 0.97f * tall), batten = new(0.02f * each, 0, 0);
            model.Box(low + new Vector3(0, 0.03f * size.Y, 0), top - new Vector3(0, 0.03f * size.Y, 0.03f * tall), GroundPaint.Canvas);
            // Battens round it, and the clasps of its lid.
            foreach (float x in new[] { 0.06f, 0.82f })
                model.Box(new(low.X + x * each, low.Y, low.Z), new(low.X + (x + 0.08f) * each, top.Y, top.Z), GroundPaint.SideDark);
            foreach (int side in new[] { -1, 1 })
                model.Box(new Vector3(low.X + 0.4f * each, side < 0 ? low.Y : 0.94f * half.Y, low.Z + 0.6f * tall) + batten, new Vector3(low.X + 0.54f * each, side < 0 ? -0.94f * half.Y : top.Y, low.Z + 0.8f * tall) - batten, GroundPaint.Metal);
        }
        return model;
    }

    /// <summary>So many side by side and over one another as fit the shape of a part best, each with its middle and how large it can be across.</summary>
    static (List<Vector3> At, float Across) Rows(Vector3 size, int number)
    {
        int over = 1, abreast = number;
        for (int rows = 1; rows <= number; rows++)
            if (Smaller(rows) > Smaller(over))
                over = rows;
        float Smaller(int rows) => MathF.Min(size.Z / rows, size.Y / ((number + rows - 1) / rows));
        abreast = (number + over - 1) / over;
        return (Enumerable.Range(0, number).Select(i => new Vector3(0, ((i % abreast + 0.5f) / abreast - 0.5f) * size.Y, ((i / abreast + 0.5f) / over - 0.5f) * size.Z)).ToList(), Smaller(over));
    }

    /// <summary>A rack with all its shells, their noses ahead.</summary>
    public static GroundModel3D MakeShells(Vector3 size, int shells)
    {
        var half = size / 2;
        var model = Fitting(half.Z);
        var (at, across) = Rows(new(size.X, 0.94f * size.Y, 0.94f * size.Z), shells);
        float round = 0.45f * across;
        foreach (var shell in at)
            model.Round(shell with { X = -0.96f * half.X }, shell with { X = 0.2f * half.X }, round, round, GroundPaint.Canvas, GroundPaint.Metal, 8).Round(shell with { X = 0.2f * half.X }, shell with { X = 0.5f * half.X }, 0.88f * round, 0.88f * round, GroundPaint.Dark, sides: 8)
                .Round(shell with { X = 0.5f * half.X }, shell with { X = 0.96f * half.X }, 0.88f * round, 0.2f * round, GroundPaint.Dark, sides: 8);
        // Two frames round them on a tray.
        model.Box(new(-half.X, -half.Y, -half.Z), new(half.X, half.Y, -0.95f * half.Z), GroundPaint.SideDark);
        foreach (float x in new[] { -0.75f * half.X, 0 })
        {
            foreach (int side in new[] { -1, 1 })
                model.Box(new(x, side < 0 ? -half.Y : 0.95f * half.Y, -half.Z), new(x + 0.1f * half.X, side < 0 ? -0.95f * half.Y : half.Y, half.Z), GroundPaint.SideDark);
            model.Box(new(x, -half.Y, 0.95f * half.Z), new(x + 0.1f * half.X, half.Y, half.Z), GroundPaint.SideDark);
        }
        return model;
    }

    /// <summary>A box with a belt of cartridges that comes out of its top.</summary>
    /// <param name="shown">How many of them are seen.</param>
    public static GroundModel3D MakeBelts(Vector3 size, int shown)
    {
        var half = size / 2;
        float top = 0.62f * half.Z, each = 1.7f * half.X / shown, round = MathF.Min(0.42f * each, 0.3f * (half.Z - top));
        var model = Fitting(half.Z).Box(new(-half.X, -half.Y, -half.Z), new(half.X, half.Y, top), GroundPaint.Side, top: GroundPaint.Dark);
        foreach (float x in new[] { -0.7f, 0.6f })
            model.Box(new(x * half.X, -1.01f * half.Y, -half.Z), new((x + 0.1f) * half.X, 1.01f * half.Y, 1.02f * top), GroundPaint.SideDark);
        for (int row = 0; row < 2; row++)
            for (int i = 0; i < shown; i++)
            {
                float x = -0.85f * half.X + (i + 0.5f) * each, z = top + (1.1f + 2.2f * row) * round;
                model.Round(new(x, -0.8f * half.Y, z), new(x, 0.3f * half.Y, z), round, round, GroundPaint.Canvas, GroundPaint.Metal, 6).Round(new(x, 0.3f * half.Y, z), new(x, 0.75f * half.Y, z), 0.7f * round, 0.15f * round, GroundPaint.Metal, sides: 6);
            }
        return model;
    }

    /// <summary>Bombs, missiles or rockets side by side, as long as the part and in proportion.</summary>
    /// <param name="weapon">What fires them.</param>
    public static GroundModel3D MakeStores(Vector3 size, GroundPartShape weapon, int number)
    {
        var model = Fitting(size.Z / 2);
        var (at, across) = Rows(size, number);
        float fins = MathF.Max(1, weapon.FinsM / weapon.BarrelThickM), thick = MathF.Min(0.96f * across / MathF.Max(1, 0.7071f * fins), 0.3f * size.X);
        foreach (var store in at)
            model.Munition(size.X, thick, fins * thick, store with { X = -size.X / 2 });
        return model;
    }

    /// <summary>What a crew looks through: its body in the vehicle, and over the roof the head with its lenses, or the antenna of a radar.</summary>
    /// <param name="roof">From where to where the head is, over the middle of the part. Null: it looks out below, as the cameras of an aircraft do.</param>
    public static GroundModel3D MakeOptics(Vector3 size, (float From, float To)? roof, bool thermal, bool radar)
    {
        var half = size / 2;
        var model = Fitting(roof?.To ?? half.Z).Box(-half, new(half.X, half.Y, 0.7f * half.Z), GroundPaint.Side, front: 0.15f * half.X, sides: 0.1f * half.Y).Box(new(-half.X, -0.5f * half.Y, 0.7f * half.Z), new(0.4f * half.X, 0.5f * half.Y, half.Z), GroundPaint.SideDark);
        if (roof is not var (from, to))
        {
            float lens = 0.6f * MathF.Min(half.X, half.Y);
            model.Round(new(0.35f * half.X, 0, -0.9f * half.Z), new(0.35f * half.X, 0, -1.25f * half.Z), 1.15f * lens, GroundPaint.Dark).Round(new(0.35f * half.X, 0, -1.2f * half.Z), new(0.35f * half.X, 0, -1.28f * half.Z), lens, GroundPaint.Glass);
            if (thermal)
                model.Round(new(-0.5f * half.X, 0, -0.9f * half.Z), new(-0.5f * half.X, 0, -1.2f * half.Z), 0.6f * lens, GroundPaint.Dark, GroundPaint.Lens);
            return model;
        }
        float neck = 0.3f * MathF.Min(half.X, half.Y), high = to - from;
        // Eyepieces for the crew, and the way up through the roof.
        foreach (int side in new[] { -1, 1 })
            model.Round(new(-half.X, side * 0.4f * half.Y, 0.2f * half.Z), new(-1.35f * half.X, side * 0.4f * half.Y, 0.2f * half.Z), 0.22f * half.Y, GroundPaint.Dark);
        model.Round(new(0, 0, 0.7f * half.Z), new(0, 0, from + 0.2f * high), neck, GroundPaint.Metal);
        if (radar)
        {
            float wide = 2.6f * half.Y, low = from + 0.25f * high;
            model.Round(new(0, 0, from), new(0, 0, low + 0.2f * high), 1.4f * neck, neck, GroundPaint.SideDark).Box(new(-0.25f * half.X, -wide, low), new(0.2f * half.X, wide, to), GroundPaint.Metal, front: 0.2f * half.X, back: -0.2f * half.X);
            for (int i = 0; i < 7; i++)
                model.Box(new(0.2f * half.X, (i - 3.2f) / 3.5f * wide, low), new(0.32f * half.X, (i - 2.8f) / 3.5f * wide, to), GroundPaint.SideDark, front: 0.2f * half.X, back: -0.2f * half.X);
            return model;
        }
        float eye = 0.26f * MathF.Min(size.Y, 1.6f * high), middle = from + 0.6f * high;
        model.Box(new(-0.9f * half.X, -half.Y, from + 0.15f * high), new(0.9f * half.X, half.Y, to), GroundPaint.Side, front: 0.1f * half.X, back: 0.3f * half.X, sides: 0.1f * half.Y);
        foreach (int side in thermal ? new[] { -1, 1 } : new[] { 0 })
        {
            float lens = thermal ? 0.75f * eye : eye;
            model.Round(new(0.6f * half.X, side * 0.48f * half.Y, middle), new(1.05f * half.X, side * 0.48f * half.Y, middle), 1.15f * lens, GroundPaint.Dark)
                .Round(new(0.9f * half.X, side * 0.48f * half.Y, middle), new(1.08f * half.X, side * 0.48f * half.Y, middle), lens, side > 0 ? GroundPaint.Lens : GroundPaint.Glass);
        }
        return model;
    }

    /// <summary>A workbench with a winch, and through the roof the crane.</summary>
    /// <param name="roof">From where to where the crane is, over the middle of the part. Null: it stays inside.</param>
    public static GroundModel3D MakeRecoveryRig(Vector3 size, (float From, float To)? roof)
    {
        var half = size / 2;
        float wide = 0.8f * half.Y, thick = 0.09f * size.Z;
        var model = Fitting(roof?.To ?? half.Z).Box(new(-half.X, -half.Y, -half.Z), new(half.X, half.Y, -0.85f * half.Z), GroundPaint.Dark)
            // The cupboard of tools with its drawers, and the vice on it.
            .Box(new(0.1f * half.X, -half.Y, -0.85f * half.Z), new(half.X, half.Y, 0.1f * half.Z), GroundPaint.Side, top: GroundPaint.Metal)
            .Box(new(0.5f * half.X, 0.4f * half.Y, 0.1f * half.Z), new(0.75f * half.X, 0.7f * half.Y, 0.4f * half.Z), GroundPaint.Metal);
        for (int i = 0; i < 6; i++)
            foreach (int side in new[] { -1, 1 })
                model.Box(new((0.16f + 0.14f * i) * half.X, side < 0 ? -1.02f * half.Y : half.Y, -0.7f * half.Z), new((0.26f + 0.14f * i) * half.X, side < 0 ? -half.Y : 1.02f * half.Y, -0.1f * half.Z), GroundPaint.SideDark);
        // The winch: a drum with its cable between two cheeks.
        float drum = 0.36f * MathF.Min(half.X, half.Z), x0 = -0.62f * half.X, z0 = -0.85f * half.Z + 1.25f * drum;
        model.Drum(x0, z0, -wide, wide, 0.72f * drum, GroundPaint.Metal);
        foreach (int side in new[] { -1, 1 })
            model.Drum(x0, z0, side * wide, side * (wide + 0.1f * half.Y), 1.2f * drum, GroundPaint.SideDark);
        for (int i = 0; i < 9; i++)
            model.Drum(x0, z0, (0.21f * i - 0.93f) * wide, (0.21f * i - 0.78f) * wide, 0.86f * drum, GroundPaint.Dark);
        if (roof is not var (from, to))
            return model;
        float jib = 1.5f * half.X, foot = -0.05f * half.X;
        // It leans to the rear, where what it lifts is.
        Vector3 top = new(foot, 0, to - 0.4f * thick), tip = new(foot - jib, 0, to - 0.4f * thick), hook = new(tip.X, 0, from + 0.35f * (to - from));
        model.Bar(new(foot, 0, -0.85f * half.Z), new(foot, 0, to), thick, GroundPaint.Side).Round(new(foot, 0, from), new(foot, 0, from + 0.12f * (to - from)), 2.2f * thick, GroundPaint.SideDark)
            .Bar(top, tip, 0.75f * thick, GroundPaint.Side).Bar(new(foot, 0, from + 0.35f * (to - from)), Vector3.Lerp(top, tip, 0.55f), 0.45f * thick, GroundPaint.Metal)
            .Bar(tip, hook, 0.12f * thick, GroundPaint.Dark).Box(hook - new Vector3(0.5f * thick, 0.3f * thick, thick), hook + new Vector3(0.5f * thick, 0.3f * thick, 0.2f * thick), GroundPaint.Metal);
        return model;
    }

    /// <summary>
    /// A spice processor. In the hull: the hopper that the sand falls into in front, the drum that it is roasted in with its drive, two separators behind that, and a bin for the spice.
    /// Over the roof: two hoppers, the stacks of the separators, and the ducts between them.
    /// </summary>
    /// <param name="roof">From the top of the hull over it to the top of its stacks, from its middle; null when nothing of it is outside.</param>
    public static GroundModel3D MakeSpiceProcessor(Vector3 size, (float From, float To)? roof)
    {
        var half = size / 2;
        float floor = -0.94f * half.Z, thick = 0.05f * size.Y, drum = 0.42f * half.Y;
        var model = Fitting(roof?.To ?? half.Z).Box(new(-half.X, -half.Y, -half.Z), new(half.X, half.Y, floor), GroundPaint.Dark);
        foreach (int side in new[] { -1, 1 })
        {
            // The frame round it.
            float y = side * 0.95f * half.Y;
            foreach (float x in new[] { -0.97f * half.X, 0.97f * half.X })
                model.Bar(new(x, y, floor), new(x, y, 0.98f * half.Z), 0.5f * thick, GroundPaint.SideDark);
            model.Bar(new(-0.97f * half.X, y, 0.96f * half.Z), new(0.97f * half.X, y, 0.96f * half.Z), 0.5f * thick, GroundPaint.SideDark);
        }
        // The hopper, wide at the top, and the chute from it into the drum.
        model.Box(new(0.52f * half.X, -0.35f * half.Y, 0.1f * half.Z), new(0.72f * half.X, 0.35f * half.Y, 0.9f * half.Z), GroundPaint.Side, front: -0.2f * half.X, back: -0.3f * half.X, sides: -0.45f * half.Y, top: GroundPaint.Dark)
            .Bar(new(0.62f * half.X, 0, 0.12f * half.Z), new(0.55f * half.X, 0, -0.35f * half.Z), 2 * thick, GroundPaint.SideDark);
        // The drum lies a little lower at the rear, on feet, with rings round it, and its drive is beside it.
        Vector3 into = new(0.78f * half.X, 0, -0.4f * half.Z), outOf = new(-0.25f * half.X, 0, -0.5f * half.Z);
        model.Round(into, outOf, drum, drum, GroundPaint.Side, GroundPaint.Dark, 24);
        foreach (float share in new[] { 0.12f, 0.5f, 0.88f })
        {
            var at = Vector3.Lerp(into, outOf, share);
            model.Round(at + new Vector3(0.03f * half.X, 0, 0), at - new Vector3(0.03f * half.X, 0, 0), 1.12f * drum, 1.12f * drum, GroundPaint.Metal, sides: 24);
            foreach (int side in new[] { -1, 1 })
                model.Box(new(at.X - 0.05f * half.X, side * 0.8f * drum - thick, floor), new(at.X + 0.05f * half.X, side * 0.8f * drum + thick, at.Z - 0.6f * drum), GroundPaint.SideDark);
        }
        model.Box(new(0.1f * half.X, 0.62f * half.Y, floor), new(0.5f * half.X, 0.92f * half.Y, -0.5f * half.Z), GroundPaint.Metal);
        // The separators, each a cylinder with a cone under it, fed from the drum. The bin is under them.
        foreach (int side in new[] { -1, 1 })
        {
            Vector3 foot = new(-0.62f * half.X, side * 0.48f * half.Y, -0.55f * half.Z), waist = foot with { Z = -0.05f * half.Z }, head = foot with { Z = 0.9f * half.Z };
            model.Round(foot, waist, 0.12f * half.Y, 0.4f * half.Y, GroundPaint.Metal, sides: 20).Round(waist, head, 0.4f * half.Y, GroundPaint.Metal, GroundPaint.SideDark)
                .Bar(new(-0.2f * half.X, side * 0.4f * drum, -0.3f * half.Z), new(-0.45f * half.X, side * 0.48f * half.Y, 0.55f * half.Z), 1.3f * thick, GroundPaint.SideDark);
        }
        model.Box(new(-0.9f * half.X, -0.7f * half.Y, floor), new(-0.35f * half.X, 0.7f * half.Y, -0.58f * half.Z), GroundPaint.Canvas);
        if (roof is not var (from, to))
            return model;

        float high = to - from, lid = from + 0.62f * high, pipe = 0.13f * high, duct = from + 0.38f * high;
        foreach (int side in new[] { -1, 1 })
        {
            // A hopper over the intake, wide at its rim and dark inside.
            float y = side * 0.45f * half.Y, wide = 0.2f * half.Y;
            model.Box(new(0.42f * half.X, y - wide, from - 0.02f), new(0.72f * half.X, y + wide, lid), GroundPaint.Side, front: -0.2f * half.X, back: -0.2f * half.X, sides: -0.2f * half.Y)
                .Box(new(0.2f * half.X, y - 0.43f * half.Y, lid), new(0.94f * half.X, y + 0.43f * half.Y, lid + 0.06f * high), GroundPaint.SideDark)
                .Box(new(0.25f * half.X, y - 0.37f * half.Y, lid), new(0.89f * half.X, y + 0.37f * half.Y, lid + 0.065f * high), GroundPaint.Dark);
            // The stack of a separator, with a cap, and the duct that brings its dust back to the hopper.
            Vector3 Stack(float share) => new(-0.62f * half.X, side * 0.48f * half.Y, from + share * high);
            model.Round(Stack(-0.02f), Stack(0.55f), 0.36f * half.Y, GroundPaint.Metal, GroundPaint.SideDark).Round(Stack(0.55f), Stack(0.75f), 0.36f * half.Y, 0.16f * half.Y, GroundPaint.Metal, sides: 20)
                .Round(Stack(0.7f), Stack(0.92f), 0.13f * half.Y, GroundPaint.SideDark).Round(Stack(0.92f), Stack(1), 0.2f * half.Y, GroundPaint.Dark)
                .Round(new(-0.5f * half.X, y, duct), new(0.36f * half.X, y, duct), pipe, GroundPaint.SideDark);
            foreach (float x in new[] { -0.2f, 0.1f })
                model.Round(new((x - 0.02f) * half.X, y, duct), new((x + 0.02f) * half.X, y, duct), 1.25f * pipe, GroundPaint.Metal);
        }
        // Across between the separators.
        return model.Round(new(-0.62f * half.X, -0.3f * half.Y, from + 0.3f * high), new(-0.62f * half.X, 0.3f * half.Y, from + 0.3f * high), 1.2f * pipe, GroundPaint.SideDark);
    }

    /// <summary>
    /// The head of a harvester: a drum across the way ahead, with rows of teeth that wind round it from both ends to the middle, in a hood between two cheeks. Under it a blade scrapes up what is
    /// left, and behind it the throat and two lifting arms go to the hull. It stands on the ground.
    /// </summary>
    /// <param name="gapM">From the head to the hull.</param>
    /// <param name="ahead">1 in front of the hull, -1 behind it.</param>
    public static GroundModel3D MakeHarvesterHead(Vector3 size, float gapM, int ahead)
    {
        const int around = 9;
        var half = size / 2;
        float tip = 0.4f * size.Z, drum = 0.74f * tip, x = half.X - tip, z = -half.Z + tip, cheek = 0.035f * size.Y, wide = half.Y - cheek;
        var model = Fitting(half.Z).Round(new(x, -wide, z), new(x, wide, z), drum, drum, GroundPaint.SideDark, GroundPaint.Dark, 24);
        Vector3 Round(float angle, float radius, float y) => new(x + radius * MathF.Cos(angle), y, z + radius * MathF.Sin(angle));
        int rows = Math.Max(6, (int)MathF.Round(wide / 0.22f));
        for (int row = 0; row < rows; row++)
            for (int i = 0; i < around; i++)
                foreach (int side in new[] { -1, 1 })
                {
                    // A bucket with a tooth on its edge.
                    float angle = (i + 2.2f * row / rows) * MathF.Tau / around, y = side * (row + 0.5f) * wide / rows;
                    model.Bar(Round(angle, 0.95f * drum, y), Round(angle - 0.1f, 0.88f * tip, y), 0.36f * wide / rows, GroundPaint.Side);
                    model.Bar(Round(angle - 0.08f, 0.86f * tip, y), Round(angle - 0.2f, tip, y), 0.16f * wide / rows, GroundPaint.Metal);
                }

        // The hood goes over the drum in flat plates, from high in front to the throat behind.
        float over = 1.1f * tip, rear = -half.X, top = half.Z;
        var hood = new List<Vector2> { new(x + 0.62f * over, z + 0.86f * over), new(x, top - 0.02f * size.Z), new(x - 0.9f * over, top - 0.02f * size.Z), new(rear, 0.55f * half.Z), new(rear, -0.55f * half.Z), new(x - 1.05f * over, -0.96f * half.Z) };
        for (int i = 0; i + 1 < hood.Count; i++)
        {
            Vector2 a = hood[i], b = hood[i + 1], along = Vector2.Normalize(b - a);
            var outwards = new Vector3(along.Y, 0, -along.X);
            // Seen from both sides, since the hood is open in front.
            foreach (bool outside in new[] { true, false })
            {
                var off = outside ? 0.03f * outwards : Vector3.Zero;
                model.Facing(new Vector3(a.X, -wide, a.Y) + off, new Vector3(b.X, -wide, b.Y) + off, new Vector3(b.X, wide, b.Y) + off, new Vector3(a.X, wide, a.Y) + off, outside ? outwards : -outwards, outside ? GroundPaint.Side : GroundPaint.Dark);
            }
            if (i < 3)
                foreach (float y in new[] { -0.5f, 0, 0.5f })
                    model.Bar(new(a.X, y * wide, a.Y + 0.03f), new(b.X, y * wide, b.Y + 0.03f), 0.05f, GroundPaint.SideDark);
        }
        model.Bar(new(hood[0].X, -wide, hood[0].Y), new(hood[0].X, wide, hood[0].Y), 0.05f, GroundPaint.Metal);

        // The cheeks, with the bearings and the drive of the drum outside them.
        var edge = new[] { new Vector2(x + 0.5f * tip, -0.97f * half.Z), new Vector2(x + 0.86f * tip, z), hood[0], hood[1], hood[2], hood[3], hood[4], hood[5] };
        var middle = new Vector2(x - 0.5f * tip, z);
        foreach (int side in new[] { -1, 1 })
        {
            float inner = side * wide, outer = side * half.Y;
            for (int i = 0; i < edge.Length; i++)
            {
                Vector2 a = edge[i], b = edge[(i + 1) % edge.Length];
                foreach (var (y, way) in new[] { (outer, side), (inner, -side) })
                    model._faces.Add(new Face(new(middle.X, y, middle.Y), way > 0 ? new(b.X, y, b.Y) : new(a.X, y, a.Y), way > 0 ? new(a.X, y, a.Y) : new(b.X, y, b.Y), way * Vector3.UnitY, GroundPaint.Side, false));
                var out_ = (a + b) / 2 - middle;
                model.Facing(new(a.X, inner, a.Y), new(b.X, inner, b.Y), new(b.X, outer, b.Y), new(a.X, outer, a.Y), new(out_.X, 0, out_.Y), GroundPaint.SideDark);
            }
            model.Drum(x, z, outer, outer + side * 0.07f, 0.5f * drum, GroundPaint.SideDark).Drum(x, z, outer, outer + side * 0.12f, 0.24f * drum, GroundPaint.Metal);
            model.Bar(new(x, outer + side * 0.04f, z), new(x - 1.15f * tip, outer + side * 0.04f, 0.45f * half.Z), 0.07f, GroundPaint.SideDark).Drum(x - 1.15f * tip, 0.45f * half.Z, outer, outer + side * 0.12f, 0.28f * drum, GroundPaint.Metal);
            model.Box(new(hood[1].X - 0.12f, side * 0.72f * wide - 0.1f, top - 0.02f * size.Z), new(hood[1].X + 0.06f, side * 0.72f * wide + 0.1f, top + 0.14f), GroundPaint.SideDark)
                .Box(new(hood[1].X + 0.06f, side * 0.72f * wide - 0.08f, top), new(hood[1].X + 0.08f, side * 0.72f * wide + 0.08f, top + 0.12f), GroundPaint.Lamp);
        }

        // The blade behind the drum, its teeth a little way in the ground.
        float low = -half.Z, lip = x - 0.35f * tip, heel = x - 1.05f * over;
        model.Box(new(heel, -wide, low), new(lip, wide, low + 0.05f * size.Z), GroundPaint.Metal, front: 0.15f * tip);
        int teeth = Math.Max(5, (int)MathF.Round(size.Y / 0.35f));
        for (int i = 0; i < teeth; i++)
            model.Bar(new(lip - 0.1f * tip, ((i + 0.5f) / teeth * 2 - 1) * 0.96f * wide, low + 0.03f * size.Z), new(lip + 0.22f * tip, ((i + 0.5f) / teeth * 2 - 1) * 0.96f * wide, low - 0.03f), 0.045f, GroundPaint.Metal);

        // The throat and the arms, to a little way into the hull, whose front can lean back.
        float into = rear - gapM - 0.35f, throat = 0.42f * wide;
        model.Box(new(rear - 0.3f * gapM, -1.25f * throat, -0.5f * half.Z), new(rear + 0.02f, 1.25f * throat, 0.5f * half.Z), GroundPaint.SideDark).Box(new(into, -throat, -0.4f * half.Z), new(rear, throat, 0.4f * half.Z), GroundPaint.Dark);
        foreach (int side in new[] { -1, 1 })
        {
            float y = side * 0.72f * wide;
            model.Box(new(rear - 0.05f, y - 0.16f, -0.35f * half.Z), new(rear + 0.06f, y + 0.16f, 0.45f * half.Z), GroundPaint.SideDark).Bar(new(rear, y, -0.15f * half.Z), new(into, y, -0.15f * half.Z), 0.1f, GroundPaint.Side)
                .Bar(new(rear, y, 0.3f * half.Z), new(into, y, 0.3f * half.Z), 0.055f, GroundPaint.Metal);
        }
        if (ahead < 0)
            for (int i = 0; i < model._faces.Count; i++)
            {
                static Vector3 Turned(Vector3 v) => new(-v.X, -v.Y, v.Z);
                var f = model._faces[i];
                model._faces[i] = f with { A = Turned(f.A), B = Turned(f.B), C = Turned(f.C), Normal = Turned(f.Normal) };
            }
        return model;
    }

    /// <summary>The smoke dischargers of one side: a cluster of four tubes for each salvo, one behind the other, that point ahead, out and up.</summary>
    public static GroundModel3D MakeDischargers(Vector3 size, int salvos, int left)
    {
        var half = size / 2;
        var model = Fitting(half.Z);
        float each = size.X / salvos, tube = 0.2f * half.Z, wall = -left * (half.Y + 0.06f);
        for (int i = 0; i < salvos; i++)
        {
            float front = half.X - i * each;
            // The bracket on the armour.
            model.Box(new(front - 0.8f * each, MathF.Min(wall, -left * 0.35f * half.Y), -0.75f * half.Z), new(front - 0.45f * each, MathF.Max(wall, -left * 0.35f * half.Y), 0.25f * half.Z), GroundPaint.SideDark);
            var way = Vector3.Normalize(new Vector3(0.8f, 0.45f * left, 0.55f));
            for (int k = 0; k < 4; k++)
            {
                var from = new Vector3(front - (0.72f - 0.1f * (k / 2)) * each, left * (k % 2 * 0.55f - 0.25f) * half.Y, (k / 2 * 0.55f - 0.6f) * half.Z);
                var to = from + way * 0.55f * each;
                model.Round(from, to, tube, tube, GroundPaint.Side, GroundPaint.Dark, 10).Round(to - way * 0.04f, to + way * 0.004f, 1.14f * tube, 1.14f * tube, GroundPaint.Metal, GroundPaint.Dark, 10);
            }
        }
        return model;
    }
}
