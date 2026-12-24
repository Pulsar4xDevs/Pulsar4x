using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>A group as the map shows it between two frames.</summary>
/// <param name="Index">Its place in <see cref="GroundClashView.Groups"/>.</param>
/// <param name="Frame">Its state at the last whole beat.</param>
/// <param name="Alpha">Below 1 while it comes onto the map or goes off it.</param>
public readonly record struct ShownGroup(int Index, GroundGroupFrame Frame, double XM, double YM, double FacingDeg, float Alpha);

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

    public GroundClashPlayer(GroundClashView clash) => Clash = clash;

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

    /// <summary>The state of a group at the last whole beat.</summary>
    public GroundGroupFrame State(int group) => Clash.Frames[(int)At][group];

    /// <summary>The groups on the map now.</summary>
    public List<ShownGroup> Shown()
    {
        var shown = new List<ShownGroup>();
        if (Clash.Frames.Count == 0)
            return shown;
        int frame = (int)At;
        double share = At - frame;
        var now = Clash.Frames[frame];
        var next = Clash.Frames[Math.Min(frame + 1, Clash.Beats)];
        for (int i = 0; i < now.Count; i++)
        {
            GroundGroupFrame a = now[i], b = next[i];
            if (a.OnMap)
                shown.Add(new ShownGroup(i, a, a.XM + (b.XM - a.XM) * share, a.YM + (b.YM - a.YM) * share, Turn(a.FacingDeg, b.FacingDeg, share), b.OnMap ? 1 : (float)(1 - share)));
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

    /// <summary>The log's rows: a heading for each beat with something in it, its lines and their hits.</summary>
    /// <param name="group">Only the lines about this group, or those done to it; -1 for all.</param>
    public List<GroundLogRow> Rows(int group = -1, bool onlyHits = false)
    {
        var rows = new List<GroundLogRow>();
        int beat = -1;
        for (int i = 0; i < Clash.Log.Count; i++)
        {
            var line = Clash.Log[i];
            if (group >= 0 && line.Group != group && line.Target != group || onlyHits && line.Hits.Count == 0)
                continue;
            if (line.Beat != beat)
                rows.Add(new GroundLogRow(beat = line.Beat, -1, -1));
            rows.Add(new GroundLogRow(beat, i, -1));
            rows.AddRange(Enumerable.Range(0, line.Hits.Count).Select(hit => new GroundLogRow(line.Beat, i, hit)));
        }
        return rows;
    }
}
