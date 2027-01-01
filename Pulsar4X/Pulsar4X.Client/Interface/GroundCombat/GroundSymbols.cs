using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>The map symbols of ground groups, after the NATO ones: a frame in the side's colour with a mark for the kind of group.</summary>
internal static class GroundSymbols
{
    public static readonly Vector2 Half = new(15, 10);

    /// <summary>One's own side is blue and the other red; for one who only looks on, the first side is blue.</summary>
    public static Vector4 Side(int side, int? yours) => side == (yours ?? 0) ? new Vector4(0.45f, 0.72f, 1f, 1f) : new Vector4(1f, 0.45f, 0.42f, 1f);

    public static string KindName(GroundUnitKind kind) => kind switch
    {
        GroundUnitKind.Infantry => "infantry",
        GroundUnitKind.PowerArmour => "power armour",
        GroundUnitKind.Armour => "armour",
        GroundUnitKind.AntiTank => "anti-tank",
        GroundUnitKind.Artillery => "artillery",
        GroundUnitKind.Carrier => "armoured troop carriers",
        GroundUnitKind.TroopTruck => "troop trucks",
        GroundUnitKind.AntiAir => "anti-aircraft",
        GroundUnitKind.Sandworm => "sandworm",
        _ => "supply",
    };

    /// <summary>With what it is on water, which says more of a vessel or a hovercraft than its guns do.</summary>
    public static string KindName(GroundGroupView group) => group.Afloat switch { GroundAfloat.Vessel => "vessels", GroundAfloat.Hovercraft => "hovercraft", GroundAfloat.Swims => KindName(group.Kind) + " that swim", _ => KindName(group.Kind) };

    public static string RoleName(GroundAirRole role) => role switch { GroundAirRole.Fighter => "fighters", GroundAirRole.Recon => "scouts", _ => "ground attack" };

    public static string BandName(GroundAirBand band) => band switch { GroundAirBand.Low => "low", GroundAirBand.Medium => "at medium height", _ => "high" };

