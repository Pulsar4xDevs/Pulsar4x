using System;
using System.Collections.Generic;

namespace Pulsar4X.Api;

/// <summary>So many of something, by name.</summary>
public sealed record GroundCountView(string Name, int Count);

/// <summary>What a faction has on the ground and knows of there: its armies, the battles it has a side in, and what it can raise and send where.</summary>
/// <param name="Reason">Empty on success; why there is nothing otherwise.</param>
public sealed record GroundForcesView(IReadOnlyList<GroundArmyView> Armies, IReadOnlyList<GroundBattleView> Battles, IReadOnlyList<GroundSiteView> Sites,
    IReadOnlyList<GroundGroupDesignView> GroupDesigns, IReadOnlyList<GroundFleetView> Fleets, string Reason)
{
    public static GroundForcesView None(string reason) => new(Array.Empty<GroundArmyView>(), Array.Empty<GroundBattleView>(), Array.Empty<GroundSiteView>(),
        Array.Empty<GroundGroupDesignView>(), Array.Empty<GroundFleetView>(), reason);
}

/// <param name="BattleId">The battle it is in, or -1.</param>
/// <param name="Doing">What it is about, in words.</param>
/// <param name="Groups">Its groups by design.</param>
/// <param name="Fit">People and vehicles that are not out, of <paramref name="Strength"/>.</param>
public sealed record GroundArmyView(int Id, string Name, int BodyId, string BodyName, double LatitudeDeg, double LongitudeDeg, int BattleId, GroundPosture Posture, string Doing,
    IReadOnlyList<GroundCountView> Groups, int Fit, int Strength);

/// <summary>What an army is told to do.</summary>
public enum GroundPosture
{
    Attack,
    Defend,
    Withdraw,
}

/// <param name="YourSide">0 or 1, or null for one who only looks on.</param>
/// <param name="Next">When its window next opens or closes; null when it is over.</param>
/// <param name="Clashes">Those that have been fought: each can be played back.</param>
/// <param name="Notes">What its log tells besides them.</param>
/// <param name="Supporters">Your ships with orders to support it.</param>
public sealed record GroundBattleView(int Id, string Name, string SystemId, int BodyId, string BodyName, IReadOnlyList<string> SideNames, int? YourSide, bool Over, string State,
    bool WindowOpen, DateTime? Next, IReadOnlyList<GroundClashSummary> Clashes, IReadOnlyList<string> Notes, IReadOnlyList<string> Supporters);

/// <param name="Text">What came of it, a line for each side.</param>
public sealed record GroundClashSummary(int Index, DateTime Opened, string Text);

/// <summary>A colony with a place on its body: an army can be raised at one's own, and sent to any on the same body.</summary>
public sealed record GroundSiteView(int ColonyId, string Name, int BodyId, string BodyName, bool Yours);

public sealed record GroundGroupDesignView(string Id, string Name, int Members);

/// <param name="SupportsBattleId">The battle a ship of it has orders to support, or -1.</param>
/// <param name="CanSupport">A ship of it has a gun and a fire control.</param>
public sealed record GroundFleetView(int Id, string Name, string SystemId, int SupportsBattleId, bool CanSupport);

/// <summary>
/// A clash that has been fought, to play back: its ground, and every group at the start and after each beat. Both sides are shown whole.
/// </summary>
/// <param name="Frames">Frame 0 is the start and frame n the end of the n-th beat; in each, the groups in the order of <paramref name="Groups"/>.</param>
/// <param name="SuppressedAt">From this suppression on a group is suppressed, and from <paramref name="PinnedAt"/> it is pinned.</param>
/// <param name="Reason">Empty on success; why there is nothing otherwise.</param>
public sealed record GroundClashView(int BattleId, int Clash, DateTime Opened, double BeatMinutes, IReadOnlyList<string> SideNames, bool Coarse, GroundMapView Map,
    double ObjectiveXM, double ObjectiveYM, double ObjectiveRadiusM, double SuppressedAt, double PinnedAt, double DugInArcDeg, IReadOnlyList<GroundGroupView> Groups,
    IReadOnlyList<IReadOnlyList<GroundGroupFrame>> Frames, IReadOnlyList<GroundFireView> Fire, IReadOnlyList<GroundStrikeView> Strikes, IReadOnlyList<GroundLogLine> Log, string Reason)
{
    public static GroundClashView None(int battleId, int clash, string reason) => new(battleId, clash, default, 0, Array.Empty<string>(), false,
        new GroundMapView(0, 0, 0, Array.Empty<float>(), Array.Empty<float>(), Array.Empty<Surfaces.SurfaceKind>(), Array.Empty<float>(), Array.Empty<int>(), Array.Empty<int>()), 0, 0, 0, 0, 0, 0,
        Array.Empty<GroundGroupView>(), Array.Empty<IReadOnlyList<GroundGroupFrame>>(), Array.Empty<GroundFireView>(), Array.Empty<GroundStrikeView>(), Array.Empty<GroundLogLine>(), reason);

    /// <summary>How many beats it has.</summary>
    public int Beats => Math.Max(0, Frames.Count - 1);
}

