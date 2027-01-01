using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>A group as the map shows it between two frames.</summary>
/// <param name="Index">Its place in <see cref="GroundClashView.Groups"/>.</param>
/// <param name="Frame">Its state at the last whole beat, or when it was last seen.</param>
/// <param name="Alpha">Below 1 while it comes onto the map or goes off it.</param>
/// <param name="LastSeen">It is out of sight, and shown where it was last seen.</param>
public readonly record struct ShownGroup(int Index, GroundGroupFrame Frame, double XM, double YM, double FacingDeg, float Alpha, bool LastSeen = false);

/// <summary>A stretch of the map's edge that armies of a side have as their rear.</summary>
/// <param name="Edge">0 is west, 1 east, 2 south and 3 north.</param>
public readonly record struct GroundHomeBand(int Side, int Edge, (double XM, double YM) From, (double XM, double YM) To, string Text);

/// <summary>A row of the playback's log: the heading of a beat (no line), a line, or a hit of a line.</summary>
public readonly record struct GroundLogRow(int Beat, int Line, int Hit);

/// <summary>
/// The playhead of a clash's playback (<see cref="GroundClashView"/>), and what is on the map under it. It only reads the snapshot: on a
/// whole beat it shows that frame exactly, and between two it moves the groups from the one to the other.
/// </summary>
public sealed class GroundClashPlayer
{
    public GroundClashView Clash { get; }

    /// <summary>In beats since the start: 0 is the start, and <see cref="GroundClashView.Beats"/> the end.</summary>
    public double At { get; private set; }
    public bool Playing { get; private set; }
    public double BeatsPerSecond { get; set; } = 1;

    /// <summary>The side whose eyes the clash is seen with: of the other, only what this one had spotted. Null shows all units.</summary>
    public int? SeenBy { get; set; }

    /// <summary>By frame and group, the last frame up to then in which the enemy knew where the group was, or found it in the beat before, or -1.</summary>
    readonly int[][] _lastSpotted;

    /// <summary>By group, for a sandworm the places that it went through, by when it was there in beats; null for everybody else. Between two frames it can come up somewhere and go down again.</summary>
    readonly List<(double At, Vector2 PlaceM)>?[] _ways;

    public GroundClashPlayer(GroundClashView clash)
    {
        Clash = clash;
        _ways = clash.Groups.Select((g, i) => g.Beast == null ? null
            : clash.Frames.Select((f, beat) => (At: (double)beat, Frame: f[i])).Where(f => f.Frame.OnMap).Select(f => (f.At, PlaceM: new Vector2((float)f.Frame.XM, (float)f.Frame.YM)))
                .Concat(g.Beast.Way.Select(p => (p.At, PlaceM: new Vector2((float)p.XM, (float)p.YM))))
                .Concat(clash.Breaches.Where(b => b.Group == i).SelectMany(b => new[] { b.From, Math.Min(b.To, clash.Beats) }.Select(at => (At: at, PlaceM: new Vector2((float)b.XM, (float)b.YM)))))
                .OrderBy(p => p.At).ToList()).ToArray();
        // A clash can have more groups in its frames than it describes.
        Array.Resize(ref _ways, Math.Max(_ways.Length, clash.Frames.Select(f => f.Count).DefaultIfEmpty(0).Max()));
        _lastSpotted = new int[clash.Frames.Count][];
        for (int frame = 0; frame < _lastSpotted.Length; frame++)
            _lastSpotted[frame] = clash.Frames[frame].Select((g, i) => g.Spotted || g.FoundAt != null ? frame : frame > 0 ? _lastSpotted[frame - 1][i] : -1).ToArray();
    }

    /// <summary>The beat whose fire and events are shown.</summary>
    public int Beat => Math.Clamp((int)At, 0, Math.Max(0, Clash.Beats - 1));

    public bool AtEnd => At >= Clash.Beats;

    /// <summary>Time into the clash, such as 1:25.</summary>
    public string Clock => TimeText(At);

    public string TimeText(double beats)
    {
        var time = TimeSpan.FromMinutes(Math.Floor(beats * Clash.BeatMinutes + 1e-6));
        return $"{(int)time.TotalHours}:{time.Minutes:00}";
    }

    /// <summary>Plays on, from the start again when it is at the end.</summary>
    public void Play()
    {
        if (AtEnd)
            At = 0;
        Playing = Clash.Beats > 0;
    }

    public void Pause() => Playing = false;

    public void Seek(double at)
    {
        At = Math.Clamp(at, 0, Clash.Beats);
        Playing = false;
    }

