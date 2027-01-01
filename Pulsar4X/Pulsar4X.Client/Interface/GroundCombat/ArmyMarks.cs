using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client;

/// <summary>
/// The icons of armies on a map, the same on the globe and on the flat map. An army stands over its place, with a stem down to it. What it is
/// about is a round badge: under the place that it goes to, or at the corner of its own icon when it stays where it is. Those that share a place are
/// put one over the other, their badges side by side.
/// </summary>
internal sealed class ArmyMarks
{
    const float IconScale = 0.75f, BadgeRadius = 9, StemPx = 18, SamePlacePx = 14;
    static readonly Vector2 _half = GroundSymbols.Half * IconScale;

    readonly record struct Mark(ArmyTrack Track, Vector2 Place, Vector2 Centre);

    readonly List<Mark> _armies = new(), _goals = new();
    readonly List<Vector2> _line = new();

    public static Vector4 Side(bool yours) => GroundSymbols.Side(yours ? 0 : 1, 0);

    public static string MissionName(GroundMission mission) => mission switch
    {
        GroundMission.March => "On the march",
        GroundMission.Attack => "Attack",
        GroundMission.Defend => "Defend",
        GroundMission.Garrison => "Garrison",
        GroundMission.Assault => "Assault on a colony",
        GroundMission.Battle => "In battle",
        GroundMission.Withdraw => "Withdraw",
        _ => "Muster",
    };

    public static Vector4 MissionColour(GroundMission mission) => mission switch
    {
        GroundMission.Attack or GroundMission.Assault => Kit.Danger,
        GroundMission.Battle => Kit.Warning,
        GroundMission.Defend or GroundMission.Garrison => Kit.Success,
        GroundMission.Withdraw => Kit.Text,
        GroundMission.Muster => Kit.Violet,
        _ => Kit.Teal,
    };

    /// <summary>Whether an army is a garrison, and where, or in the field.</summary>
    public static void StationPill(GroundArmyView army)
    {
        Kit.SameLineIfFits(Kit.Measure(army.Station, Kit.SmallPx).X + 24, 6);
        Kit.Pill(army.Station, army.GarrisonId >= 0 ? Kit.Success : Kit.Muted);
        Kit.Tip("An army that stands at a colony of yours, or fights a battle there, is its garrison: it counts for control over a colony that you have taken. One on the march is not.");
    }

    /// <summary>An army in words, for the pointer over it.</summary>
    public static string Tip(ArmyTrack track)
        => $"{track.Army.Name}\n{track.Army.Station}\n{MissionName(track.Army.Mission)}: it {(track.Army.BattleId >= 0 ? "is " : "")}{track.Army.Doing}.\n{(track.Army.Going.Length > 0 ? track.Army.Going + "\n" : "")}{track.Army.Fit} of {track.Army.Strength} fit";

    /// <summary>The name beside an icon, and how long the army or flotilla is still busy with going aboard or ashore.</summary>
    internal static string Label(GroundArmyView army) => army.BoardingEnds == null ? army.Name : $"{army.Name} ({army.Ferry})";

    public void Clear()
    {
        _armies.Clear();
        _goals.Clear();
    }

    static int Before(List<Mark> marks, Vector2 place)
    {
        int count = 0;
        foreach (var mark in marks)
            if (Math.Abs(mark.Place.X - place.X) < SamePlacePx && Math.Abs(mark.Place.Y - place.Y) < SamePlacePx)
                count++;
        return count;
    }

    public void AddArmy(ArmyTrack track, Vector2 place)
        => _armies.Add(new Mark(track, place, place - new Vector2(0, StemPx + Before(_armies, place) * (2 * _half.Y + 4))));

    public void AddGoal(ArmyTrack track, Vector2 place)
        => _goals.Add(new Mark(track, place, place + new Vector2(Before(_goals, place) * (2 * BadgeRadius + 3), StemPx)));

    /// <summary>A line that is still being put together, on the screen.</summary>
    public void LineTo(Vector2 at) => _line.Add(at);

    public bool LineBegun => _line.Count > 0;

