using System;
using System.Collections.Generic;

namespace Pulsar4X.Api;

/// <summary>A colony with an airfield: who is based there, and what can be raised there.</summary>
/// <param name="Stands">The aircraft it has room for, and <paramref name="Taken"/> those that are there.</param>
/// <param name="Offers">Every group of nothing but aircraft that its faction could raise somewhere.</param>
public sealed record GroundAirbaseView(int ColonyId, string Name, int BodyId, string BodyName, int Stands, int Taken, IReadOnlyList<GroundAirGroupView> Groups, IReadOnlyList<GroundAirOfferView> Offers)
{
    /// <summary>What it has of the fuel that aircraft fly on, by name.</summary>
    public string Fuel { get; init; } = "";
    public double FuelKg { get; init; }
}

/// <param name="Number">Names it in commands, with the colony.</param>
/// <param name="Doing">What it is about, in words.</param>
/// <param name="Ready">It flies to the next battle in its reach, when it stands by.</param>
/// <param name="Loads">Full loads of fuel and munitions that the base holds for it.</param>
public sealed record GroundAirGroupView(int Number, string Name, string Design, GroundLift Lift, int Aircraft, string Doing, bool Ready, bool StandsBy, int Loads)
{
    /// <summary>When it is raised, rearmed, or at its new base; null when it is not waiting for that.</summary>
    public DateTime? ReadyAt { get; init; }
    public GroundAirRating Rating { get; init; } = new("", 0, 0, 0);
    /// <summary>Rounds by name, and fuel in kilograms.</summary>
    public IReadOnlyList<GroundCountView> Stores { get; init; } = Array.Empty<GroundCountView>();
    /// <summary>The faction's battles that go on in its reach.</summary>
    public IReadOnlyList<string> Battles { get; init; } = Array.Empty<string>();
    /// <summary>The faction's other airfields on the body.</summary>
    public IReadOnlyList<GroundAirMoveView> Bases { get; init; } = Array.Empty<GroundAirMoveView>();
}

/// <summary>What aircraft can do on the body that they are on.</summary>
/// <param name="Problem">Why they cannot fly there; empty when they can.</param>
/// <param name="Load">Full loads of munitions that each lifts.</param>
/// <param name="RadiusKm">How far away they can attack and come back.</param>
public sealed record GroundAirRating(string Problem, double Load, double RadiusKm, double SpeedMs);

/// <param name="Refusal">Why it cannot be raised there now; empty when it can.</param>
public sealed record GroundAirOfferView(string GroupDesignId, string Refusal, GroundAirRating Rating);

/// <param name="Refusal">Why it cannot go there now; empty when it can.</param>
public sealed record GroundAirMoveView(int ColonyId, string Name, string Refusal);

/// <summary>What holds an aircraft up.</summary>
public enum GroundLift
{
    Wings,
    Rotors,
    Thrusters,
}

/// <summary>An air group that flew in a clash.</summary>
public sealed record GroundClashAirView(int Side, string Name, string Design, GroundLift Lift, int Aircraft, int Lost);

public enum GroundSortieEnd
{
    /// <summary>The clash was over before anybody called it in.</summary>
    Waited,
    /// <summary>Nobody called it in for so long that it went home, or none that could still attack was left.</summary>
    WentHome,
    Attacked,
    /// <summary>The fire from the ground made it turn away.</summary>
    DrivenOff,
    ShotDown,
}

/// <summary>One sortie of an air group from its coming to its end.</summary>
/// <param name="Air">Its group, by its place in <see cref="GroundClashView.Air"/>, and <paramref name="Number"/> which sortie of it this is, from 1.</param>
/// <param name="FromDeg">Where it comes from: 0 is east, 90 north.</param>
/// <param name="EndBeat">When it attacked, was driven off or shot down, or went home.</param>
/// <param name="XM">With <paramref name="YM"/>, the place it had come to or was attacking then.</param>
public sealed record GroundSortieView(int Air, int Number, int Aircraft, double FromDeg, int Beat, int EndBeat, GroundSortieEnd End, double XM, double YM)
{
    /// <summary>Whom it attacked, and the forward observers who called it in, by their place in <see cref="GroundClashView.Groups"/>, or -1.</summary>
    public int Target { get; init; } = -1;
    public int Observer { get; init; } = -1;
    public IReadOnlyList<GroundAirFireView> Fire { get; init; } = Array.Empty<GroundAirFireView>();
    public IReadOnlyList<GroundAirAttackView> Attacks { get; init; } = Array.Empty<GroundAirAttackView>();
    public IReadOnlyList<GroundAirLossView> Lost { get; init; } = Array.Empty<GroundAirLossView>();
}

/// <summary>Fire from the ground at a sortie; the group by its place in <see cref="GroundClashView.Groups"/>.</summary>
public sealed record GroundAirFireView(int From, int Rounds, int Hits, bool Missiles);

public enum GroundAirWeapon
{
    Cannon,
    Rockets,
    Bombs,
    /// <summary>Guided, down onto the roofs.</summary>
    Missiles,
}

/// <param name="Landed">Where each bomb or rocket came down; empty for the rest.</param>
public sealed record GroundAirAttackView(GroundAirWeapon Weapon, int Rounds, int Hits, IReadOnlyList<(double XM, double YM)> Landed, double LethalRadiusM, double SuppressionRadiusM);

/// <summary>An aircraft that came down, over this place.</summary>
public sealed record GroundAirLossView(int By, double XM, double YM);