    /// <param name="afloat">A vessel has an anchor in place of the mark of its kind, and what goes over land and water waves under that.</param>
    public static void Draw(ImDrawListPtr dl, Vector2 c, GroundUnitKind kind, Vector4 colour, float alpha, float scale = 1, GroundAfloat afloat = GroundAfloat.No)
    {
        var half = Half * scale;
        Vector2 min = c - half, max = c + half;
        uint line = Kit.U32(Kit.Alpha(colour, alpha));
        dl.AddRectFilled(min, max, Kit.U32(new Vector4(colour.X * 0.22f, colour.Y * 0.22f, colour.Z * 0.22f, 0.85f * alpha)));
        dl.AddRect(min, max, line, 0, ImDrawFlags.None, 1.8f * scale);
        if (afloat == GroundAfloat.Vessel)
        {
            Vector2 At(float x, float y) => c + half.Y * new Vector2(x, y);
            dl.AddCircle(At(0, -0.58f), 0.17f * half.Y, line, 10, 1.4f * scale);
            dl.AddLine(At(0, -0.4f), At(0, 0.72f), line, 1.7f * scale);
            dl.AddLine(At(-0.38f, -0.2f), At(0.38f, -0.2f), line, 1.5f * scale);
            dl.AddBezierQuadratic(At(-0.72f, 0.18f), At(-0.6f, 0.76f), At(0, 0.74f), line, 1.7f * scale, 10);
            dl.AddBezierQuadratic(At(0.72f, 0.18f), At(0.6f, 0.76f), At(0, 0.74f), line, 1.7f * scale, 10);
            return;
        }
        if (afloat != GroundAfloat.No)
            for (int i = 0; i < 4; i++)
            {
                float each = (max.X - min.X) / 4, x = min.X + i * each, y = max.Y + 3 * scale;
                dl.AddBezierQuadratic(new(x, y), new(x + each / 2, y + (i % 2 == 0 ? 4 : -4) * scale), new(x + each, y), line, 1.4f * scale, 8);
            }
        switch (kind)
        {
            case GroundUnitKind.Infantry:
                dl.AddLine(min, max, line, 1.5f * scale);
                dl.AddLine(new Vector2(min.X, max.Y), new Vector2(max.X, min.Y), line, 1.5f * scale);
                break;
            // The cross of infantry, in a suit.
            case GroundUnitKind.PowerArmour:
                dl.AddLine(min, max, line, 1.5f * scale);
                dl.AddLine(new Vector2(min.X, max.Y), new Vector2(max.X, min.Y), line, 1.5f * scale);
                dl.AddRect(c - 0.5f * half, c + 0.5f * half, line, 0, ImDrawFlags.None, 1.8f * scale);
                break;
            case GroundUnitKind.Armour:
                dl.AddEllipse(c, half * new Vector2(0.62f, 0.5f), line, 0, 24, 1.8f * scale);
                break;
            case GroundUnitKind.AntiTank:
                dl.AddLine(new Vector2(min.X, max.Y), new Vector2(c.X, min.Y), line, 1.5f * scale);
                dl.AddLine(new Vector2(c.X, min.Y), max, line, 1.5f * scale);
                break;
            case GroundUnitKind.Artillery:
                dl.AddCircleFilled(c, half.Y * 0.42f, line, 16);
                break;
            case GroundUnitKind.Carrier:
                dl.AddLine(min, max, line, 1.2f * scale);
                dl.AddLine(new Vector2(min.X, max.Y), new Vector2(max.X, min.Y), line, 1.2f * scale);
                dl.AddEllipse(c, half * new Vector2(0.62f, 0.5f), line, 0, 24, 1.8f * scale);
                break;
            case GroundUnitKind.TroopTruck:
                dl.AddLine(min, max, line, 1.2f * scale);
                dl.AddLine(new Vector2(min.X, max.Y), new Vector2(max.X, min.Y), line, 1.2f * scale);
                dl.AddLine(new Vector2(c.X, min.Y), new Vector2(c.X, max.Y), line, 1.5f * scale);
                break;
            case GroundUnitKind.Supply:
                dl.AddLine(new Vector2(min.X, c.Y + half.Y * 0.4f), new Vector2(max.X, c.Y + half.Y * 0.4f), line, 1.5f * scale);
                break;
            // A dome over what it guards.
            case GroundUnitKind.AntiAir:
                dl.AddBezierQuadratic(new Vector2(min.X, max.Y), new Vector2(c.X, min.Y - half.Y * 0.6f), max, line, 1.8f * scale, 20);
                break;
            // A body that winds, with an open mouth.
            case GroundUnitKind.Sandworm:
                for (int i = 0; i < 2; i++)
                {
                    float x = c.X + (i - 0.9f) * 0.62f * half.X;
                    dl.AddBezierQuadratic(new Vector2(x, c.Y), new Vector2(x + 0.31f * half.X, c.Y + (i == 0 ? -1.1f : 1.1f) * half.Y), new Vector2(x + 0.62f * half.X, c.Y), line, 2.4f * scale, 10);
                }
                dl.AddCircle(new Vector2(c.X + 0.68f * half.X, c.Y), 0.26f * half.Y, line, 10, 1.6f * scale);
                break;
        }
    }

    /// <summary>An aircraft that flies to a point on the screen: a dart in its side's colour, with a bar across it for a fighter, and in a ring for a scout.</summary>
    /// <param name="way">Its direction on the screen, of length 1.</param>
    public static void DrawAircraft(ImDrawListPtr dl, Vector2 c, Vector2 way, Vector4 colour, GroundAirRole role)
    {
        var across = new Vector2(-way.Y, way.X);
        if (role == GroundAirRole.Fighter)
            dl.AddLine(c + across * 12, c - across * 12, Kit.U32(colour), 2.5f);
        else if (role == GroundAirRole.Recon)
            dl.AddCircle(c, 15, Kit.U32(colour), 24, 1.5f);
        Vector2 nose = c + way * 11, left = c - way * 8 + across * 9, right = c - way * 8 - across * 9, tail = c - way * 3;
        dl.AddTriangleFilled(nose, left, tail, Kit.U32(colour));
        dl.AddTriangleFilled(nose, tail, right, Kit.U32(colour));
        dl.AddLine(nose, left, Kit.U32(new Vector4(0, 0, 0, 0.8f)), 1.2f);
        dl.AddLine(nose, right, Kit.U32(new Vector4(0, 0, 0, 0.8f)), 1.2f);
    }

