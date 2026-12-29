using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>
/// The outside of a unit in the designer, for the looks only: wings and tails of aircraft, the round body over their flat plates, and what is on the armour of a vehicle. These are made where
/// they are on the unit, unless it says otherwise. The damage engine is told of none of them.
/// </summary>
internal sealed partial class GroundModel3D
{
    // ----- wings, fins and struts -----

    /// <summary>A section of something with the shape of a wing: the middle of its chord, how deep it is along the aircraft, and how thick.</summary>
    readonly record struct Foil(Vector3 At, float Chord, float Thick);

    /// <summary>Sections of ten corners, from the rear edge over the top to the front edge and back below: arched for what lifts, and even for what does not.</summary>
    static readonly Vector2[] _arched = { new(-1, 0.05f), new(-0.5f, 0.45f), new(0.1f, 0.9f), new(0.55f, 1), new(0.88f, 0.6f), new(1, 0), new(0.85f, -0.5f), new(0.3f, -0.7f), new(-0.5f, -0.35f), new(-1, -0.05f) },
        _even = { new(-1, 0.05f), new(-0.5f, 0.5f), new(0.1f, 0.95f), new(0.55f, 0.95f), new(0.88f, 0.55f), new(1, 0), new(0.88f, -0.55f), new(0.3f, -1), new(-0.5f, -0.5f), new(-1, -0.05f) };

    /// <summary>A skin round sections that follow one another.</summary>
    /// <param name="up">The way that the top of a section looks.</param>
    /// <param name="flap">Between which sections, by the number of the first of them, the rear part moves.</param>
    void FoilSkin(IReadOnlyList<Foil> along, Vector3 up, Vector2[] section, Func<int, bool>? flap = null)
    {
        Vector3 P(int i, Foil f) => f.At + section[i % section.Length].X * f.Chord / 2 * Vector3.UnitX + section[i % section.Length].Y * f.Thick / 2 * up;
        for (int k = 0; k + 1 < along.Count; k++)
            for (int i = 0; i < section.Length; i++)
            {
                var middle = (section[i] + section[(i + 1) % section.Length]) / 2;
                Facing(P(i, along[k]), P(i + 1, along[k]), P(i + 1, along[k + 1]), P(i, along[k + 1]), middle.X * Vector3.UnitX + 3 * middle.Y * up, i is 0 or 8 && flap?.Invoke(k) == true ? GroundPaint.SideDark : GroundPaint.Side);
            }
        foreach (var (end, before) in new[] { (along[0], along[1]), (along[^1], along[^2]) })
            for (int i = 0; i < 4; i++)
                Facing(P(i, end), P(i + 1, end), P(8 - i, end), P(9 - i, end), end.At - before.At, GroundPaint.Side);
    }

    /// <summary>The gaps round a rear part that moves: a line along its hinge and one at each end, on both sides.</summary>
    void Hinge(Foil from, Foil to, Vector3 up, Vector2[] section)
    {
        foreach (int i in new[] { 1, 8 })
        {
            int rear = i == 1 ? 0 : 9, out_ = i == 1 ? 1 : -1;
            Vector3 P(int corner, Foil f) => f.At + section[corner].X * f.Chord / 2 * Vector3.UnitX + (section[corner].Y * f.Thick / 2 + out_ * 0.002f) * up;
            Pole(P(i, from), P(i, to), 0.006f, GroundPaint.Dark).Pole(P(i, from), P(rear, from), 0.006f, GroundPaint.Dark).Pole(P(i, to), P(rear, to), 0.006f, GroundPaint.Dark);
        }
    }

    /// <summary>From 0 at the root to 1 at the tip: even steps, and closer ones where the tip is round.</summary>
    static readonly float[] _outwards = { 0, 0.15f, 0.3f, 0.45f, 0.5f, 0.7f, 0.92f, 0.95f, 0.975f, 0.99f, 1 };
    const float RoundFrom = 0.92f;

    /// <summary>A section with the round of the tip taken off it.</summary>
    static Foil Rounded(Foil f, float out_)
    {
        float t = MathF.Max(0, (out_ - RoundFrom) / (1 - RoundFrom)), left = MathF.Sqrt(MathF.Max(0, 1 - t * t));
        return f with { Chord = f.Chord * (0.35f + 0.65f * left), Thick = f.Thick * (0.12f + 0.88f * left) };
    }

