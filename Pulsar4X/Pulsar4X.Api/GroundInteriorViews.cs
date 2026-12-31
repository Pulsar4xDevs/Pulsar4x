using System;
using System.Collections.Generic;

namespace Pulsar4X.Api;

/// <summary>A colony that is or was assaulted, lies in ruins or is occupied, or a ship that is or was boarded (<see cref="IsShip"/>), for those who had a part in it.</summary>
/// <param name="ColonyId">Of the colony or ship.</param>
/// <param name="BodyId">Where it is: -1 for a ship in deep space.</param>
/// <param name="Building">The kind of building that was fought over, "Facilities" for the colony's own; the class of a ship.</param>
/// <param name="SideNames">The attackers and the defenders; empty when no fight is known.</param>
/// <param name="YourSide">0 or 1, or null for one who only looks on.</param>
/// <param name="Over">False while it is being fought.</param>
/// <param name="State">How it stands, in words.</param>
/// <param name="Yours">It is one's own now.</param>
public sealed record GroundSiegeView(int ColonyId, string ColonyName, int BodyId, string BodyName, string Building, IReadOnlyList<string> SideNames, int? YourSide, bool Over,
    string State, DateTime? Started, bool Yours)
{
    public bool IsShip { get; init; }
    /// <summary>What is still broken, in words; empty when nothing is, or when it is not one's own to look at.</summary>
    public IReadOnlyList<string> Ruins { get; init; } = Array.Empty<string>();
    public GroundOccupationView? Occupation { get; init; }
}

/// <summary>A colony that was taken by force, and how well its new owner holds it.</summary>
/// <param name="Control">0 to 100; unrest is what is missing. At 100 the occupation is over, at 0 the colony goes back to its former owner.</param>
/// <param name="ChangePerDay">Of control, with the garrison it has now.</param>
/// <param name="Garrison">Fit people of the owner's armies there, of <paramref name="GarrisonNeeded"/> for a full one.</param>
/// <param name="OutputShare">What its industry, mines and labs do of the usual, 0 to 1.</param>
/// <param name="Status">In words.</param>
public sealed record GroundOccupationView(string FormerOwner, DateTime Since, double Control, double ChangePerDay, int Garrison, int GarrisonNeeded, double OutputShare, string Status);

/// <summary>What the air of a room, or outside, is to somebody without a suit.</summary>
public enum InteriorAir
{
    Good,
    /// <summary>Too little of it, or too little oxygen in it.</summary>
    Thin,
    Vacuum,
    /// <summary>Gases that hurt whoever breathes them.</summary>
    Poisonous,
    /// <summary>A pressure that crushes.</summary>
    Crushing,
}

/// <summary>What a door or wall is like.</summary>
public enum InteriorDoor
{
    Open,
    Closed,
    Locked,
    Breached,
}

/// <summary>A room of a building, or a facility of a colony, in metres from the middle of it, north at +Y; or one of a ship, whose bow is at +X and whose port side is at +Y.</summary>
public sealed record InteriorRoomView(int Id, string Name, double VolumeM3, double XM, double YM, bool Objective)
{
    /// <summary>What a ship's component takes up in the plan of its design, along the ship and across it, or a facility on the ground, east to west and south to north; 0 when that is not known, and for a building.</summary>
    public double LengthM { get; init; }
    public double WidthM { get; init; }
    /// <summary>How far above the middle plane of the ship it is.</summary>
    public double ZM { get; init; }
    /// <summary>It goes through the hull, as an engine does.</summary>
    public bool Straddles { get; init; }
    /// <summary>What it is for: the kind of a colony's facility ("habitat", "power"), or what a ship's component does ("bridge", "engine"); empty when that is not known, and for a building.</summary>
    public string Kind { get; init; } = "";
    /// <summary>How much there is in it to hide behind, 0 to 1.</summary>
    public double Cover { get; init; }
    /// <summary>A facility of a saved colony layout is turned: the heading of <see cref="LengthM"/>, radians counter-clockwise from east.</summary>
    public double HeadingRad { get; init; }
    /// <summary>The saved layout's plot it stands on; empty without a saved layout.</summary>
    public string PlotId { get; init; } = "";
}

/// <summary>A place in the plan of a ship, in metres: X to the bow, Y to port.</summary>
public readonly record struct InteriorPoint(double XM, double YM);

/// <summary>Something that stands outside the hull of a ship or goes through it: its middle and what it takes up.</summary>
public sealed record InteriorFittingView(double XM, double YM, double LengthM, double WidthM);

/// <summary>The hull of a ship as its design has it, seen from above.</summary>
/// <param name="OutlineM">Closed: the last point joins the first.</param>
/// <param name="Fittings">Those that are no rooms.</param>
public sealed record InteriorHullView(IReadOnlyList<InteriorPoint> OutlineM, IReadOnlyList<InteriorFittingView> Fittings);

/// <param name="RoomA">A room, or -1 for the outside.</param>
/// <param name="IsDoor">False for a wall that can be blown in.</param>
public sealed record InteriorPassageView(int Id, int RoomA, int RoomB, bool IsDoor);

/// <param name="Party">The army it is of, or the colony's militia.</param>
public sealed record InteriorGroupView(int Id, string Name, string Party, int Side, int Strength);