    /// <summary>To the next whole beat, or back to the one before.</summary>
    public void Step(int direction) => Seek(direction > 0 ? Math.Floor(At + 1e-6) + 1 : Math.Ceiling(At - 1e-6) - 1);

    public void Advance(double seconds)
    {
        if (!Playing)
            return;
        At = Math.Min(Clash.Beats, At + seconds * BeatsPerSecond);
        Playing = !AtEnd;
    }

    /// <summary>An enemy of the side that looks on: its secrets are not shown.</summary>
    public bool IsEnemy(int group) => SeenBy is { } side && Clash.Groups[group].Side != side;

    /// <summary>
    /// How many soldiers sit in a group's vehicles, without those who get out in this beat, as far as the side that looks on can know: nobody sees
    /// into the enemy's.
    /// </summary>
    public int Passengers(int group) => IsEnemy(group) ? 0 : Clash.Frames[(int)Math.Ceiling(At)][group].Passengers;

    /// <summary>
    /// The frame a group is shown as under the playhead: the beat's first, or for an enemy out of sight the one it was last seen in. Null for an
    /// enemy that had not been seen yet. One spotted during the beat is seen from its start, or it would be fired at before it is there, but one that
    /// its own fire gives away only from then on.
    /// </summary>
    (int Frame, bool InSight)? Known(int group)
    {
        int frame = (int)At;
        if (!IsEnemy(group) || !Hidden(group, frame))
            return (frame, true);
        int seen = _lastSpotted[frame][group];
        return seen < 0 ? null : (seen, false);
    }

    /// <summary>The time at which a sandworm lies on the sand, when that is now; null when it does not.</summary>
    public GroundBreachView? Breach(int group, double at) => Clash.Breaches.FirstOrDefault(b => b.Group == group && at >= b.From && at < b.To);

    /// <summary>Where a sandworm is at some moment.</summary>
    public Vector2 WormAt(int group, double at)
    {
        var way = _ways[group]!;
        int next = way.FindIndex(p => p.At > at);
        if (next <= 0)
            return next < 0 ? way[^1].PlaceM : way[0].PlaceM;
        var (from, to) = (way[next - 1], way[next]);
        return Vector2.Lerp(from.PlaceM, to.PlaceM, (float)((at - from.At) / (to.At - from.At)));
    }

    /// <summary>The body of a sandworm as it lies along the way that it came: the places at these distances behind its head, which are in order. Before its way begins it lies straight.</summary>
    public Vector2[] WormLies(int group, double at, IReadOnlyList<double> behindM)
    {
        var way = _ways[group]!;
        var head = WormAt(group, at);
        var back = -Ahead(group, at);
        var lies = new Vector2[behindM.Count];
        int knot = way.FindLastIndex(p => p.At < at);
        double gone = 0;
        for (int i = 0; i < lies.Length; i++)
        {
            while (knot >= 0 && gone + Vector2.Distance(head, way[knot].PlaceM) is var there && there < behindM[i])
            {
                if (there > gone)
                    back = Vector2.Normalize(way[knot].PlaceM - head);
                (head, gone) = (way[knot].PlaceM, there);
                knot--;
            }
            var to = knot >= 0 && Vector2.Distance(head, way[knot].PlaceM) > 1e-3f ? Vector2.Normalize(way[knot].PlaceM - head) : back;
            lies[i] = head + to * (float)(behindM[i] - gone);
        }
        return lies;
    }

    /// <summary>The way a sandworm last went, of length 1.</summary>
    public Vector2 Ahead(int group, double at)
    {
        var way = _ways[group]!;
        var now = WormAt(group, at);
        for (int i = way.FindLastIndex(p => p.At < at); i >= 0; i--)
            if (Vector2.Distance(now, way[i].PlaceM) > 1)
                return Vector2.Normalize(now - way[i].PlaceM);
        double facing = Clash.Frames[0][group].FacingDeg * Math.PI / 180;
        return new Vector2((float)Math.Cos(facing), (float)Math.Sin(facing));
    }

    /// <summary>A sandworm goes under the sand at a moment.</summary>
    public bool Burrows(int group, double at)
        => _ways[group] is { Count: > 0 } way && at >= way[0].At && at <= way[^1].At && Breach(group, at) == null && (Clash.Frames[(int)at][group].Buried || Clash.Frames[Math.Min((int)at + 1, Clash.Beats)][group].Buried);

    /// <summary>The dust over the sandworms that are on their way under the sand, where each puff of it rose, and how old that is, 0 to 1. Everybody sees it, whoever they look on with.</summary>
    public IEnumerable<((double XM, double YM) At, float Age)> Wormsign()
    {
        const double every = 0.02, lasts = 0.9;
        for (int group = 0; group < _ways.Length; group++)
            if (_ways[group] != null)
                for (double at = Math.Floor(At / every) * every; at > Math.Max(0, At - lasts); at -= every)
                    if (Burrows(group, at) && WormAt(group, at) is var place && Vector2.Distance(place, WormAt(group, at - every / 2)) > 0.5f)
                        yield return ((place.X, place.Y), (float)((At - at) / lasts));
    }

