using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Where the rooms of a ship go in a picture: the plan of its design seen from above, as in the Ship Designer, with the bow to the right and
/// port at the top. A room is where its component is and as large, but never too small for a name and a group. So rooms are pushed apart where
/// they would lie over one another, never past each other: from stern to bow and from port to starboard they keep the order they have in the
/// design (<see cref="IsAcross"/>). Of two that stand one above the other, the upper one is drawn nearer the top. The hull is drawn round them, wider where they need it.
/// The facilities of a colony are put in place in the same way, without a hull: east is to the right and north at the top. One that is as long
/// as several others beside it is drawn along all of them, so that the ways between them are short.
/// </summary>
internal sealed class ShipPlan
{
    /// <summary>The least that a room has to be: a name, the air, and a group under them.</summary>
    static readonly Vector2 Least = new(InteriorLayout.Token.X + 10, 34 + InteriorLayout.Token.Y);
    /// <summary>Between two rooms, and round the ship.</summary>
    const float Gap = 9;
    static readonly Vector2 Margin = new(24, 40);
    /// <summary>A long thin ship is drawn up to so much wider than it is, for its rooms to have the height they need.</summary>
    const float MostWidened = 1.8f;
    /// <summary>Between a room and the hull; and how steeply the hull comes back in beside a room that it was widened for.</summary>
    const float HullGap = 11, HullSlope = 0.8f;

    public RoomShape[] Rooms { get; }
    /// <summary>1 for a room above another at the same place of the plan, -1 for one below, else 0.</summary>
    public int[] Decks { get; }
    /// <summary>The hull's outline, closed; empty when it is not known.</summary>
    public Vector2[] Hull { get; } = Array.Empty<Vector2>();
    /// <summary>What stands outside the hull or goes through it and is no room.</summary>
    public IReadOnlyList<(Vector2 Min, Vector2 Max)> Fittings { get; } = Array.Empty<(Vector2, Vector2)>();

    /// <summary>What a room takes up in the design, in metres. Y is to port and Z up.</summary>
    readonly record struct Box(double X, double Y, double Z, double Length, double Width)
    {
        public double GapX(Box b) => Math.Abs(X - b.X) - (Length + b.Length) / 2;
        public double GapY(Box b) => Math.Abs(Y - b.Y) - (Width + b.Width) / 2;
    }

    /// <summary>Whether one is so much further to a side than the other that it shows: by a quarter of the narrower one.</summary>
    static bool IsAcross(Box a, Box b) => Math.Abs(a.Y - b.Y) > 0.25 * Math.Min(a.Width, b.Width);