    /// <summary>Where the middle of a wing's chord is, from the middle of its root, and how deep it is there.</summary>
    /// <param name="out_">How far out, from 0 at its root to 1 at its tip.</param>
    /// <param name="spanM">From its root to its tip.</param>
    public static (float X, float Up, float Chord) WingAt(float out_, float spanM, float chordM, bool swept)
        => (-(swept ? 0.62f : 0.045f) * out_ * spanM, (swept ? 0.045f : 0.07f) * out_ * spanM, chordM * (1 - (swept ? 0.58f : 0.4f) * out_));

    /// <summary>A wing that gets narrower and thinner to its round tip and rises a little on the way, with its flap and aileron, and the fairing that joins it to the body. The middle of its box is at 0.</summary>
    /// <param name="left">0 for one that goes across the aircraft.</param>
    /// <param name="bodyM">How far out from the root the side of the body is. 0: no fairing.</param>
    /// <param name="reachM">How far up from the middle of the wing the fairing goes to the body; less than 0 for a body under the wing.</param>
    public static GroundModel3D MakeWing(Vector3 size, int left, bool swept, float bodyM = 0, float reachM = 0)
    {
        var model = Fitting(size.Z);
        float span = left == 0 ? size.Y / 2 : size.Y, root = left == 0 ? 0 : -left * size.Y / 2;
        foreach (int side in left == 0 ? new[] { -1, 1 } : new[] { left })
        {
            Foil At(float out_)
            {
                var (x, up, chord) = WingAt(out_, span, size.X, swept);
                return Rounded(new(new(x, root + side * out_ * span, up), chord, size.Z * (1 - 0.5f * out_)), out_);
            }
            var along = _outwards.Select(At).ToList();
            // The flap is inside, and the aileron behind the outer half.
            model.FoilSkin(along, Vector3.UnitZ, _arched, k => _outwards[k] is >= 0.15f and < 0.45f or >= 0.5f and < 0.9f);
            model.Hinge(along[1], along[3], Vector3.UnitZ, _arched);
            model.Hinge(along[4], along[6], Vector3.UnitZ, _arched);
            if (bodyM <= 0)
                continue;
            // Thick where it goes into the body, and one with the wing further out.
            Foil Joined(float out_, float share)
            {
                var wing = At(out_);
                float low = MathF.Min(-0.5f * wing.Thick, reachM), high = MathF.Max(0.5f * wing.Thick, reachM);
                return new(wing.At + new Vector3(0, 0, share * (low + high) / 2), wing.Chord * (1 + 0.14f * share), (1 - share) * 0.96f * wing.Thick + share * (high - low));
            }
            float body = MathF.Min(0.6f, bodyM / span), fillet = MathF.Min(0.25f, 0.45f / span);
            model.FoilSkin(new[] { 0, body, body + 0.2f * fillet, body + 0.45f * fillet, body + 0.7f * fillet, body + fillet }.Zip(new[] { 1, 1, 0.62f, 0.3f, 0.1f, 0 }, Joined).ToList(), Vector3.UnitZ, _even);
        }
        return model;
    }

    /// <summary>The two halves of a tailplane with their elevators.</summary>
    /// <param name="at">The middle of its rear edge, on the middle of the aircraft.</param>
    /// <param name="from">Where the halves come out of the body, and <paramref name="to"/> how far out they go.</param>
    public static GroundModel3D MakeTailplane(Vector3 at, float chordM, float from, float to, bool swept)
    {
        var model = Fitting(0.1f);
        foreach (int side in new[] { -1, 1 })
        {
            Foil At(float out_) => Rounded(new(at + new Vector3(chordM / 2 - (swept ? 0.55f : 0.08f) * out_ * (to - from), side * (from + out_ * (to - from)), 0.03f * out_ * (to - from)), chordM * (1 - 0.45f * out_), 0.1f * (1 - 0.45f * out_)), out_);
            var along = _outwards.Select(At).ToList();
            model.FoilSkin(along, Vector3.UnitZ, _even, k => _outwards[k] is >= 0.15f and < 0.9f);
            model.Hinge(along[1], along[6], Vector3.UnitZ, _even);
        }
        return model;
    }

