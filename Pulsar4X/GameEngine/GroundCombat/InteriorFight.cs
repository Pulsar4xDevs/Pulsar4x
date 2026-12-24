using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;

namespace Pulsar4X.GroundCombat;

public enum InteriorOutcome
{
    Undecided,
    /// <summary>The attackers hold every objective.</summary>
    Captured,
    /// <summary>The attackers have given up, or run out of time.</summary>
    Held,
    /// <summary>The ship was destroyed round them.</summary>
    Destroyed,
}

/// <summary>A group in a fight inside a ship or building.</summary>
/// <param name="Side">0 the attackers, 1 the defenders.</param>
/// <param name="Room">The room it is in, or <see cref="InteriorMap.Outside"/>.</param>
/// <param name="Charges">Breaching charges it has left.</param>
/// <param name="State">The same as between the clashes of a battle, which it can come from and go back to. Its place and facing there are not used.</param>
public sealed record InteriorGroup(int Side, int Room, int Charges, GroupState State)
{
    /// <summary>The passage it is setting charges at, or -1. They go off at the start of the next beat.</summary>
    public int SetsAt { get; init; } = -1;
    /// <summary>How many of its charges it is setting there.</summary>
    public int Sets { get; init; }
    /// <summary>Beats since somebody last shot at it.</summary>
    public int QuietBeats { get; init; }
    public bool Surrendered { get; init; }

    /// <summary>It has neither left nor surrendered, and somebody of it is left.</summary>
    [JsonIgnore] public bool InFight => !State.Withdrawn && !Surrendered && State.Members.Any(m => (m.Condition & GroundCondition.Out) == 0);
}

/// <summary>
/// A fight inside a ship or building after so many beats: all there is to go on from (<see cref="InteriorClash.Run"/>), so it can be saved
/// at any beat. The same fight always goes on in the same way.
/// </summary>
/// <param name="Beat">Beats fought.</param>
/// <param name="Coarse">A duel table it used was made by the Simple engine.</param>
public sealed record InteriorFight(ulong Seed, int Beat, InteriorMap Map, IReadOnlyList<InteriorGroup> Groups, IReadOnlyList<ClashEvent> Events, InteriorOutcome Outcome, bool Coarse);

/// <summary>A fight inside the ship or building that has it.</summary>
public class InteriorFightDB : BaseDataBlob
{
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public InteriorFight? Fight { get; internal set; }

    public InteriorFightDB() { }

    // A fight never changes: the next beat makes a new one.
    public override object Clone() => new InteriorFightDB { Fight = Fight };
}

/// <summary>Charges that go off inside a ship, in the ship's frame.</summary>
/// <param name="Direction">The way a shaped charge points.</param>
/// <param name="TntKg">Of all that go off together.</param>
public sealed record InteriorBlast(Vec3d AtM, Vec3d Direction, double TntKg, double JetDepthMm, double JetDiameterMm);

/// <summary>What charges did to the ship.</summary>
/// <param name="Breaches">The holes in its hull.</param>
/// <param name="SlotsLost">Components that are gone.</param>
public sealed record InteriorBlastDamage(IReadOnlyList<Breach> Breaches, IReadOnlySet<string> SlotsLost, bool ShipDestroyed);

/// <summary>Sets charges off on the live ship that is fought in (<see cref="InteriorMaps.BlastsOn"/>).</summary>
public delegate InteriorBlastDamage InteriorBlasts(InteriorBlast blast);

/// <summary>A group goes from room to room.</summary>
/// <param name="PassageId">What it went through.</param>
public sealed record GroupEnteredRoom(int Beat, int GroupId, int FromRoom, int RoomId, int PassageId) : GroupEvent(Beat, GroupId);

/// <summary>A group begins to set charges at a door or wall.</summary>
public sealed record ChargesSet(int Beat, int GroupId, int PassageId, int Charges) : GroupEvent(Beat, GroupId);

/// <summary>Charges go off.</summary>
/// <param name="PassageId">The door or wall they were set at, or -1 for one thrown into the room.</param>
/// <param name="RoomId">The room that the blast goes into, or <see cref="InteriorMap.Outside"/>.</param>
/// <param name="Breached">The door or wall gave way.</param>
public sealed record ChargesWentOff(int Beat, int GroupId, int PassageId, int RoomId, double TntKg, bool Breached) : GroupEvent(Beat, GroupId);

/// <summary>The air of a room, or a fire in it, hurts somebody.</summary>
public sealed record MemberStricken(int Beat, int GroupId, int RoomId, string DesignId, bool ByFire, GroundCondition Before, GroundCondition After) : GroupEvent(Beat, GroupId);

public sealed record GroupSurrendered(int Beat, int GroupId, int RoomId) : GroupEvent(Beat, GroupId);

/// <summary>A side has a room to itself that the other side held.</summary>
public sealed record RoomTaken(int Beat, int GroupId, int Side, int RoomId) : GroupEvent(Beat, GroupId);