    public ShipPlan(GroundInteriorView view, Vector2 origin, Vector2 size)
    {
        var boxes = view.Rooms.Select(r => r.LengthM > 0 && r.WidthM > 0 ? new Box(r.XM, r.YM, r.ZM, r.LengthM, r.WidthM)
            : new Box(r.XM, r.YM, r.ZM, Math.Cbrt(r.VolumeM3), Math.Cbrt(r.VolumeM3))).ToArray();
        int count = boxes.Length;
        // A facility's name can take a second line.
        float leastY = view.IsShip ? Least.Y : InteriorLayout.WrappedLabelPx + InteriorLayout.Token.Y;
        var outline = view.Hull?.OutlineM ?? Array.Empty<InteriorPoint>();
        Decks = boxes.Select((a, i) => boxes.Where((b, j) => j != i && a.GapX(b) < 0 && a.GapY(b) < -0.5 * Math.Min(a.Width, b.Width) && Math.Abs(a.Z - b.Z) > 0.5)
            .Select(b => Math.Sign(a.Z - b.Z)).FirstOrDefault()).ToArray();

        // To scale, as large as there is room for.
        double sternM = boxes.Min(b => b.X - b.Length / 2), bowM = boxes.Max(b => b.X + b.Length / 2);
        double starboardM = boxes.Min(b => b.Y - b.Width / 2), portM = boxes.Max(b => b.Y + b.Width / 2);
        foreach (var p in outline)
            (sternM, bowM, starboardM, portM) = (Math.Min(sternM, p.XM), Math.Max(bowM, p.XM), Math.Min(starboardM, p.YM), Math.Max(portM, p.YM));
        var area = Vector2.Max(size - 2 * Margin, new Vector2(1));
        double scaleX = Math.Min(area.X / Math.Max(1, bowM - sternM), area.Y / Math.Max(1, portM - starboardM));
        double scaleY = Math.Min(MostWidened * scaleX, area.Y / Math.Max(1, portM - starboardM));
        var middle = origin + size / 2;
        double middleXM = (sternM + bowM) / 2, middleYM = (starboardM + portM) / 2;
        float ToX(double x) => middle.X + (float)((x - middleXM) * scaleX);
        float ToY(double y) => middle.Y - (float)((y - middleYM) * scaleY);

        // Which rooms are one after another from stern to bow, and which abreast: as there is more between them. One above another counts as abreast.
        int[] alongKey = Rank(Enumerable.Range(0, count).OrderBy(i => Math.Round(boxes[i].X, 1)).ThenBy(i => i));
        int[] acrossKey = Rank(Enumerable.Range(0, count).OrderByDescending(i => Math.Round(boxes[i].Y, 1)).ThenByDescending(i => boxes[i].Z).ThenBy(i => i));
        var along = new bool[count, count];
        for (int a = 0; a < count; a++)
            for (int b = 0; b < count; b++)
                along[a, b] = boxes[a].GapX(boxes[b]) is var gapX && gapX >= boxes[a].GapY(boxes[b]) && (gapX >= -0.01 || Math.Abs(boxes[a].Z - boxes[b].Z) <= 0.5);

        var alongAxis = new Axis(alongKey, (a, b) => Math.Abs(boxes[a].X - boxes[b].X) > 0.1, boxes.Select(b => ToX(b.X)).ToArray(), (a, b) => along[a, b], origin.X + Margin.X, origin.X + size.X - Margin.X);
        var acrossAxis = new Axis(acrossKey, (a, b) => IsAcross(boxes[a], boxes[b]), boxes.Select(b => ToY(b.Y)).ToArray(), (a, b) => !along[a, b], origin.Y + Margin.Y, origin.Y + size.Y - Margin.Y);
        float[] Sizes(Func<Box, double> of, double scale, float least) => boxes.Select(b => MathF.Max(least, (float)(of(b) * scale)) / 2).ToArray();

        // All rooms a little smaller where they would not fit, the smallest ones last.
        float[]? lengths = null;
        foreach (float least in new[] { 90, 76, 62, Least.X })
            foreach (float share in new[] { 1, 0.85f, 0.7f, 0.5f, 0 })
                if (lengths == null && Sizes(b => b.Length, scaleX * share, least) is var fits && alongAxis.Fits(fits))
                    lengths = fits;
        lengths ??= Sizes(b => b.Length, 0, Least.X);
        // Too many one after another for the picture: neighbours that are close to abreast stand beside each other instead.
        var least_ = Sizes(b => b.Width, 0, leastY);
        var tried = new HashSet<(int, int)>();
        while (!alongAxis.Fits(lengths))
        {
            var chain = alongAxis.Longest(lengths);
            var close = chain.Zip(chain.Skip(1)).Where(p => along[p.First, p.Second] && !tried.Contains(p)).OrderBy(p => Math.Abs(boxes[p.First].X - boxes[p.Second].X)).ThenBy(p => p.First).ToList();
            if (close.Count == 0)
                break;
            var (a, b) = close[0];
            tried.Add((a, b));
            along[a, b] = along[b, a] = false;
            if (!acrossAxis.Fits(least_))
                along[a, b] = along[b, a] = true;
        }
        float[]? widths = null;
        foreach (float share in new[] { 1, 0.85f, 0.7f, 0.5f, 0 })
            if (widths == null && Sizes(b => b.Width, scaleY * share, leastY) is var fits && acrossAxis.Fits(fits))
                widths = fits;
        widths ??= least_;
        var xs = alongAxis.Places(ref lengths);
        var ys = acrossAxis.Places(ref widths);
        if (!view.IsShip)
        {
            Spread(xs, lengths, ys, widths, (a, b) => boxes[a].Length >= boxes[b].Length && boxes[a].GapX(boxes[b]) < -0.01);
            Spread(ys, widths, xs, lengths, (a, b) => boxes[a].Width >= boxes[b].Width && boxes[a].GapY(boxes[b]) < -0.01);
        }
        // A facility stands turned at its saved heading (counter-clockwise from east); the plan's y runs south, so the turn is the other way.
        Rooms = Enumerable.Range(0, count).Select(i => new RoomShape(new Vector2(xs[i], ys[i]), new Vector2(lengths[i], widths[i]), false,
            view.IsShip ? 0 : -(float)view.Rooms[i].HeadingRad)).ToArray();
        if (outline.Count < 3)
            return;

        // The hull and what stands on it go where the rooms beside them went.
        var anchors = Enumerable.Range(0, count).GroupBy(i => Math.Round(boxes[i].X, 1)).OrderBy(g => g.Key).Select(g => (M: g.Key, Px: g.Average(i => xs[i]))).ToList();
        var inside = Enumerable.Range(0, count).Where(i => !view.Rooms[i].Straddles).ToList();
        double hullStern = outline.Min(p => p.XM), hullBow = outline.Max(p => p.XM);
        float sternPx = anchors[0].Px - (float)((anchors[0].M - hullStern) * scaleX), bowPx = anchors[^1].Px + (float)((hullBow - anchors[^1].M) * scaleX);
        if (inside.Count > 0)
            (sternPx, bowPx) = (MathF.Min(sternPx, inside.Min(i => xs[i] - lengths[i]) - HullGap), MathF.Max(bowPx, inside.Max(i => xs[i] + lengths[i]) + HullGap));
        if (hullStern < anchors[0].M)
            anchors.Insert(0, (hullStern, MathF.Max(sternPx, origin.X + 6)));
        if (hullBow > anchors[^1].M)
            anchors.Add((hullBow, MathF.Min(bowPx, origin.X + size.X - 6)));
        float MapX(double x)
        {
            if (x <= anchors[0].M)
                return anchors[0].Px + (float)((x - anchors[0].M) * scaleX);
            for (int i = 1; i < anchors.Count; i++)
                if (x <= anchors[i].M)
                    return anchors[i - 1].Px + (anchors[i].Px - anchors[i - 1].Px) * (float)((x - anchors[i - 1].M) / (anchors[i].M - anchors[i - 1].M));
            return anchors[^1].Px + (float)((x - anchors[^1].M) * scaleX);
        }
        // How far out the hull has to be at a place, for the rooms there to be in it; of one that goes through it, half.
        float Needed(float x, int side)
        {
            float needed = 0;
            for (int i = 0; i < count; i++)
            {
                float reach = side * (middle.Y - ys[i]) + (view.Rooms[i].Straddles ? 0 : widths[i] + HullGap);
                needed = MathF.Max(needed, reach - HullSlope * MathF.Max(0, MathF.Abs(x - xs[i]) - lengths[i] - HullGap));
            }
            return needed;
        }
        double HalfM(double x, int side)
        {
            double half = 0;
            for (int i = 0; i < outline.Count; i++)
            {
                var (p, q) = (outline[i], outline[(i + 1) % outline.Count]);
                if (x < Math.Min(p.XM, q.XM) - 1e-6 || x > Math.Max(p.XM, q.XM) + 1e-6)
                    continue;
                double y = Math.Abs(p.XM - q.XM) < 1e-6 ? side * p.YM > side * q.YM ? p.YM : q.YM : p.YM + (q.YM - p.YM) * Math.Clamp((x - p.XM) / (q.XM - p.XM), 0, 1);
                half = Math.Max(half, side * (y - middleYM));
            }
            return half;
        }
        Vector2 Map(double x, double y)
        {
            int side = y >= middleYM ? 1 : -1;
            double off = Math.Abs(y - middleYM), half = HalfM(x, side);
            float at = MapX(x), hull = MathF.Max((float)(half * scaleY), half > 0 ? Needed(at, side) : 0);
            return new Vector2(at, middle.Y - side * (off <= half && half > 0 ? hull * (float)(off / half) : hull + (float)((off - half) * scaleY)));
        }
        double step = (bowM - sternM) / 60;
        Hull = outline.SelectMany((p, i) =>
        {
            var q = outline[(i + 1) % outline.Count];
            int pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(q.XM - p.XM) / step));
            return Enumerable.Range(0, pieces).Select(n => Map(p.XM + (q.XM - p.XM) * n / pieces, p.YM + (q.YM - p.YM) * n / pieces));
            // The picture's Y goes the other way, and with it the way round, which filling it minds.
        }).Reverse().ToArray();
        Fittings = view.Hull!.Fittings.Select(f => (Map(f.XM - f.LengthM / 2, f.YM + f.WidthM / 2), Map(f.XM + f.LengthM / 2, f.YM - f.WidthM / 2)))
            .Select(f => (Vector2.Min(f.Item1, f.Item2), Vector2.Max(f.Item1, f.Item2))).ToList();
    }

    /// <summary>Makes rooms longer on one axis of the picture, along the others that they are beside in the plan, as far as nothing stands in the way.</summary>
    /// <param name="spans">Whether the first room is the longer one of two that are beside each other.</param>
    static void Spread(float[] at, float[] half, float[] acrossAt, float[] acrossHalf, Func<int, int, bool> spans)
    {
        for (int i = 0; i < at.Length; i++)
        {
            float low = at[i] - half[i], high = at[i] + half[i], first = low, last = high, least = float.MinValue, most = float.MaxValue;
            for (int j = 0; j < at.Length; j++)
            {
                if (j == i)
                    continue;
                if (spans(i, j))
                    (first, last) = (MathF.Min(first, at[j] - half[j]), MathF.Max(last, at[j] + half[j]));
                if (MathF.Abs(acrossAt[i] - acrossAt[j]) >= acrossHalf[i] + acrossHalf[j] + Gap - 1)
                    continue;
                if (at[j] < at[i])
                    least = MathF.Max(least, at[j] + half[j] + Gap);
                else
                    most = MathF.Min(most, at[j] - half[j] - Gap);
            }
            (low, high) = (MathF.Min(low, MathF.Max(first, least)), MathF.Max(high, MathF.Min(last, most)));
            (at[i], half[i]) = ((low + high) / 2, (high - low) / 2);
        }
    }

    static int[] Rank(IEnumerable<int> order)
    {
        var list = order.ToArray();
        var rank = new int[list.Length];
        for (int i = 0; i < list.Length; i++)
            rank[list[i]] = i;
        return rank;
    }

    /// <summary>Whether a point is in the hull.</summary>
    public bool InHull(Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = Hull.Length - 1; i < Hull.Length; j = i++)
            if (Hull[i].Y > p.Y != Hull[j].Y > p.Y && p.X < (Hull[j].X - Hull[i].X) * (p.Y - Hull[i].Y) / (Hull[j].Y - Hull[i].Y) + Hull[i].X)
                inside = !inside;
        return inside;
    }

    /// <summary>Puts the rooms on one axis of the picture: near where they want to be, in their order, and apart where they are beside each other on it.</summary>
    /// <param name="rank">The place of each room in the order.</param>
    /// <param name="apart">Whether two rooms are at different places of the design on this axis. Others need not keep their order.</param>
    /// <param name="wanted">Where its middle would be, to scale.</param>
    /// <param name="beside">Whether two rooms are apart on this axis; if not they are on the other.</param>
    sealed class Axis(int[] rank, Func<int, int, bool> apart, float[] wanted, Func<int, int, bool> beside, float from, float to)
    {
        readonly int[] _order = Enumerable.Range(0, rank.Length).OrderBy(i => rank[i]).ToArray();

        /// <summary>The least between the middles of a room and a later one, or null when it does not matter.</summary>
        float? Apart(int a, int b, float[] half) => beside(a, b) ? half[a] + half[b] + Gap : apart(a, b) ? 0 : null;

        /// <summary>The first place that each room can have when none is before 0, and the room that keeps it from being further on.</summary>
        (float[] Places, int[] After) First(float[] half)
        {
            var places = new float[half.Length];
            var after = new int[half.Length];
            for (int n = 0; n < _order.Length; n++)
            {
                int room = _order[n];
                (places[room], after[room]) = (half[room], -1);
                for (int m = 0; m < n; m++)
                    if (Apart(_order[m], room, half) is { } apart && places[_order[m]] + apart > places[room])
                        (places[room], after[room]) = (places[_order[m]] + apart, _order[m]);
            }
            return (places, after);
        }

        float Need(float[] half) => First(half).Places.Zip(half).Max(p => p.First + p.Second);

        public bool Fits(float[] half) => Need(half) <= to - from;

        /// <summary>The rooms that make it as long as it is.</summary>
        public List<int> Longest(float[] half)
        {
            var (places, after) = First(half);
            var chain = new List<int>();
            for (int room = _order.MaxBy(i => places[i] + half[i]); room >= 0; room = after[room])
                chain.Insert(0, room);
            return chain;
        }

        /// <summary>The middles of the rooms. If they do not fit, all of them become smaller.</summary>
        public float[] Places(ref float[] half)
        {
            float shrink = MathF.Min(1, (to - from) / Need(half));
            var sizes = half;
            var first = First(sizes).Places;
            // The last place for each, with all after it still to come.
            float end = (to - from) / shrink;
            var last = new float[sizes.Length];
            for (int n = _order.Length - 1; n >= 0; n--)
            {
                int room = _order[n];
                last[room] = end - sizes[room];
                for (int m = n + 1; m < _order.Length; m++)
                    if (Apart(room, _order[m], sizes) is { } apart)
                        last[room] = MathF.Min(last[room], last[_order[m]] - apart);
            }
            // Pushed on from the one end, and from the other; half way between those they are as far apart, and none is favoured.
            float[] on = new float[sizes.Length], back = new float[sizes.Length];
            for (int n = 0; n < _order.Length; n++)
            {
                int room = _order[n];
                on[room] = MathF.Max(first[room], (wanted[room] - from) / shrink);
                for (int m = 0; m < n; m++)
                    if (Apart(_order[m], room, sizes) is { } apart)
                        on[room] = MathF.Max(on[room], on[_order[m]] + apart);
                on[room] = MathF.Min(on[room], last[room]);
            }
            for (int n = _order.Length - 1; n >= 0; n--)
            {
                int room = _order[n];
                back[room] = MathF.Min(last[room], (wanted[room] - from) / shrink);
                for (int m = n + 1; m < _order.Length; m++)
                    if (Apart(room, _order[m], sizes) is { } apart)
                        back[room] = MathF.Min(back[room], back[_order[m]] - apart);
                back[room] = MathF.Max(back[room], first[room]);
            }
            half = sizes.Select(h => h * shrink).ToArray();
            return on.Zip(back).Select(p => from + (p.First + p.Second) / 2 * shrink).ToArray();
        }
    }
}