/// <param name="HeldBy">The side that holds it.</param>
/// <param name="Smoke">How thick, 0 to 100. So are fire and damage.</param>
public sealed record InteriorRoomFrame(InteriorAir Air, double PressureKPa, double OxygenKPa, double Smoke, double Fire, double Damage, double LeakM2, int HeldBy)
{
    /// <summary>The share of a laser's energy that gets through the smoke, 0 to 1.</summary>
    public double LaserShare { get; init; } = 1;
}

/// <param name="Strength">Of its hit points, what is left, 0 to 1.</param>
/// <param name="FlowKPa">When air goes through it: the pressure that drives it, positive from room A to room B.</param>
public sealed record InteriorPassageFrame(InteriorDoor State, double Strength, double FlowKPa);

/// <param name="Room">The room it is in, or -1 for outside.</param>
/// <param name="Status">Empty for one that fights; else what became of it.</param>
public sealed record InteriorGroupFrame(int Room, int Fit, double Suppression, double Morale, string Mood, int Charges, int SetsAt, bool InFight, string Status);

public sealed record InteriorFrame(IReadOnlyList<InteriorRoomFrame> Rooms, IReadOnlyList<InteriorPassageFrame> Passages, IReadOnlyList<InteriorGroupFrame> Groups);

/// <summary>One group shoots at another. Groups are named by their place in <see cref="GroundInteriorView.Groups"/>.</summary>
public sealed record InteriorShotView(int Beat, int Group, int Target, int Rounds, int Hits)
{
    /// <summary>For a laser, the share of its energy that got through the smoke, 0 to 1; null for everything else.</summary>
    public double? BeamShare { get; init; }
}

/// <param name="Passage">The door or wall it was set at, or -1 for one thrown into the room.</param>
/// <param name="Room">The room that the blast went into, or -1 for outside.</param>
public sealed record InteriorChargeView(int Beat, int Group, int Passage, int Room, double TntKg, bool Breached);

/// <param name="Group">Whom it is about, or -1; and the room, or -1.</param>
/// <param name="Important">Charges, rooms taken, air lost and groups that give up.</param>
public sealed record InteriorLogLine(int Beat, int Group, int Room, string Text, bool Important);

/// <summary>
/// The fight for a colony's building, or for a ship (<see cref="IsShip"/>), to look at and play back, while it lasts and afterwards, and the building as it is now.
/// </summary>
/// <param name="Frames">The start, and the state after each beat. What happened in beat n is between frames n and n + 1.</param>
/// <param name="Reason">Empty on success; why there is nothing to see otherwise.</param>
public sealed record GroundInteriorView(int ColonyId, string ColonyName, string Building, IReadOnlyList<string> SideNames, int? YourSide, DateTime Started, double BeatSeconds, bool Over, string State,
    InteriorAir OutsideAir, double OutsideKPa, IReadOnlyList<InteriorRoomView> Rooms, IReadOnlyList<InteriorPassageView> Passages, IReadOnlyList<InteriorGroupView> Groups,
    IReadOnlyList<InteriorFrame> Frames, IReadOnlyList<InteriorShotView> Shots, IReadOnlyList<InteriorChargeView> Charges, IReadOnlyList<InteriorLogLine> Log, string Reason)
{
    public bool IsShip { get; init; }
    /// <summary>The hull of a ship; null for a building, and when the ship's design does not have all of its rooms (any more).</summary>
    public InteriorHullView? Hull { get; init; }
    /// <summary>The building as it is now, repairs and all (null for a ship), with the owner's groups gone back to their armies; null while the fight lasts, when the colony has other facilities since, and for one who has no part in the colony now.</summary>
    public InteriorFrame? Now { get; init; }

    /// <summary>
    /// A colony's roads and bridges from its colony layout, in the frame of <see cref="InteriorRoomView.XM"/>/<see cref="InteriorRoomView.YM"/>; the same
    /// <see cref="ColonyRoadView"/> pieces the colony window's Layout tab draws. Empty for a ship.
    /// </summary>
    public IReadOnlyList<ColonyRoadView> Roads { get; init; } = Array.Empty<ColonyRoadView>();

    /// <summary>The river through the colony from its colony layout, or null.</summary>
    public ColonyRoadView? River { get; init; }

    /// <summary>With a saved colony layout: its curved roads and bridges, colony frame, as the Layout tab draws them (then <see cref="Roads"/> is empty).</summary>
    public IReadOnlyList<ColonyWayView> Ways { get; init; } = Array.Empty<ColonyWayView>();

    /// <summary>With a saved colony layout: the rivers of its terrain, colony frame.</summary>
    public IReadOnlyList<ColonyWaterLineView> Rivers { get; init; } = Array.Empty<ColonyWaterLineView>();

    /// <summary>What each group did, the attackers' and then the defenders', as far as it has been fought; empty when no fight is known.</summary>
    public IReadOnlyList<GroundSideReport> Report { get; init; } = Array.Empty<GroundSideReport>();

    public int Beats => Frames.Count - 1;

    public static GroundInteriorView None(int colonyId, string reason) => new(colonyId, "", "", Array.Empty<string>(), null, default, 1, true, "", InteriorAir.Good, 0,
        Array.Empty<InteriorRoomView>(), Array.Empty<InteriorPassageView>(), Array.Empty<InteriorGroupView>(), Array.Empty<InteriorFrame>(), Array.Empty<InteriorShotView>(),
        Array.Empty<InteriorChargeView>(), Array.Empty<InteriorLogLine>(), reason);
}