    /// <summary>A fin that leans to the rear, with its rudder and a low fillet ahead of it along the back.</summary>
    /// <param name="at">The rear end of its foot.</param>
    /// <param name="lean">How far to the rear its top is, for each metre up.</param>
    public static GroundModel3D MakeFin(Vector3 at, float chordM, float highM, float lean)
    {
        var model = Fitting(highM);
        Foil At(float out_) => Rounded(new(at + new Vector3(chordM / 2 - lean * out_ * highM, 0, out_ * highM), chordM * (1 - 0.45f * out_), 0.12f * (1 - 0.45f * out_)), out_);
        var along = _outwards.Select(At).ToList();
        model.FoilSkin(along, Vector3.UnitY, _even, k => _outwards[k] is >= 0.15f and < 0.9f);
        model.Hinge(along[1], along[6], Vector3.UnitY, _even);
        model.FoilSkin(new Foil[] { new(at + new Vector3(0.75f * chordM, 0, 0), 1.5f * chordM, 0.13f), new(at + new Vector3(0.66f * chordM, 0, 0.09f * highM), 1.1f * chordM, 0.1f), new(at + new Vector3(0.55f * chordM, 0, 0.24f * highM), 0.7f * chordM, 0.05f) }, Vector3.UnitY, _even);
        return model;
    }

    /// <summary>A strut from a wing or a belly down to what hangs under it, with a shoe on the rack.</summary>
    public GroundModel3D Strut(Vector3 top, Vector3 foot, float chordM)
    {
        FoilSkin(new Foil[] { new(top, 1.15f * chordM, 0.1f), new(Vector3.Lerp(top, foot, 0.5f), chordM, 0.08f), new(foot, 0.95f * chordM, 0.08f) }, Vector3.UnitY, _even);
        return Box(foot + new Vector3(-0.55f * chordM, -0.06f, -0.03f), foot + new Vector3(0.55f * chordM, 0.06f, 0.015f), GroundPaint.SideDark, front: 0.05f, back: 0.05f);
    }

    /// <summary>An empty figure, for parts that are added to it one by one.</summary>
    public static GroundModel3D Exterior() => Fitting(1);

    /// <summary>A stub of a wing across the aircraft, as deep all along.</summary>
    public GroundModel3D StubWing(Vector3 middle, float chordM, float thickM, float halfSpanM)
    {
        FoilSkin(new Foil[] { new(middle - new Vector3(0, halfSpanM, 0), chordM, thickM), new(middle + new Vector3(0, halfSpanM, 0), chordM, thickM) }, Vector3.UnitZ, _even);
        return this;
    }

    // ----- round bodies -----

    /// <summary>A frame of a round body: how wide it is to each side, from where to where it goes up, and how square it is: 2 is an ellipse, and more has fuller corners.</summary>
    public readonly record struct Rib(float X, float Half, float Low, float High, float Square = 2.4f);

    /// <summary>The body between its ribs, which are in order from the rear. It goes through each of them without a kink, and never bulges out between two.</summary>
    public static Rib RibAt(IReadOnlyList<Rib> ribs, float x)
    {
        if (x <= ribs[0].X)
            return ribs[0] with { X = x };
        if (x >= ribs[^1].X)
            return ribs[^1] with { X = x };
        int k = 0;
        while (x > ribs[k + 1].X)
            k++;
        float long_ = ribs[k + 1].X - ribs[k].X, t = (x - ribs[k].X) / long_;
        float Of(Func<Rib, float> what)
        {
            float Slope(int i) => (what(ribs[i + 1]) - what(ribs[i])) / (ribs[i + 1].X - ribs[i].X);
            // Flat where it turns back, and otherwise no steeper than both sides allow.
            float At(int i)
            {
                if (i == 0 || i == ribs.Count - 1)
                    return Slope(Math.Min(i, ribs.Count - 2));
                float before = Slope(i - 1), after = Slope(i);
                return before * after <= 0 ? 0 : 2 * before * after / (before + after);
            }
            float t2 = t * t, t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * what(ribs[k]) + (t3 - 2 * t2 + t) * long_ * At(k) + (3 * t2 - 2 * t3) * what(ribs[k + 1]) + (t3 - t2) * long_ * At(k + 1);
        }
        return new(x, Of(r => r.Half), Of(r => r.Low), Of(r => r.High), Of(r => r.Square));
    }