    /// <summary>Draws the line put together so far, with arrowheads the way it goes, and begins another.</summary>
    public void EndLine(ImDrawListPtr dl, ArmyTrack track, float alpha, bool picked = false)
    {
        var colour = Side(track.Army.Yours);
        uint rim = Kit.U32(new Vector4(0, 0, 0, 0.6f * alpha)), ink = Kit.U32(Kit.Alpha(colour, alpha * 0.95f));
        float width = picked ? 3 : 2;
        if (_line.Count > 1 && !track.Planned)
            for (int casing = 1; casing >= 0; casing--)
            {
                foreach (var point in _line)
                    dl.PathLineTo(point);
                dl.PathStroke(casing == 1 ? rim : ink, ImDrawFlags.None, casing == 1 ? width + 2.5f : width);
            }
        const float dash = 6, every = 60;
        Vector2 min = dl.GetClipRectMin(), max = dl.GetClipRectMax();
        float gone = 0;
        for (int i = 1; i < _line.Count; i++)
        {
            Vector2 from = _line[i - 1], to = _line[i];
            float length = Vector2.Distance(from, to);
            if (length < 1e-3f)
                continue;
            // Near the ground most of a way is far off the screen, and long.
            if (Math.Max(from.X, to.X) < min.X || Math.Min(from.X, to.X) > max.X || Math.Max(from.Y, to.Y) < min.Y || Math.Min(from.Y, to.Y) > max.Y)
            {
                gone += length;
                continue;
            }
            var way = (to - from) / length;
            // The next dash or arrowhead, counted along the whole line.
            float step = track.Planned ? 2 * dash : every;
            for (float at = MathF.Ceiling(gone / step) * step - gone; at < length; at += step)
            {
                var point = from + way * at;
                if (track.Planned)
                {
                    var end = from + way * MathF.Min(length, at + dash);
                    dl.AddLine(point - way, end + way, rim, width + 2.5f);
                    dl.AddLine(point, end, ink, width);
                }
                else if (gone + at > 0)
                {
                    var across = new Vector2(-way.Y, way.X);
                    dl.AddTriangleFilled(point + way * 6, point + across * 5, point - across * 5, rim);
                    dl.AddTriangleFilled(point + way * 4.5f, point + across * 3.5f, point - across * 3.5f, ink);
                }
            }
            gone += length;
        }
        _line.Clear();
    }

