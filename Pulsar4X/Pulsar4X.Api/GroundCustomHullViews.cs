using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Api;

/// <summary>Where the main gun of a custom hull was before there were gun mounts. It says what a design without <see cref="GroundCustomHullSpec.Mounts"/> has, and nothing else.</summary>
public enum GroundHullStyle : byte
{
    /// <summary>On a mount that turns all round.</summary>
    Turreted,
    /// <summary>On a mount with so narrow an arc that it is built into the hull.</summary>
    Casemate,
}

/// <summary>One of the crew of a vehicle.</summary>
/// <param name="Number">Which of those of its kind it is, from 1, as in <see cref="GroundPartPlace"/>.</param>
public sealed record GroundMountCrew(string Component, int Number);

/// <summary>
/// What the guns of a land vehicle turn on. The guns and some of the crew are on it. With a wide arc it is a turret with a shell of its own, and with a narrow
/// one it is built into the hull as a casemate.
/// </summary>
public sealed record GroundGunMount
{
    /// <summary>How far the guns turn, to both sides of straight ahead together: 360 is all round.</summary>
    public double ArcDeg { get; init; } = 360;
    /// <summary>Who of the crew is on it. Null: the first one drives, and the next three are at the gun.</summary>
    public IReadOnlyList<GroundMountCrew>? Crew { get; init; }

    public bool Equals(GroundGunMount? other) => other != null && ArcDeg == other.ArcDeg && (Crew == null || other.Crew == null ? Crew == other.Crew : Crew.SequenceEqual(other.Crew));
    public override int GetHashCode() => HashCode.Combine(ArcDeg, Crew?.Count);
}

/// <summary>Where the engine of a custom hull goes when the parts are arranged by themselves.</summary>
public enum GroundEnginePlace : byte
{
    /// <summary>In front when it carries people or cargo, who then get out at the back; otherwise at the back.</summary>
    Auto,
    Rear,
    Front,
}

/// <summary>Where a part of a custom hull is: the middle of it, metres to the front, to the left, and up from the hull's floor.</summary>
/// <param name="Number">Which of those of its kind it is, from 1.</param>
public sealed record GroundPartPlace(string Component, int Number, double XM, double YM, double ZM);

/// <summary>
/// The hull that is wrapped round the parts of a vehicle. The parts are arranged by themselves, all but
/// those in <see cref="Places"/>. The outside follows from where they are.
/// </summary>
public sealed record GroundCustomHullSpec
{
    /// <summary>Only of designs from before there were mounts.</summary>
    public GroundHullStyle Style { get; init; }
    /// <summary>What its guns are on. Null: the mount that goes with <see cref="Style"/>. Only the first counts so far, and all the guns are on it.</summary>
    public IReadOnlyList<GroundGunMount>? Mounts { get; init; }
    public GroundEnginePlace Engine { get; init; }
    /// <summary>What its armour is made of: one of <see cref="GroundForcesView.HullMaterials"/>.</summary>
    public string Material { get; init; } = "armour-steel";
    /// <summary>The thickness of the plates by the side they face, on the turret as on the hull.</summary>
    public double FrontMm { get; init; } = 60;
    public double SidesMm { get; init; } = 30;
    public double RearMm { get; init; } = 25;
    public double RoofMm { get; init; } = 15;
    public double BellyMm { get; init; } = 15;
    /// <summary>How far the upper front plate leans back from upright.</summary>
    public double FrontSlopeDeg { get; init; } = 50;
    /// <summary>Room left between the parts and the plates.</summary>
    public double ClearanceM { get; init; } = 0.05;
    /// <summary>The parts that stay where they were put. A saved design has all of its parts here.</summary>
    public IReadOnlyList<GroundPartPlace> Places { get; init; } = Array.Empty<GroundPartPlace>();
    /// <summary>In the designer every part gets a place in <see cref="Places"/> as soon as it is there, so that no change of the design moves the others.</summary>
    public bool KeepPlaces { get; init; }

    /// <summary>Whether two are the same hull, their places included.</summary>
    public static bool Same(GroundCustomHullSpec? a, GroundCustomHullSpec? b)
        => a == null || b == null ? a == b : a with { Places = b.Places, Mounts = b.Mounts } == b && a.Places.SequenceEqual(b.Places)
            && (a.Mounts ?? Array.Empty<GroundGunMount>()).SequenceEqual(b.Mounts ?? Array.Empty<GroundGunMount>());
}

/// <summary>A part of a custom hull as it was placed.</summary>
/// <param name="SlotId">What the damage model calls it.</param>
/// <param name="SizeM">Along, across and up.</param>
/// <param name="Moved">It was put there, and not arranged by itself.</param>
/// <param name="Overlaps">Another part is in the same place.</param>
public sealed record GroundPlacedPartView(string SlotId, string Name, GroundPartPlace Place, IReadOnlyList<double> SizeM, bool Moved, bool Overlaps)
{
    public bool IsCrew { get; init; }
    /// <summary>Of a track, which set of its component it is in, from 1; 0 for all else. The left one has an odd <see cref="GroundPartPlace.Number"/>, and the right one, always opposite, the next. What is put somewhere is the left one of them, and how high they are follows from the ground.</summary>
    public int Set { get; init; }
    /// <summary>Of a crew member, what they do: Driver, Gunner, Loader or Commander. Empty for all else, and for those with no job of their own.</summary>
    public string Job { get; init; } = "";
}

/// <summary>A custom hull as it was wrapped round its parts.</summary>
public sealed record GroundCustomHullView(IReadOnlyList<GroundPlacedPartView> Parts, double LengthM, double WidthM, double HeightM, double MassKg)
{
    /// <summary>Null when it has no gun, and for aircraft and vessels.</summary>
    public GroundMountView? Mount { get; init; }
}

/// <summary>The gun mount of a vehicle as it was built.</summary>
/// <param name="Casemate">It is built into the hull, and not a turret.</param>
/// <param name="GunSlotId">The main gun: where that is, the mount is.</param>
/// <param name="SlotIds">The guns and the crew that are on it.</param>
/// <param name="MassKg">Its bearing, ring and drive.</param>
/// <param name="CasemateArcDeg">The widest arc of a casemate.</param>
/// <param name="LeastArcDeg">The narrowest arc that there is.</param>
public sealed record GroundMountView(double ArcDeg, bool Casemate, string GunSlotId, IReadOnlyList<string> SlotIds, double MassKg, double CasemateArcDeg, double LeastArcDeg);

/// <summary>A planet or moon that a design can be looked at for, or a standard one.</summary>
/// <param name="Id">For <see cref="GroundDesignSpec.World"/>.</param>
public sealed record GroundWorldView(string Id, string Name, double GravityMs2, double AirKgM3, double OxygenKPa);