    /// <summary>An enemy that nobody sees in a beat, or not yet where the playhead is in it. A sandworm is seen for as long as it is out of the sand.</summary>
    public bool Hidden(int group, int beat)
        => IsEnemy(group) && (_ways[group] != null && Burrows(group, At) || _ways[group] == null || Breach(group, At) == null) && !Clash.Frames[beat][group].Spotted
            && (beat >= Clash.Beats || Clash.Frames[beat + 1][group] is var next && (next.FoundAt is { } found ? At - beat < found : !next.Spotted));

    /// <summary>The state of a group at the last whole beat, or when it was last seen; null when it had not been seen yet.</summary>
    public GroundGroupFrame? State(int group) => Known(group) is { } known ? Clash.Frames[known.Frame][group] : null;

    /// <summary>Whether a group goes forwards or back in the beat under the playhead, or did when it was last seen.</summary>
    public GroundMotion Motion(int group)
    {
        int frame = (int)At;
        return Known(group) is not { } known ? GroundMotion.None
            : Clash.Frames[known.InSight ? Math.Min(frame + 1, Clash.Beats) : known.Frame][group].Motion;
    }

    /// <summary>
    /// The way a group has come in the last beats, up to where it is shown now: the end of each stretch, and what it was doing on it. An enemy's
    /// is only that of the beats in which it was in sight.
    /// </summary>
    public List<(double XM, double YM, GroundMotion Motion)> Trail(ShownGroup shown, int beats = 6)
    {
        var trail = new List<(double, double, GroundMotion)>(beats + 2);
        if (shown.LastSeen)
            return trail;
        // A sandworm's goes round the rocks, and its enemies have only its dust.
        if (_ways[shown.Index] is { } way)
        {
            if (!IsEnemy(shown.Index))
                trail.AddRange(way.Where(p => p.At >= At - beats && p.At < At).Select(p => ((double)p.PlaceM.X, (double)p.PlaceM.Y, GroundMotion.Advancing)).Append((shown.XM, shown.YM, GroundMotion.Advancing)));
            return trail;
        }
        for (int frame = Math.Max(0, (int)At - beats); frame <= (int)At; frame++)
        {
            var g = Clash.Frames[frame][shown.Index];
            if (g.OnMap && (g.Spotted || !IsEnemy(shown.Index)))
                trail.Add((g.XM, g.YM, g.Motion));
            else
                trail.Clear();
        }
        if (trail.Count > 0)
            trail.Add((shown.XM, shown.YM, Motion(shown.Index)));
        return trail;
    }

    /// <summary>The groups on the map now.</summary>
    public List<ShownGroup> Shown()
    {
        var shown = new List<ShownGroup>(Clash.Groups.Count);
        if (Clash.Frames.Count == 0)
            return shown;
        int frame = (int)At;
        double share = At - frame;
        var now = Clash.Frames[frame];
        var next = Clash.Frames[Math.Min(frame + 1, Clash.Beats)];
        for (int i = 0; i < now.Count; i++)
        {
            if (Known(i) is not { } known)
                continue;
            GroundGroupFrame a = now[i], b = next[i];
            if (known.InSight && a.OnMap && _ways[i] != null)
            {
                var (place, ahead) = (WormAt(i, At), Ahead(i, At));
                shown.Add(new ShownGroup(i, a, place.X, place.Y, Math.Atan2(ahead.Y, ahead.X) * 180 / Math.PI, b.OnMap ? 1 : (float)(1 - share)));
            }
            else if (!known.InSight)
            {
                var last = Clash.Frames[known.Frame][i];
                if (last.OnMap)
                    shown.Add(new ShownGroup(i, last, last.XM, last.YM, last.FacingDeg, 0.4f, true));
            }
            else if (a.OnMap)
                shown.Add(new ShownGroup(i, a, a.XM + (b.XM - a.XM) * share, a.YM + (b.YM - a.YM) * share, Turn(a.FacingDeg, b.FacingDeg, share), b.OnMap ? 1 : (float)(1 - share)));
            // Those who get out of a transport come out from where it is, and are all there soon.
            else if (b.OnMap && share > 0 && a.RidesIn >= 0)
                shown.Add(new ShownGroup(i, a, a.XM + (b.XM - a.XM) * share, a.YM + (b.YM - a.YM) * share, b.FacingDeg, (float)Math.Min(1, 3 * share)));
            else if (b.OnMap && share > 0)
                shown.Add(new ShownGroup(i, a, b.XM, b.YM, b.FacingDeg, (float)share));
        }
        return shown;
    }