    /// <summary>Draws the icons, and tells which army the pointer is over.</summary>
    /// <param name="pointer">Null when it is elsewhere.</param>
    /// <param name="picked">The id of the army that is framed, or -1.</param>
    public ArmyTrack? Draw(ImDrawListPtr dl, float alpha, Vector2? pointer, int picked = -1, bool names = false)
    {
        ArmyTrack? over = null;
        uint rim = Kit.U32(new Vector4(0, 0, 0, 0.7f * alpha));
        foreach (var goal in _goals)
        {
            uint ink = Kit.U32(Kit.Alpha(Side(goal.Track.Army.Yours), alpha));
            // One that has yet to muster is not there for anything so far.
            if (!goal.Track.Planned)
                dl.AddLine(goal.Place, goal.Centre, ink, 1.5f);
            else
            {
                dl.AddCircle(goal.Place, 6, rim, 16, 4);
                dl.AddCircle(goal.Place, 6, ink, 16, 1.5f);
            }
            dl.AddCircleFilled(goal.Place, 3.5f, rim, 12);
            dl.AddCircleFilled(goal.Place, 2.5f, ink, 12);
            if (!goal.Track.Planned)
                Badge(dl, goal.Centre, goal.Track.Army.Mission, alpha, goal.Track.Army.Id == picked);
            if (pointer is { } at && Vector2.Distance(at, goal.Track.Planned ? goal.Place : goal.Centre) < BadgeRadius + 1)
                over = goal.Track;
        }
        foreach (var mark in _armies)
        {
            var army = mark.Track.Army;
            var colour = Side(army.Yours);
            uint ink = Kit.U32(Kit.Alpha(colour, alpha));
            dl.AddLine(mark.Place, mark.Centre + new Vector2(0, _half.Y), ink, 1.5f);
            dl.AddCircleFilled(mark.Place, 3, rim, 12);
            dl.AddCircleFilled(mark.Place, 2, ink, 12);
        }
        foreach (var mark in _armies)
        {
            var army = mark.Track.Army;
            dl.AddRectFilled(mark.Centre - _half - new Vector2(2), mark.Centre + _half + new Vector2(2), rim, 2);
            GroundSymbols.Draw(dl, mark.Centre, army.Sandworm ? GroundUnitKind.Sandworm : GroundUnitKind.Infantry, Side(army.Yours), alpha, IconScale);
            if (army.Id == picked)
                dl.AddRect(mark.Centre - _half - new Vector2(3), mark.Centre + _half + new Vector2(3), Kit.U32(Kit.Alpha(Kit.Text, alpha)), 3, ImDrawFlags.None, 1.5f);
            bool stays = !army.Marching;
            var corner = mark.Centre + new Vector2(_half.X + BadgeRadius + 1, 0);
            if (stays)
                Badge(dl, corner, army.Mission, alpha, false);
            // The hours that are left are worth telling also where there is no room for all names.
            if (names || army.BoardingEnds != null)
            {
                var text = mark.Centre + new Vector2(_half.X + (stays ? 2 * BadgeRadius + 5 : 5), -7);
                string name = Label(army);
                dl.AddText(Styles.MediumFont, Kit.SmallPx, text + Vector2.One, rim, name);
                dl.AddText(Styles.MediumFont, Kit.SmallPx, text, Kit.U32(Kit.Alpha(Kit.Text, alpha)), name);
            }
            if (pointer is { } at && (Math.Abs(at.X - mark.Centre.X) < _half.X + 2 && Math.Abs(at.Y - mark.Centre.Y) < _half.Y + 2 || stays && Vector2.Distance(at, corner) < BadgeRadius + 1))
                over = mark.Track;
        }
        return over;
    }

    /// <summary>What an army is about: a dark disc with a ring and a sign in the colour of the mission.</summary>
    public static void Badge(ImDrawListPtr dl, Vector2 c, GroundMission mission, float alpha, bool picked)
    {
        uint ink = Kit.U32(Kit.Alpha(MissionColour(mission), alpha));
        dl.AddCircleFilled(c, BadgeRadius + 1.5f, Kit.U32(new Vector4(0, 0, 0, 0.7f * alpha)), 20);
        dl.AddCircleFilled(c, BadgeRadius, Kit.U32(Kit.Alpha(Kit.Canvas, alpha)), 20);
        dl.AddCircle(c, BadgeRadius, picked ? Kit.U32(Kit.Alpha(Kit.Text, alpha)) : ink, 20, 1.8f);
        switch (mission)
        {
            case GroundMission.Attack:
                // A gun sight.
                dl.AddCircle(c, 3.4f, ink, 14, 1.4f);
                for (int i = 0; i < 4; i++)
                {
                    var way = i switch { 0 => new Vector2(1, 0), 1 => new Vector2(-1, 0), 2 => new Vector2(0, 1), _ => new Vector2(0, -1) };
                    dl.AddLine(c + way * 2, c + way * 6.2f, ink, 1.4f);
                }
                break;
            case GroundMission.Battle:
                // Crossed swords.
                for (int side = -1; side <= 1; side += 2)
                {
                    dl.AddLine(c + new Vector2(-4.5f * side, 4.5f), c + new Vector2(4.5f * side, -4.5f), ink, 1.6f);
                    dl.AddLine(c + new Vector2(-4.6f * side, 1.2f), c + new Vector2(-1.2f * side, 4.6f), ink, 1.4f);
                }
                break;
            default:
                Kit.DrawGlyph(dl, mission switch
                {
                    GroundMission.Assault => Kit.Glyph.Bolt,
                    GroundMission.Defend => Kit.Glyph.Shield,
                    GroundMission.Garrison => Kit.Glyph.Flag,
                    GroundMission.Withdraw => Kit.Glyph.ChevronLeft,
                    GroundMission.Muster => Kit.Glyph.Clock,
                    _ => Kit.Glyph.ChevronRight,
                }, c, 11, ink);
                break;
        }
    }
}
