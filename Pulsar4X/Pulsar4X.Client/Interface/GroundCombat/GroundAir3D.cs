using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// The way of a sortie over the field. A clash keeps in which beat it came, attacked or was hit, and not where it was in between: it circles off to the side it
/// came from until it is called in, runs in through its last beat, lets go of what it has at <see cref="Release"/>, and turns away. Fighters and scouts have a
/// place for each beat (<see cref="GroundSortieView.Path"/>), and fly from one to the next; a fighter that fires at another aircraft turns towards it for that.
/// Who is shot down falls out of its way.
/// </summary>
public static class GroundAir3D
{
    /// <summary>Shares of the beat of its attack: when it is nearest to its target, when the first of those that are hit begins to fall, and how long that takes.</summary>
    public const float Release = 0.5f, Falls = 0.34f, FallsFor = 0.22f;

    const float OutM = 3400, CircleM = 420;

    /// <summary>How high each layer of the air is drawn: nearer together than they are, to be in one picture with the ground.</summary>
    static float HighM(GroundAirBand band) => band switch { GroundAirBand.Low => 650, GroundAirBand.Medium => 1100, _ => 1600 };

    /// <summary>An aircraft at a moment.</summary>
    /// <param name="Fall">How far it has fallen, 0 to 1; -1 for one that flies.</param>
    public readonly record struct Craft(Vector3 At, Vector3 Ahead, Vector3 Up, float Fall);

    static Vector3 Way(double deg) => new((float)Math.Cos(deg * Math.PI / 180), (float)Math.Sin(deg * Math.PI / 180), 0);

    static bool RunsIn(GroundSortieView sortie) => sortie.End is GroundSortieEnd.Attacked or GroundSortieEnd.DrivenOff or GroundSortieEnd.ShotDown;

    /// <summary>The middle of the circle in which it waits: out where it came from, and not far off the map.</summary>
    static Vector3 Waits(GroundRelief relief, GroundSortieView sortie, Vector2 objective)
    {
        var at = new Vector3(objective, 0) + Way(sortie.FromDeg) * OutM;
        return Over(relief, at.X, at.Y, GroundAirBand.Low);
    }

    /// <summary>In a layer of the air, and not far off the map.</summary>
    static Vector3 Over(GroundRelief relief, double x, double y, GroundAirBand band) => relief.On((float)Math.Clamp(x, -300, relief.LengthM + 300), (float)Math.Clamp(y, -300, relief.WidthM + 300), HighM(band));

    /// <summary>A fighter or a scout on its way over the battlefield.</summary>
    static Vector3 Circles(GroundRelief relief, GroundSortieView sortie, double beats)
    {
        int beat = (int)Math.Floor(beats), i = beat - sortie.Beat;
        float t = (float)(beats - beat);
        Vector3 Point(int n)
        {
            var place = sortie.Path[Math.Clamp(n, 0, sortie.Path.Count - 1)];
            return Over(relief, place.XM, place.YM, place.Band);
        }
        Vector3 a = Point(i), b = Point(i + 1);
        var at = Bent(a, a + (b - Point(i - 1)) / 6, b - (Point(i + 2) - a) / 6, b, t);
        // Home again at the end of its last beat.
        if (beat >= sortie.EndBeat && t > Release)
            at += Way(sortie.FromDeg) * (3800 * MathF.Pow((t - Release) / (1 - Release), 2));
        foreach (var fight in sortie.Fights)
            if (fight.Beat == beat)
            {
                // It is there when the first begin to fall, and turns about whom it fights.
                float near = MathF.Pow(MathF.Sin(MathF.PI * (t < 0.4f ? t / 0.8f : 0.5f + (t - 0.4f) / 1.2f)), 2), turn = sortie.Air * 2.4f + t * 2 * MathF.Tau;
                return Vector3.Lerp(at, Over(relief, fight.XM, fight.YM, sortie.Path[0].Band) + 120 * new Vector3(MathF.Cos(turn), MathF.Sin(turn), 0.3f), near);
            }
        return at;
    }

    /// <summary>Where the first of a sortie is, in beats since the start of the clash. From its coming to the end of its last beat.</summary>
    public static Vector3 Lead(GroundRelief relief, GroundSortieView sortie, GroundLift lift, Vector2 objective, double beats)
    {
        if (sortie.Loiters)
            return Circles(relief, sortie, beats);
        Vector3 run = Way(sortie.FromDeg), middle = Waits(relief, sortie, objective), far = middle + run * 2600 + new Vector3(0, 0, 250);
        // It comes to the circle, and leaves it, where the circle goes the way that it flies.
        float turn = (float)((sortie.FromDeg + 90) * Math.PI / 180);
        Vector3 Circle(double round) => middle + new Vector3(MathF.Cos(turn + (float)round * MathF.Tau), MathF.Sin(turn + (float)round * MathF.Tau), 0) * CircleM;
        bool last = beats >= sortie.EndBeat, first = beats < sortie.Beat + 1;
        float t = (float)(last ? beats - sortie.EndBeat : beats - Math.Floor(beats));
        if (!last || sortie.End == GroundSortieEnd.Waited)
            return first ? Vector3.Lerp(far, Circle(0), t) : Circle(t);
        var from = sortie.Beat == sortie.EndBeat ? far : Circle(0);
        if (!RunsIn(sortie))
            return Vector3.Lerp(from, far + new Vector3(0, 2600, 0), t);

        // Rotors and thrusters stay further off, and low.
        var target = relief.On((float)sortie.XM, (float)sortie.YM);
        bool reached = sortie.End == GroundSortieEnd.Attacked;
        var near = target + (reached ? run * (lift == GroundLift.Wings ? 380 : 620) : Vector3.Zero) + new Vector3(0, 0, reached ? lift == GroundLift.Wings ? 260 : 170 : 420);
        var aside = new Vector3(-run.Y, run.X, 0);
        var away = near + aside * 2300 + run * 1500 + new Vector3(0, 0, 420);
        if (t < Release)
        {
            float s = t / Release;
            return Bent(from, Vector3.Lerp(from, near, 0.4f), near + run * 700 + new Vector3(0, 0, 210), near, s);
        }
        return Bent(near, near - run * 700 + new Vector3(0, 0, 60), near - run * 500 + aside * 1500 + new Vector3(0, 0, 330), away, (t - Release) / (1 - Release));
    }