    /// <summary>The mark of a group that has a forward observer: an eye over its symbol.</summary>
    public static void DrawObserver(ImDrawListPtr dl, Vector2 c, Vector4 colour, float alpha)
    {
        uint line = Kit.U32(Kit.Alpha(colour, alpha));
        var eye = c - new Vector2(0, Half.Y + 6);
        dl.AddEllipse(eye, new Vector2(7, 3.5f), line, 0, 16, 1.5f);
        dl.AddCircleFilled(eye, 1.8f, line, 10);
    }

    /// <summary>The mark of a transport with soldiers in it: a row of heads over its symbol.</summary>
    public static void DrawPassengers(ImDrawListPtr dl, Vector2 c, Vector4 colour, float alpha)
    {
        for (int i = -1; i <= 1; i++)
        {
            var head = c + new Vector2(7 * i, -Half.Y - 5);
            dl.AddCircleFilled(head, 3.4f, Kit.U32(new Vector4(0, 0, 0, 0.7f * alpha)), 12);
            dl.AddCircleFilled(head, 2.4f, Kit.U32(Kit.Alpha(colour, alpha)), 12);
        }
    }

    /// <summary>The way it faces, and in front of it a line for each level it is dug in, across the arc in which that helps.</summary>
    public static void DrawFacing(ImDrawListPtr dl, Vector2 c, double facingDeg, double dugIn, double arcDeg, Vector4 colour, float alpha)
    {
        // North is up the screen, where Y goes down.
        float angle = (float)(-facingDeg * Math.PI / 180);
        Vector2 ahead = new(MathF.Cos(angle), MathF.Sin(angle)), across = new(-ahead.Y, ahead.X);
        dl.AddTriangleFilled(c + ahead * 26, c + ahead * 19 + across * 4, c + ahead * 19 - across * 4, Kit.U32(Kit.Alpha(colour, alpha)));
        float half = (float)(arcDeg / 2 * Math.PI / 180);
        for (int level = 1; level <= (int)(dugIn + 1e-6); level++)
        {
            dl.PathArcTo(c, 26 + level * 4, angle - half, angle + half, 16);
            dl.PathStroke(Kit.U32(Kit.Alpha(new Vector4(0.95f, 0.80f, 0.45f, 1), alpha)), ImDrawFlags.None, 2);
        }
    }

    /// <summary>What a group that moves is about, or nothing for one that holds.</summary>
    public static string MotionName(GroundMotion motion) => motion == GroundMotion.None ? "" : motion.ToString();

    public static bool GoesBack(GroundMotion motion) => motion is GroundMotion.Withdrawing or GroundMotion.Routing;

    /// <summary>Forwards is the side's colour, back is pale, and running amber: neither is a colour of a side.</summary>
    public static Vector4 MotionColour(GroundMotion motion, Vector4 side) => motion switch
    {
        GroundMotion.Withdrawing => new Vector4(0.93f, 0.93f, 0.88f, 1),
        GroundMotion.Routing => new Vector4(1f, 0.72f, 0.15f, 1),
        _ => side,
    };

    /// <summary>A stretch of a group's way: whole for one that went forwards, broken for one that went back.</summary>
    public static void DrawTrail(ImDrawListPtr dl, Vector2 from, Vector2 to, GroundMotion motion, Vector4 side, float alpha)
    {
        float length = Vector2.Distance(from, to);
        if (length < 0.5f)
            return;
        uint colour = Kit.U32(Kit.Alpha(MotionColour(motion, side), alpha));
        if (!GoesBack(motion))
        {
            dl.AddLine(from, to, colour, 2);
            return;
        }
        var along = (to - from) / length;
        for (float at = 0; at < length; at += 8)
            dl.AddLine(from + along * at, from + along * MathF.Min(length, at + 4), colour, 2);
    }

