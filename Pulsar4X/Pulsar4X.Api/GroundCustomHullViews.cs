using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Api;

/// <summary>Where the main gun of a custom hull goes when the parts are arranged by themselves.</summary>
public enum GroundHullStyle : byte
{
    /// <summary>In a turret on the deck, with the crew that serves it.</summary>
    Turreted,
    /// <summary>In the front of the hull itself.</summary>
    Casemate,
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
    public GroundHullStyle Style { get; init; }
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
        => a == null || b == null ? a == b : a with { Places = b.Places } == b && a.Places.SequenceEqual(b.Places);
}

/// <summary>A part of a custom hull as it was placed.</summary>
/// <param name="SlotId">What the damage model calls it.</param>
/// <param name="SizeM">Along, across and up.</param>
/// <param name="Moved">It was put there, and not arranged by itself.</param>
/// <param name="Overlaps">Another part is in the same place.</param>
public sealed record GroundPlacedPartView(string SlotId, string Name, GroundPartPlace Place, IReadOnlyList<double> SizeM, bool Moved, bool Overlaps)
{
    /// <summary>Of a crew member, what they do: Driver, Gunner, Loader or Commander. Empty for all else, and for those with no job of their own.</summary>
    public string Job { get; init; } = "";
}

/// <summary>A custom hull as it was wrapped round its parts.</summary>
public sealed record GroundCustomHullView(IReadOnlyList<GroundPlacedPartView> Parts, double LengthM, double WidthM, double HeightM, double MassKg);

/// <summary>A planet or moon that a design can be looked at for, or a standard one.</summary>
/// <param name="Id">For <see cref="GroundDesignSpec.World"/>.</param>
public sealed record GroundWorldView(string Id, string Name, double GravityMs2, double AirKgM3, double OxygenKPa);