    /// <summary>A skin round ribs.</summary>
    /// <param name="y">Its middle, to the left.</param>
    /// <param name="paint">By how far ahead it is, and how high on the round of the body: 1 is the top, 0 the side and -1 the bottom.</param>
    /// <param name="front">Of the flat front end. Null: as the rest.</param>
    /// <param name="cuts">Where a colour ends, so that it does so with a straight edge.</param>
    public GroundModel3D Shell(IReadOnlyList<Rib> ribs, float y, Func<float, float, GroundPaint>? paint = null, GroundPaint? front = null, GroundPaint? rear = null, IEnumerable<float>? cuts = null)
    {
        const int sides = 36;
        var xs = new List<float> { ribs[0].X };
        for (int k = 0; k + 1 < ribs.Count; k++)
        {
            int steps = Math.Clamp((int)MathF.Ceiling((ribs[k + 1].X - ribs[k].X) / 0.14f), 3, 24);
            xs.AddRange(Enumerable.Range(1, steps).Select(i => ribs[k].X + (ribs[k + 1].X - ribs[k].X) * i / steps));
        }
        xs = xs.Concat((cuts ?? Array.Empty<float>()).Where(c => c > xs[0] && c < xs[^1])).Order().ToList();
        Vector3 P(Rib r, int i)
        {
            var (sin, cos) = MathF.SinCos((i + 0.5f) * MathF.Tau / sides);
            float Pushed(float v) => MathF.Sign(v) * MathF.Pow(MathF.Abs(v), 2 / r.Square);
            return new(r.X, y + r.Half * Pushed(cos), (r.Low + r.High) / 2 + (r.High - r.Low) / 2 * Pushed(sin));
        }
        for (int k = 0; k + 1 < xs.Count; k++)
        {
            if (xs[k + 1] - xs[k] < 1e-4f)
                continue;
            Rib a = RibAt(ribs, xs[k]), b = RibAt(ribs, xs[k + 1]);
            var middle = new Vector3(0, y, (a.Low + a.High + b.Low + b.High) / 4);
            for (int i = 0; i < sides; i++)
            {
                Vector3 p = P(a, i), q = P(a, i + 1), r = P(b, i + 1), s = P(b, i);
                Facing(p, q, r, s, ((p + q + r + s) / 4 - middle) with { X = 0 }, paint?.Invoke((xs[k] + xs[k + 1]) / 2, MathF.Sin((i + 1) * MathF.Tau / sides)) ?? GroundPaint.Side);
            }
        }
        foreach (var (rib, way, colour) in new[] { (RibAt(ribs, xs[0]), -Vector3.UnitX, rear), (RibAt(ribs, xs[^1]), Vector3.UnitX, front) })
            for (int i = 0; i < sides; i++)
                _faces.Add(new Face(new(rib.X, y, (rib.Low + rib.High) / 2), P(rib, i), P(rib, i + 1), way, colour ?? GroundPaint.Side, false));
        return this;
    }

    /// <summary>
    /// The cockpit on the back of an aircraft: tinted glass over the crew in a frame, and behind it a low back that goes down to the body, or on to what stands there.
    /// </summary>
    /// <param name="body">The body that it stands on.</param>
    /// <param name="from">The rear end of the crew's places, and <paramref name="to"/> the front end.</param>
    /// <param name="high">Its top.</param>
    /// <param name="back">Where the back behind it begins to go down.</param>
    /// <param name="posts">Where there is a frame over the glass between two of the crew.</param>
    public GroundModel3D Cockpit(IReadOnlyList<Rib> body, float y, float from, float to, float half, float high, float back, IEnumerable<float> posts)
    {
        float Skin(float x) => RibAt(body, x).High;
        float roof = Skin((from + to) / 2), rise = high - roof, nose = to + 0.35f + 1.3f * rise, tail = MathF.Min(back, from) - 0.9f - 1.4f * rise;
        // Its foot is well inside the body.
        float Foot(float x) => Skin(x) - 0.3f - 0.3f * rise;
        Rib At(float x, float wide, float up) => new(x, half * wide, Foot(x), Skin(x) + (high - Skin(x)) * up, 2.3f);
        var ribs = new List<Rib> { At(tail, 0.3f, -0.06f) };
        if (back < from - 0.3f)
            ribs.Add(At(back, 0.92f, 0.94f));
        ribs.AddRange(new[] { At(from, 0.96f, 0.97f), At((from + to) / 2, 1, 1), At(to, 0.92f, 0.86f), At(nose, 0.45f, -0.06f) });
        const float frame = 0.035f;
        var arches = posts.Append(to + 0.1f).ToList();
        float rear = from + 0.02f, front = nose - 0.06f;
        return Shell(ribs, y, (x, round) => x > rear && x < front && round > 0.2f && !arches.Any(a => MathF.Abs(x - a) < frame) ? GroundPaint.Glass : x > rear - 0.07f && x < front && round > 0 ? GroundPaint.SideDark : GroundPaint.Side,
            cuts: arches.SelectMany(a => new[] { a - frame, a + frame }).Concat(new[] { rear, rear - 0.07f, front }));
    }