/// <summary>The ground, in square cells by row from the south, west to east. X is east and Y north, in metres from the south-west corner.</summary>
/// <param name="Cover">Share of a target that is hidden there, 0..1.</param>
/// <param name="Trench">The deepest level dug there, 0..3.</param>
public sealed record GroundMapView(int Columns, int Rows, double CellM, float[] HeightM, float[] Cover, Surfaces.SurfaceKind[] Ground, float[] Trench, int[] Wrecks, int[] Craters)
{
    public double LengthM => Columns * CellM;
    public double WidthM => Rows * CellM;
}

/// <summary>What a group's symbol on the map shows.</summary>
public enum GroundUnitKind
{
    Infantry,
    Armour,
    AntiTank,
    Supply,
}

public sealed record GroundGroupView(int Id, string Name, string Design, int Side, GroundUnitKind Kind, int Members);

/// <summary>A group at one moment.</summary>
/// <param name="FacingDeg">0 is east, 90 north.</param>
/// <param name="Mood">Steady, shaken, routing or broken.</param>
/// <param name="DugIn">0 to 3; the part after the point is work on the next level.</param>
/// <param name="Members">By design and condition.</param>
/// <param name="Ammo">Rounds by name, supplies and fuel in kilograms.</param>
public sealed record GroundGroupFrame(double XM, double YM, double FacingDeg, bool OnMap, bool Spotted, bool Withdrawn, int Fit, double Suppression, double Morale, double DugIn,
    string Mood, string Action, IReadOnlyList<GroundCountView> Members, IReadOnlyList<GroundCountView> Ammo);

/// <summary>Fire of one group at another in one beat; the groups by their place in <see cref="GroundClashView.Groups"/>.</summary>
public sealed record GroundFireView(int Beat, int From, int To, int Rounds, int Hits);

public sealed record GroundStrikeView(int Beat, double XM, double YM, double LethalRadiusM, double SuppressionRadiusM);

/// <param name="Group">The group it is about, by its place in <see cref="GroundClashView.Groups"/>, or -1.</param>
/// <param name="Target">The group it was done to, or -1.</param>
public sealed record GroundLogLine(int Beat, int Group, int Target, string Text, IReadOnlyList<GroundLogHit> Hits);

/// <param name="Event">Names the hit in <see cref="IGameServer.ReplayGroundHit"/>.</param>
/// <param name="DidHarm">It changed the condition of what it hit.</param>
/// <param name="CanReplay">False for a strike from orbit, and for a battle that began before battles kept their shots.</param>
public sealed record GroundLogHit(int Event, string Text, bool DidHarm, bool CanReplay);

/// <summary>A hit of a clash's log, fired again at the same target, along the same line and with the same seed.</summary>
/// <param name="Weapon">The gun, and the design in the group that has it.</param>
/// <param name="Target">The design that was hit, and <paramref name="TargetGroup"/> the group it is of.</param>
/// <param name="From">Which side of the target it met, in words.</param>
/// <param name="BearingDeg">Where it came from as the target faces: 0 is ahead, 90 its left. <paramref name="ElevationDeg"/> is how far above the level.</param>
/// <param name="ImpactSpeedMs">How fast the round was in the clash; a fragment's is that of <paramref name="FiredSpeedMs"/>.</param>
/// <param name="FiredSpeedMs">The speed of the shot: that of its band in the duel tables.</param>
/// <param name="Logged">What the log says it did to an undamaged target, and <paramref name="Again"/> what it did now.</param>
/// <param name="Before">The member's condition before it, and <paramref name="After"/> after it.</param>
/// <param name="Parts">The parts and layers it damaged, with the share that is left of each.</param>
/// <param name="ReplaySequence">Its record in the hit replay viewer, with <paramref name="ReplayTargetId"/> and <paramref name="At"/>.</param>
/// <param name="Reason">Empty on success; why it cannot be fired again otherwise.</param>
public sealed record GroundHitView(int BattleId, int Clash, int Event, DateTime At, string Shooter, string Weapon, string Target, string TargetGroup, string Round, double RangeM, string From,
    double BearingDeg, double ElevationDeg, double ImpactSpeedMs, double FiredSpeedMs, ulong Seed, string Engine, string Logged, string Again, bool Matches, string Before, string After,
    IReadOnlyList<GroundPartView> Parts, long ReplaySequence, int ReplayTargetId, string Reason)
{
    public static GroundHitView None(int battleId, int clash, int hitEvent, string reason) => new(battleId, clash, hitEvent, default, "", "", "", "", "", 0, "", 0, 0, 0, 0, 0, "", "", "",
        false, "", "", Array.Empty<GroundPartView>(), -1, -1, reason);
}

public sealed record GroundPartView(string Name, double HealthLeft, bool Destroyed);