    /// <summary>
    /// Arrowheads on the way it goes, beyond the point that shows where it faces: one for an advance, two for a pursuit, and open ones with a
    /// broken shaft for a group that goes back.
    /// </summary>
    /// <param name="way">Its direction on the screen, of length 1.</param>
    public static void DrawMotion(ImDrawListPtr dl, Vector2 c, Vector2 way, GroundMotion motion, Vector4 side, float alpha)
    {
        var across = new Vector2(-way.Y, way.X);
        uint colour = Kit.U32(Kit.Alpha(MotionColour(motion, side), alpha)), rim = Kit.U32(new Vector4(0, 0, 0, 0.75f * alpha));
        void Head(float tip)
        {
            Vector2 point = c + way * tip, left = c + way * (tip - 8) + across * 7, right = c + way * (tip - 8) - across * 7;
            foreach (var (paint, width) in new[] { (rim, 5f), (colour, 2.5f) })
            {
                dl.AddLine(left, point, paint, width);
                dl.AddLine(right, point, paint, width);
            }
        }
        if (GoesBack(motion))
        {
            for (float at = 29; at < 44; at += 6)
                dl.AddLine(c + way * at, c + way * (at + 3), colour, 2.5f);
            Head(50);
            return;
        }
        Head(36);
        if (motion == GroundMotion.Pursuing)
            Head(45);
    }

    /// <summary>The letters beside a symbol that tell of trouble.</summary>
    public static List<(string Letter, string Means, Vector4 Colour)> Badges(GroundGroupFrame g, GroundClashView clash)
    {
        var badges = new List<(string, string, Vector4)>();
        if (g.Surrendered)
            badges.Add(("C", "has surrendered", Kit.Warning));
        else if (g.Withdrawn)
            badges.Add(("W", "has given up the fight", Kit.Text));
        if (g.Suppression >= clash.PinnedAt)
            badges.Add(("P", "pinned", Kit.Danger));
        else if (g.Suppression >= clash.SuppressedAt)
            badges.Add(("S", "suppressed", Kit.Warning));
        if (g.Mood is "routing" or "broken")
            badges.Add(("R", g.Mood, Kit.Danger));
        else if (g.Mood == "shaken")
            badges.Add(("M", "morale shaken", Kit.Warning));
        return badges;
    }

    /// <summary>The badges in a row from the symbol's upper right corner, and its strength and morale as bars below.</summary>
    public static void DrawState(ImDrawListPtr dl, Vector2 c, GroundGroupFrame g, int members, GroundClashView clash, float alpha)
    {
        var at = c + new Vector2(Half.X + 2, -Half.Y - 4);
        foreach (var (letter, _, colour) in Badges(g, clash))
        {
            dl.AddRectFilled(at, at + new Vector2(12, 13), Kit.U32(Kit.Alpha(colour, alpha)), 3);
            dl.AddText(Styles.MediumFont, 11, at + new Vector2(2.5f, 0.5f), Kit.U32(Kit.Alpha(Kit.Canvas, alpha)), letter);
            at.X += 13;
        }
        var bar = c + new Vector2(-Half.X, Half.Y + 3);
        void Bar(double share, Vector4 colour)
        {
            dl.AddRectFilled(bar, bar + new Vector2(2 * Half.X, 2.5f), Kit.U32(new Vector4(0, 0, 0, 0.6f * alpha)));
            dl.AddRectFilled(bar, bar + new Vector2(2 * Half.X * (float)Math.Clamp(share, 0, 1), 2.5f), Kit.U32(Kit.Alpha(colour, alpha)));
            bar.Y += 3.5f;
        }
        Bar((double)g.Fit / Math.Max(1, members), Kit.Success);
        Bar(g.Morale / 100, Kit.Accent);
    }
}