    /// <summary>The intake of a jet on one side of its body, open ahead.</summary>
    public GroundModel3D Intake(float rear, float front, float y, float middle, float highM, float wideM)
    {
        Rib At(float x, float share) => new(x, wideM * share, middle - highM / 2 * share, middle + highM / 2 * share, 3);
        Shell(new[] { At(rear, 0.35f), At(rear + 0.45f * (front - rear), 0.8f), At(front - 0.3f, 1), At(front, 0.94f) }, y, front: GroundPaint.Metal);
        return Shell(new[] { At(front - 0.02f, 0.8f), At(front + 0.004f, 0.8f) }, y, (_, _) => GroundPaint.Dark, GroundPaint.Dark);
    }

    /// <summary>A round housing over a block: the gearbox of a rotor, the shoulder of a wing.</summary>
    /// <param name="sunk">How far its foot goes on into what it stands on.</param>
    public GroundModel3D Housing(Vector3 low, Vector3 high, float sunk, float ahead, float behind)
    {
        float y = (low.Y + high.Y) / 2, half = (high.Y - low.Y) / 2, foot = low.Z - sunk, tall = high.Z - low.Z;
        return Shell(new Rib[]
        {
            new(low.X - behind, 0.35f * half, foot, low.Z + 0.1f * tall, 2.6f), new(low.X, 0.94f * half, foot, low.Z + 0.94f * tall, 3), new((low.X + high.X) / 2, half, foot, high.Z, 3.2f), new(high.X, 0.92f * half, foot, low.Z + 0.94f * tall, 3),
            new(high.X + ahead, 0.4f * half, foot, low.Z + 0.1f * tall, 2.6f),
        }, y);
    }

    /// <summary>What an aircraft looks through: its body in the hull as <see cref="MakeOptics"/> has it, and a ball in a turret under the chin.</summary>
    /// <param name="ball">The middle of the ball from the middle of the part, and how large the ball is.</param>
    public static GroundModel3D MakeChinOptics(Vector3 size, Vector3 ball, float round, bool thermal, bool radar)
    {
        var model = MakeOptics(size, null, thermal, radar);
        model.Round(ball + new Vector3(0, 0, 0.35f * round), ball + new Vector3(0, 0, 1.6f * round), 0.95f * round, 1.15f * round, GroundPaint.SideDark, sides: 20);
        if (radar)
            // Under a dome that waves go through.
            return model.Shell(new Rib[] { new(ball.X - 1.5f * round, 0.1f * round, ball.Z - 0.1f * round, ball.Z + 0.1f * round), new(ball.X, round, ball.Z - 0.9f * round, ball.Z + 0.7f * round), new(ball.X + 1.5f * round, 0.1f * round, ball.Z - 0.1f * round, ball.Z + 0.1f * round) }, ball.Y, (_, _) => GroundPaint.Canvas);
        const int rings = 8;
        for (int i = 0; i < rings; i++)
        {
            var (sin, cos) = MathF.SinCos(MathF.PI * (i / (float)rings - 0.5f));
            var (sinTo, cosTo) = MathF.SinCos(MathF.PI * ((i + 1) / (float)rings - 0.5f));
            model.Round(ball + new Vector3(0, 0, round * sin), ball + new Vector3(0, 0, round * sinTo), MathF.Max(0.02f, cos) * round, MathF.Max(0.02f, cosTo) * round, GroundPaint.SideDark, sides: 20);
        }
        // The eyes look ahead and a little down.
        var way = Vector3.Normalize(new Vector3(1, 0, -0.25f));
        foreach (int side in thermal ? new[] { -1, 1 } : new[] { 0 })
        {
            float lens = (thermal ? 0.32f : 0.5f) * round;
            var eye = ball + new Vector3(0, side * 0.42f * round, 0);
            model.Round(eye + 0.7f * round * way, eye + 1.04f * round * way, 1.2f * lens, 1.2f * lens, GroundPaint.Dark, sides: 16).Round(eye + round * way, eye + 1.06f * round * way, lens, lens, side > 0 ? GroundPaint.Lens : GroundPaint.Glass, sides: 16);
        }
        return model;
    }