    /// <summary>Between two directions the short way round.</summary>
    internal static double Turn(double from, double to, double share)
    {
        double by = ((to - from) % 360 + 540) % 360 - 180;
        return from + by * share;
    }

    /// <summary>Moves symbols that lie on one another apart, until each has a box of this size to itself or nearly so.</summary>
    internal static void Spread(Vector2[] symbols, Vector2 box)
    {
        for (int pass = 0; pass < 24; pass++)
        {
            bool moved = false;
            for (int i = 0; i < symbols.Length; i++)
                for (int j = i + 1; j < symbols.Length; j++)
                {
                    Vector2 between = symbols[j] - symbols[i], over = box - Vector2.Abs(between);
                    if (over.X <= 0.5f || over.Y <= 0.5f)
                        continue;
                    // The shorter way out; of two in the same place the later goes down.
                    var by = over.X < over.Y ? new Vector2(between.X < 0 ? -over.X : over.X, 0) : new Vector2(0, between.Y < 0 ? -over.Y : over.Y);
                    symbols[i] -= by / 2;
                    symbols[j] += by / 2;
                    moved = true;
                }
            if (!moved)
                return;
        }
    }

    /// <summary>
    /// The stretches of the map's edge where each side came from and falls back to, with the names of its armies there. Those of one side that came
    /// by the same way share one.
    /// </summary>
    public static List<GroundHomeBand> HomeBands(GroundClashView clash)
    {
        const double halfM = 700;
        double length = clash.Map.LengthM, width = clash.Map.WidthM;
        var bands = new List<GroundHomeBand>();
        foreach (var place in clash.Homes.GroupBy(h => (h.Side, X: Math.Round(h.XM / halfM), Y: Math.Round(h.YM / halfM))))
        {
            var (x, y) = (place.Average(h => h.XM), place.Average(h => h.YM));
            double[] off = { x, length - x, y, width - y };
            int edge = Array.IndexOf(off, off.Min());
            bool upright = edge < 2;
            bands.Add(new GroundHomeBand(place.Key.Side, edge,
                upright ? (edge == 0 ? 0 : length, Math.Min(width, y + halfM)) : (Math.Max(0, x - halfM), edge == 2 ? 0 : width),
                upright ? (edge == 0 ? 0 : length, Math.Max(0, y - halfM)) : (Math.Min(length, x + halfM), edge == 2 ? 0 : width),
                string.Join(", ", place.Select(h => h.Army).Distinct()) + ": home edge"));
        }
        return bands;
    }

    /// <summary>An enemy that is out of sight in a beat, all of it.</summary>
    public bool Unseen(int group, int beat) => IsEnemy(group) && !Clash.Breaches.Any(b => b.Group == group && b.From < beat + 1 && b.To > beat) && !Clash.Frames[beat][group].Spotted && !Clash.Frames[beat + 1][group].Spotted && Clash.Frames[beat + 1][group].FoundAt == null;

    /// <summary>What the log says in a line, or null when the side that looks on knows nothing of it.</summary>
    public string? LineText(GroundLogLine line)
    {
        if (line.Group < 0 || !Unseen(line.Group, line.Beat))
            return line.Text;
        return line.Target < 0 || IsEnemy(line.Target) ? null
            : $"An unseen enemy fires at {Clash.Groups[line.Target].Name}: {(line.Hits.Count == 0 ? "no hits." : line.Hits.Count == 1 ? "1 hit." : $"{line.Hits.Count} hits.")}";
    }

    /// <summary>The log's rows: a heading for each beat with something in it, its lines and their hits.</summary>
    /// <param name="group">Only the lines about this group, or those done to it; -1 for all.</param>
    public List<GroundLogRow> Rows(int group = -1, bool onlyHits = false)
    {
        var rows = new List<GroundLogRow>();
        int beat = -1;
        for (int i = 0; i < Clash.Log.Count; i++)
        {
            var line = Clash.Log[i];
            if (group >= 0 && line.Group != group && line.Target != group || onlyHits && line.Hits.Count == 0 || LineText(line) == null)
                continue;
            if (line.Beat != beat)
                rows.Add(new GroundLogRow(beat = line.Beat, -1, -1));
            rows.Add(new GroundLogRow(beat, i, -1));
            rows.AddRange(Enumerable.Range(0, line.Hits.Count).Select(hit => new GroundLogRow(line.Beat, i, hit)));
        }
        return rows;
    }
}
