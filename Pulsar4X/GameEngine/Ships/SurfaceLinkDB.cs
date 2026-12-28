using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Ships;

/// <summary>What a station's surface link moved in one day, and the launch fuel it took from the colony, kg.</summary>
public sealed class SurfaceLinkTally
{
    [JsonProperty] public double Lifted_kg { get; internal set; }
    [JsonProperty] public double Landed_kg { get; internal set; }
    [JsonProperty] public double Fuel_kg { get; internal set; }

    public SurfaceLinkTally Copy() => new() { Lifted_kg = Lifted_kg, Landed_kg = Landed_kg, Fuel_kg = Fuel_kg };
}

/// <summary>A station's surface link (<see cref="SurfaceLink"/>): whether it runs, and what it has moved. Every station has one.</summary>
public class SurfaceLinkDB : BaseDataBlob
{
    [JsonProperty] public bool Enabled { get; set; } = true;

    /// <summary>Goods the station's own lines have made (cargo or design ids): what is not needed aboard goes down.</summary>
    [JsonProperty] public HashSet<string> Products { get; private set; } = new(StringComparer.Ordinal);

    /// <summary>Lifting work left over for a unit heavier than one pass moves, kg.</summary>
    [JsonProperty] internal double LiftWork_kg { get; set; }

    /// <summary>Landing work left over, kg.</summary>
    [JsonProperty] internal double LandWork_kg { get; set; }

    /// <summary>The time the link has worked up to.</summary>
    [JsonProperty] internal DateTime PaidUpTo { get; set; }

    /// <summary>The day <see cref="Today"/> counts.</summary>
    [JsonProperty] internal DateTime Day { get; set; }

    [JsonProperty] public SurfaceLinkTally Today { get; internal set; } = new();

    [JsonProperty] public SurfaceLinkTally Yesterday { get; internal set; } = new();

    [JsonConstructor]
    public SurfaceLinkDB() { }

    public SurfaceLinkDB(SurfaceLinkDB other)
    {
        Enabled = other.Enabled;
        Products = new HashSet<string>(other.Products, StringComparer.Ordinal);
        LiftWork_kg = other.LiftWork_kg;
        LandWork_kg = other.LandWork_kg;
        PaidUpTo = other.PaidUpTo;
        Day = other.Day;
        Today = other.Today.Copy();
        Yesterday = other.Yesterday.Copy();
    }

    public override object Clone() => new SurfaceLinkDB(this);
}
