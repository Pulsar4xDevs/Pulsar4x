using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid.Fracture;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// A tracked piece of a split doom asteroid (<see cref="DoomSplit"/>). The piece is a normal asteroid body on its own orbit round the
/// star, and also carries a <see cref="DoomsdayAsteroidDB"/> (so the strike, impact and deflection code works on it unchanged) and
/// the <see cref="AsteroidInteriorDB"/> the fracture gave it.
/// </summary>
public class DoomFragmentDB : BaseDataBlob
{
    /// <summary>The body it broke off.</summary>
    [JsonProperty] public int ParentId { get; internal set; }
    /// <summary>The original doom asteroid.</summary>
    [JsonProperty] public int RootId { get; internal set; }
    [JsonProperty] public string RootName { get; internal set; } = "";
    /// <summary>1 for a piece of the original rock, 2 for a piece of a piece, ...</summary>
    [JsonProperty] public int Generation { get; internal set; }
    /// <summary>What it is made of: picks its cut-off and how it comes through the air.</summary>
    [JsonProperty] public InteriorMaterial Material { get; internal set; }
    [JsonProperty] public DateTime SplitDate { get; internal set; }
    /// <summary>When a piece that misses is removed: <see cref="Blueprints.AsteroidInteriorBlueprint.MissedPieceRemovalYears"/> after its
    /// closest approach. Max for a piece still on course.</summary>
    [JsonProperty] public DateTime RemoveAfter { get; internal set; } = DateTime.MaxValue;

    public DoomFragmentDB() { }

    public DoomFragmentDB(DoomFragmentDB other)
    {
        ParentId = other.ParentId;
        RootId = other.RootId;
        RootName = other.RootName;
        Generation = other.Generation;
        Material = other.Material;
        SplitDate = other.SplitDate;
        RemoveAfter = other.RemoveAfter;
    }

    public override object Clone() => new DoomFragmentDB(this);
}

/// <summary>Where a debris cloud's story stands.</summary>
public enum DebrisCloudState
{
    /// <summary>Spreading on its way to the target.</summary>
    Drifting,
    /// <summary>It has passed the target (its shower, if any, has fallen).</summary>
    Passed,
}

/// <summary>
/// The debris of a split (<see cref="DoomSplit"/>): every piece under its cut-off, the pieces over the caps, and crater ejecta. One
/// entity per split, its centre on the orbit of the split's centre of mass. It is not a threat body: it spreads at its dispersal speed
/// (<see cref="RadiusAt"/>) and, at its passage, the target sweeps up a share of it (<see cref="DoomTracking.CloudShare"/>) as a capped
/// meteor shower (<see cref="DebrisCloudProcessor"/>).
/// </summary>
public class DebrisCloudDB : BaseDataBlob
{
    [JsonProperty] public int RootId { get; internal set; }
    [JsonProperty] public string RootName { get; internal set; } = "";
    [JsonProperty] public DateTime SplitDate { get; internal set; }
    /// <summary>Mean speed the debris spreads at, m/s.</summary>
    [JsonProperty] public double DispersalMs { get; internal set; }
    [JsonProperty] public double TotalMassKg { get; internal set; }
    [JsonProperty] public List<MaterialFraction> Fractions { get; internal set; } = new();
    [JsonProperty] public int TargetBodyId { get; internal set; }
    [JsonProperty] public string TargetName { get; internal set; } = "";
    /// <summary>When its centre passes closest to the target.</summary>
    [JsonProperty] public DateTime PassageDate { get; internal set; }
    /// <summary>How far its centre passes from the target's centre, m.</summary>
    [JsonProperty] public double CentreMissM { get; internal set; }
    /// <summary>Speed of the debris relative to the target at the passage, m/s (the target's escape speed included).</summary>
    [JsonProperty] public double ImpactSpeedMs { get; internal set; }
    /// <summary>The target's capture radius for the cloud, m (<see cref="Blueprints.AsteroidInteriorBlueprint.CloudCaptureRadiusFactor"/>).</summary>
    [JsonProperty] public double CaptureRadiusM { get; internal set; }
    [JsonProperty] public DebrisCloudState State { get; internal set; }
    /// <summary>Mass that fell on the target at the passage, kg, and the shower's energy after the cap, J.</summary>
    [JsonProperty] public double FallenMassKg { get; internal set; }
    [JsonProperty] public double ShowerEnergyJ { get; internal set; }

    /// <summary>The cloud's radius at <paramref name="at"/>: dispersal speed × time since the split, m.</summary>
    public double RadiusAt(DateTime at) => DispersalMs * Math.Max(0, (at - SplitDate).TotalSeconds);

    /// <summary>The share of it the target sweeps up at its passage (its chance of hitting, as the UI shows it).</summary>
    public double EarthShare => DoomTracking.CloudShare(RadiusAt(PassageDate), CentreMissM, CaptureRadiusM);

    public DebrisCloudDB() { }

    public DebrisCloudDB(DebrisCloudDB other)
    {
        RootId = other.RootId;
        RootName = other.RootName;
        SplitDate = other.SplitDate;
        DispersalMs = other.DispersalMs;
        TotalMassKg = other.TotalMassKg;
        Fractions = other.Fractions.ToList();
        TargetBodyId = other.TargetBodyId;
        TargetName = other.TargetName;
        PassageDate = other.PassageDate;
        CentreMissM = other.CentreMissM;
        ImpactSpeedMs = other.ImpactSpeedMs;
        CaptureRadiusM = other.CaptureRadiusM;
        State = other.State;
        FallenMassKg = other.FallenMassKg;
        ShowerEnergyJ = other.ShowerEnergyJ;
    }

    public override object Clone() => new DebrisCloudDB(this);
}