    static Vector3 Bent(Vector3 from, Vector3 a, Vector3 b, Vector3 to, float s)
        => (1 - s) * (1 - s) * (1 - s) * from + 3 * s * (1 - s) * (1 - s) * a + 3 * s * s * (1 - s) * b + s * s * s * to;

    /// <summary>One aircraft of a sortie, or null when it is not there: before it comes, after it has gone, or once it lies on the ground.</summary>
    /// <param name="number">From 0. The last ones are those that are shot down.</param>
    /// <param name="size">How many times their true size the aircraft are shown.</param>
    public static Craft? At(GroundRelief relief, GroundSortieView sortie, GroundLift lift, Vector2 objective, double beats, int number, float size)
    {
        if (beats < sortie.Beat || beats >= sortie.EndBeat + 1)
            return null;
        int loss = number - (sortie.Aircraft - sortie.Lost.Count);
        double falls = loss >= 0 ? sortie.Lost[loss].Beat + Falls + 0.04 * loss : double.PositiveInfinity;
        bool falling = beats >= falls;
        double when = falling ? falls : beats;
        Vector3 at = Lead(relief, sortie, lift, objective, when), next = Lead(relief, sortie, lift, objective, when + 0.004), then = Lead(relief, sortie, lift, objective, when + 0.03);
        var ahead = Vector3.Normalize(next - at);
        var level = Vector3.Normalize(ahead with { Z = 0 });
        var left = new Vector3(-level.Y, level.X, 0);
        // A wedge behind the first.
        int row = (number + 1) / 2;
        at += (left * (number % 2 == 0 ? -1 : 1) * 14 - level * 9) * row * size;
        at.Z = MathF.Max(at.Z, relief.HeightAt(at.X, at.Y) + 12 * size);
        // It leans into its turn.
        float bend = Math.Clamp(Vector3.Dot(Vector3.Normalize(then - next), left) * 2.5f, -0.9f, 0.9f);
        var up = Vector3.Normalize(Vector3.UnitZ + left * bend);
        if (!falling)
            return new Craft(at, ahead, Upright(ahead, up), -1);

        float fall = (float)(beats - falls) / FallsFor;
        if (fall >= 1)
            return null;
        var down = Down(relief, sortie, loss, size);
        var place = Vector3.Lerp(at, down, fall);
        place.Z = at.Z + (down.Z - at.Z) * fall * fall;
        var nose = Vector3.Normalize(Vector3.Lerp(ahead, -Vector3.UnitZ, 0.75f * fall));
        float roll = fall * 7;
        return new Craft(place, nose, Upright(nose, Vector3.UnitZ * MathF.Cos(roll) + left * MathF.Sin(roll) + level * 0.2f), fall);
    }

    /// <summary>The aircraft of a sortie that are fired at in a beat, by their numbers: those that come down in it first, and none that already has.</summary>
    public static List<int> Targets(GroundSortieView sortie, int beat)
    {
        int stay = sortie.Aircraft - sortie.Lost.Count;
        return Enumerable.Range(0, sortie.Aircraft).Where(n => n < stay || sortie.Lost[n - stay].Beat >= beat).OrderBy(n => n >= stay && sortie.Lost[n - stay].Beat == beat ? 0 : 1).ToList();
    }

    static Vector3 Upright(Vector3 ahead, Vector3 up) => Vector3.Normalize(up - ahead * Vector3.Dot(up, ahead));

    /// <summary>Where one that is shot down comes to lie.</summary>
    /// <param name="loss">Its place in <see cref="GroundSortieView.Lost"/>.</param>
    public static Vector3 Down(GroundRelief relief, GroundSortieView sortie, int loss, float size)
    {
        var lost = sortie.Lost[loss];
        float turn = GroundRelief.Chance(sortie.Air * 17 + lost.Beat, loss) * MathF.Tau;
        return relief.On(Math.Clamp((float)lost.XM + 12 * size * MathF.Cos(turn), 0, relief.LengthM), Math.Clamp((float)lost.YM + 12 * size * MathF.Sin(turn), 0, relief.WidthM));
    }
}