    // ----- on the armour of a vehicle -----

    /// <summary>A round hatch on a plate, with its hinge; as a cupola it stands on a ring of periscopes.</summary>
    /// <param name="out_">The way that the plate looks, and <paramref name="ahead"/> the way to the front along it.</param>
    public GroundModel3D Hatch(Vector3 at, Vector3 out_, Vector3 ahead, float round, bool cupola)
    {
        var across = Vector3.Cross(out_, ahead);
        float ring = cupola ? 0.45f * round : 0.05f;
        Round(at - 0.05f * out_, at + ring * out_, 1.12f * round, cupola ? 1.02f * round : 1.12f * round, GroundPaint.SideDark, sides: 24).Round(at + ring * out_, at + (ring + 0.045f) * out_, 0.95f * round, 0.9f * round, GroundPaint.Side, sides: 24);
        for (int i = 0; cupola && i < 7; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 7);
            Vector3 way = cos * ahead + sin * across, along = Vector3.Cross(out_, way);
            Vector3 eye = at + 1.03f * round * way + 0.6f * ring * out_;
            Bar(eye - 0.2f * round * along, eye + 0.2f * round * along, 0.2f * ring, GroundPaint.Glass);
        }
        // The hinge behind it, and the handle.
        Vector3 hinge = at + (ring + 0.03f) * out_ - 0.95f * round * ahead;
        return Bar(hinge - 0.35f * round * across, hinge + 0.35f * round * across, 0.028f, GroundPaint.Dark)
            .Bar(at + (ring + 0.07f) * out_ + 0.45f * round * ahead - 0.2f * round * across, at + (ring + 0.07f) * out_ + 0.45f * round * ahead + 0.2f * round * across, 0.012f, GroundPaint.Metal);
    }

    /// <summary>A flat cover on a roof, chamfered, with hinges along one side.</summary>
    public GroundModel3D Cover(Vector3 low, Vector3 high, bool hingedLeft)
    {
        Box(low, high, GroundPaint.Side, front: 0.03f, back: 0.03f, sides: 0.03f);
        float y = hingedLeft ? high.Y : low.Y;
        foreach (float along in new[] { 0.2f, 0.8f })
            Bar(new(low.X + along * (high.X - low.X) - 0.07f, y, high.Z - 0.01f), new(low.X + along * (high.X - low.X) + 0.07f, y, high.Z - 0.01f), 0.022f, GroundPaint.Dark);
        return this;
    }

    /// <summary>The slats over an engine.</summary>
    public GroundModel3D Grille(Vector3 low, Vector3 high)
    {
        Box(low, high with { Z = low.Z + 0.35f * (high.Z - low.Z) }, GroundPaint.Dark);
        int slats = Math.Max(2, (int)((high.X - low.X) / 0.09f));
        float each = (high.X - low.X) / slats;
        for (int i = 0; i < slats; i++)
            Box(new(low.X + (i + 0.15f) * each, low.Y, low.Z), new(low.X + (i + 0.7f) * each, high.Y, high.Z), GroundPaint.SideDark, front: 0.25f * each);
        return Box(new(low.X, low.Y - 0.03f, low.Z), new(high.X, low.Y, high.Z + 0.01f), GroundPaint.Side).Box(new(low.X, high.Y, low.Z), new(high.X, high.Y + 0.03f, high.Z + 0.01f), GroundPaint.Side);
    }

    /// <summary>The shield that goes up and down with a gun where its barrel comes out of the armour, and the sleeve round the barrel.</summary>
    /// <param name="at">Where the middle of the barrel meets the plate.</param>
    /// <param name="barrel">Half as thick as the barrel is.</param>
    public GroundModel3D Mantlet(Vector3 at, float barrel, float round, float half)
    {
        Shell(new Rib[] { new(at.X - 0.4f * round, half, at.Z - 0.95f * round, at.Z + 0.95f * round, 4), new(at.X + 0.3f * round, 0.97f * half, at.Z - 0.9f * round, at.Z + 0.9f * round, 4), new(at.X + 0.75f * round, 0.72f * half, at.Z - 0.6f * round, at.Z + 0.6f * round, 3) }, at.Y);
        return Round(at + new Vector3(0.6f * round, 0, 0), at + new Vector3(0.75f * round + 5 * barrel, 0, 0), 2.1f * barrel, 1.45f * barrel, GroundPaint.SideDark, sides: 20);
    }

    /// <summary>The sheet over a track, with a flap that bends down before and behind it.</summary>
    /// <param name="low">The rear end of it on the lower side of its width, and its height.</param>
    public GroundModel3D Fender(Vector3 low, Vector3 high, int left)
    {
        const float thick = 0.025f, flap = 0.26f, down = 0.17f, lip = 0.09f;
        Box(low, high with { Z = low.Z + thick }, GroundPaint.Side);
        float edge = left > 0 ? high.Y : low.Y;
        Box(new(low.X, MathF.Min(edge, edge - left * thick), low.Z - lip), new(high.X, MathF.Max(edge, edge - left * thick), low.Z), GroundPaint.Side);
        foreach (int ahead in new[] { -1, 1 })
        {
            float x = ahead > 0 ? high.X : low.X;
            Vector3 P(float along, float y, float up) => new(x + ahead * along * flap, y, low.Z + up - along * down);
            Facing(P(0, low.Y, thick), P(0, high.Y, thick), P(1, high.Y, thick), P(1, low.Y, thick), new(ahead, 0, 1), GroundPaint.Side);
            Facing(P(0, low.Y, 0), P(0, high.Y, 0), P(1, high.Y, 0), P(1, low.Y, 0), new(-ahead, 0, -1), GroundPaint.SideDark);
            Facing(P(1, low.Y, 0), P(1, high.Y, 0), P(1, high.Y, thick), P(1, low.Y, thick), new(ahead, 0, 0), GroundPaint.SideDark);
            foreach (int side in new[] { -1, 1 })
                Facing(P(0, side < 0 ? low.Y : high.Y, 0), P(1, side < 0 ? low.Y : high.Y, 0), P(1, side < 0 ? low.Y : high.Y, thick), P(0, side < 0 ? low.Y : high.Y, thick), side * Vector3.UnitY, GroundPaint.Side);
        }
        return this;
    }

    /// <summary>The bent sheet over a wheel.</summary>
    /// <param name="hub">The middle of the wheel.</param>
    /// <param name="from">The inner and the outer edge of the sheet, to the left.</param>
    public GroundModel3D Mudguard(Vector3 hub, float round, float from, float to)
    {
        const int steps = 10;
        const float thick = 0.03f;
        Vector3 P(int i, float r, float y)
        {
            var (sin, cos) = MathF.SinCos((0.06f + 0.88f * i / steps) * MathF.PI);
            return new(hub.X + r * cos, y, hub.Z + r * sin);
        }
        for (int i = 0; i < steps; i++)
        {
            var out_ = (P(i, 1, 0) + P(i + 1, 1, 0)) / 2 - new Vector3(hub.X, 0, hub.Z);
            Facing(P(i, round + thick, from), P(i + 1, round + thick, from), P(i + 1, round + thick, to), P(i, round + thick, to), out_, GroundPaint.Side);
            Facing(P(i, round, from), P(i + 1, round, from), P(i + 1, round, to), P(i, round, to), -out_, GroundPaint.SideDark);
            foreach (float y in new[] { from, to })
                Facing(P(i, round, y), P(i + 1, round, y), P(i + 1, round + thick, y), P(i, round + thick, y), (y == to ? to - from : from - to) * Vector3.UnitY, GroundPaint.Side);
        }
        foreach (int end in new[] { 0, steps })
            Facing(P(end, round, from), P(end, round, to), P(end, round + thick, to), P(end, round + thick, from), -Vector3.UnitZ, GroundPaint.SideDark);
        return this;
    }

    /// <summary>A headlight on the front plate, with a hood.</summary>
    public GroundModel3D Headlight(Vector3 at, float round)
        => Round(at - new Vector3(0.12f, 0, 0), at + new Vector3(0.06f, 0, 0), 0.8f * round, round, GroundPaint.SideDark, sides: 16).Round(at + new Vector3(0.05f, 0, 0), at + new Vector3(0.075f, 0, 0), 0.82f * round, 0.78f * round, GroundPaint.Lamp, sides: 16)
            .Box(at + new Vector3(-0.08f, -round, 0.75f * round), at + new Vector3(0.12f, round, 1.12f * round), GroundPaint.SideDark, front: 0.03f);

    /// <summary>A silencer upright on the rear plate, and the pipe out of it to the rear.</summary>
    /// <param name="at">The foot of it on the plate.</param>
    public GroundModel3D ExhaustPipe(Vector3 at, float highM)
    {
        float round = 0.085f, x = at.X - 1.15f * round;
        Vector3 At(float up) => new(x, at.Y, at.Z + up * highM);
        Round(At(0), At(0.72f), round, round, GroundPaint.Metal, GroundPaint.SideDark, 16).Round(At(0.72f), At(0.86f), round, 0.5f * round, GroundPaint.Metal, sides: 16);
        foreach (float up in new[] { 0.12f, 0.56f })
            Round(At(up), At(up + 0.07f), 1.1f * round, 1.1f * round, GroundPaint.Dark, sides: 16).Box(new(x, at.Y - 0.03f, At(up).Z), new(at.X + 0.01f, at.Y + 0.03f, At(up + 0.07f).Z), GroundPaint.Dark);
        return Round(At(0.82f), At(1.02f) - new Vector3(0.05f, 0, 0), 0.5f * round, 0.5f * round, GroundPaint.SideDark, sides: 12).Round(At(1) - new Vector3(0.03f, 0, 0), At(1.06f) - new Vector3(0.2f, 0, 0), 0.52f * round, 0.56f * round, GroundPaint.SideDark, GroundPaint.Burnt, 12);
    }

    /// <summary>A small red light at the rear.</summary>
    public GroundModel3D TailLight(Vector3 at) => Box(at + new Vector3(-0.05f, -0.07f, -0.045f), at + new Vector3(0.01f, 0.07f, 0.045f), GroundPaint.SideDark).Box(at + new Vector3(-0.06f, -0.05f, -0.03f), at + new Vector3(-0.05f, 0.05f, 0.03f), GroundPaint.Lens);

    /// <summary>A whip antenna on its spring.</summary>
    public GroundModel3D Antenna(Vector3 at, float highM) => Round(at, at + new Vector3(0, 0, 0.12f), 0.04f, 0.025f, GroundPaint.Dark).Pole(at + new Vector3(0, 0, 0.1f), at + new Vector3(-0.12f * highM, 0, highM), 0.008f, GroundPaint.Dark);

    /// <summary>A box for tools with its lid and clasps.</summary>
    public GroundModel3D ToolBox(Vector3 low, Vector3 high)
    {
        Box(low, high with { Z = high.Z - 0.04f }, GroundPaint.Side).Box(new(low.X - 0.01f, low.Y - 0.01f, high.Z - 0.05f), new(high.X + 0.01f, high.Y + 0.01f, high.Z), GroundPaint.SideDark, sides: 0.02f);
        foreach (float along in new[] { 0.25f, 0.75f })
            Box(new(low.X + along * (high.X - low.X) - 0.02f, low.Y - 0.015f, high.Z - 0.11f), new(low.X + along * (high.X - low.X) + 0.02f, high.Y + 0.015f, high.Z - 0.03f), GroundPaint.Metal);
        return this;
    }

    /// <summary>A sheet on a flat face with its corners given, a hair in front of it: glass, a door, or a panel. It has a frame round it when it is glass.</summary>
    /// <param name="corners">In their order round it.</param>
    public GroundModel3D Panel(Vector3[] corners, Vector3 out_, GroundPaint paint)
    {
        Facing(corners[0] + 0.012f * out_, corners[1] + 0.012f * out_, corners[2] + 0.012f * out_, corners[3] + 0.012f * out_, out_, paint);
        for (int i = 0; i < 4; i++)
            Bar(corners[i], corners[(i + 1) % 4], paint == GroundPaint.Glass ? 0.028f : 0.016f, paint == GroundPaint.Glass ? GroundPaint.SideDark : GroundPaint.Dark);
        return this;
    }
}
