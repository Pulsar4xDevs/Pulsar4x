using Pulsar4X.Galaxy;
using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.DoomAsteroid;

/// <summary>Where a doom asteroid's story stands.</summary>
public enum DoomAsteroidState
{
    /// <summary>On course for its target.</summary>
    Inbound,
    /// <summary>Pushed off course: it will miss the target.</summary>
    Deflected,
    /// <summary>Broken up by weapons below <see cref="DoomsdayAsteroidDB.ShatterIntegrity"/>: the pieces are too small to matter.</summary>
    Shattered,
    /// <summary>It reached the target.</summary>
    Impacted,
}

/// <summary>
/// An asteroid placed on a collision course with a body (Earth in a Sol start; see <see cref="Pulsar4X.Galaxy.AsteroidFactory.CreateDoomAsteroid"/>).
/// Holds the predicted impact, what weapons have done to it (mass, integrity, deflection), the health of its SandSim impact-site
/// scene (<see cref="AsteroidSceneBuilder"/>), and the alien guidance core buried in it that a survey finds (<see cref="DoomAsteroidScan"/>).
/// </summary>
public class DoomsdayAsteroidDB : BaseDataBlob
{
    /// <summary>Integrity at or below which the rock counts as shattered.</summary>
    public const double ShatterIntegrity = 0.0;

    [JsonProperty] public int TargetBodyId { get; internal set; }
    [JsonProperty] public string TargetName { get; internal set; } = "";
    [JsonProperty] public DateTime PredictedImpactDate { get; internal set; }

    [JsonProperty] public double InitialMassKg { get; internal set; }
    [JsonProperty] public double MassKg { get; internal set; }
    [JsonProperty] public double RadiusM { get; internal set; }
    /// <summary>Speed relative to the target at impact, m/s.</summary>
    [JsonProperty] public double ImpactSpeedMs { get; internal set; }
    /// <summary>Impact angle from the target's horizontal, degrees (90: straight down; 45 is the most likely angle, verify).</summary>
    [JsonProperty] public double ImpactAngleDeg { get; internal set; } = AsteroidFactory.DefaultDoomAngleDeg;

    /// <summary>
    /// Where on the target the rock lands, degrees, in the same frame as a colony's site (<see cref="Pulsar4X.Colonies.ColonySites"/>),
    /// when a scenario sets it (<c>DoomAsteroidImpactLatitudeDeg</c> / <c>DoomAsteroidImpactLongitudeDeg</c>). Null: where the rock's
    /// approach meets the surface (<see cref="DoomAsteroidStrike.ImpactPoint"/>).
    /// </summary>
    [JsonProperty] public double? ImpactLatitudeDeg { get; internal set; }
    /// <inheritdoc cref="ImpactLatitudeDeg"/>
    [JsonProperty] public double? ImpactLongitudeDeg { get; internal set; }

    /// <summary>
    /// Catastrophic disruption threshold Q*D, J/kg: the energy per kilogram that leaves no fragment bigger than half the mass.
    /// About 1e3 J/kg for a 1 km rubble-pile rock (Benz &amp; Asphaug 1999; Jutzi et al. 2010). Passed to DamageSim3D's
    /// <c>AsteroidHit</c> as the body's fixed Q*D (<see cref="DoomAsteroidDamage.BodyOf"/>); its own Benz &amp; Asphaug basalt law would give
    /// about 270 J/kg for the default rock.
    /// </summary>
    [JsonProperty] public double DisruptionEnergyJPerKg { get; internal set; } = 1e3;

    /// <summary>Weapon energy coupled into the rock so far, J (DamageSim3D's <c>AsteroidHitResult.CoupledEnergyJ</c>, summed).</summary>
    [JsonProperty] public double DeliveredEnergyJ { get; internal set; }

    /// <summary>Speed change the hits gave the rock so far, m/s (DamageSim3D's Δv of each hit, ejecta recoil included, summed along the track).</summary>
    [JsonProperty] public double DeflectionDeltaVMs { get; internal set; }

    /// <summary>What DamageSim3D said the last hit did to the whole rock (<c>AsteroidHitOutcome</c>: Intact, Cratered, Eroded, ...); "" before any hit.</summary>
    [JsonProperty] public string LastHitOutcome { get; internal set; } = "";

    [JsonProperty] public DoomAsteroidState State { get; internal set; } = DoomAsteroidState.Inbound;

    /// <summary>Number of weapon batches resolved on it.</summary>
    [JsonProperty] public int HitCount { get; internal set; }

    /// <summary>Health 0..1 of each slot of the impact-site scene (<see cref="AsteroidSceneBuilder"/>); a missing slot is whole.</summary>
    [JsonProperty] public Dictionary<string, float> SceneHealth { get; internal set; } = new();

    /// <summary>The damage engine's own blob for the impact-site scene, when it keeps one.</summary>
    [JsonProperty] public string BlobEngineId { get; internal set; } = "";
    [JsonProperty] public string BlobEngineVersion { get; internal set; } = "";
    [JsonProperty] public string BlobSceneHash { get; internal set; } = "";
    [JsonProperty] public byte[]? EngineBlob { get; internal set; }
    [JsonProperty] public int BlobSchema { get; internal set; }

    /// <summary>What the alien device buried in the rock is.</summary>
    [JsonProperty] public string AlienDeviceName { get; internal set; } = "Alien guidance core";

    /// <summary>Factions that have found the alien device (by survey or scan), with the date each found it.</summary>
    [JsonProperty] public Dictionary<int, DateTime> AlienTechFoundBy { get; internal set; } = new();

    /// <summary>
    /// Factions that know the rock is coming (a sensor contact or a survey, <see cref="DoomAsteroidComms.CheckDetection"/>), with the
    /// date each found it. Officer comms about the rock go to these factions.
    /// </summary>
    [JsonProperty] public Dictionary<int, DateTime> DetectedBy { get; internal set; } = new();

    /// <summary>True once weapons have destroyed the alien device's slot of the impact-site scene.</summary>
    [JsonProperty] public bool AlienCoreDestroyed { get; internal set; }

    /// <summary>
    /// 0..1: how much of the disruption energy the rock can still take. 1 untouched, 0 shattered.
    /// 1 - delivered / (Q*D × current mass).
    /// </summary>
    public double Integrity => MassKg <= 0 ? 0 : Math.Clamp(1 - DeliveredEnergyJ / (DisruptionEnergyJPerKg * MassKg), 0, 1);

    /// <summary>True while it is still going to hit.</summary>
    public bool IsThreat => State == DoomAsteroidState.Inbound;

    public DoomsdayAsteroidDB() { }

    public DoomsdayAsteroidDB(DoomsdayAsteroidDB other)
    {
        TargetBodyId = other.TargetBodyId;
        TargetName = other.TargetName;
        PredictedImpactDate = other.PredictedImpactDate;
        InitialMassKg = other.InitialMassKg;
        MassKg = other.MassKg;
        RadiusM = other.RadiusM;
        ImpactSpeedMs = other.ImpactSpeedMs;
        ImpactAngleDeg = other.ImpactAngleDeg;
        ImpactLatitudeDeg = other.ImpactLatitudeDeg;
        ImpactLongitudeDeg = other.ImpactLongitudeDeg;
        DisruptionEnergyJPerKg = other.DisruptionEnergyJPerKg;
        DeliveredEnergyJ = other.DeliveredEnergyJ;
        DeflectionDeltaVMs = other.DeflectionDeltaVMs;
        LastHitOutcome = other.LastHitOutcome;
        State = other.State;
        HitCount = other.HitCount;
        SceneHealth = new Dictionary<string, float>(other.SceneHealth);
        BlobEngineId = other.BlobEngineId;
        BlobEngineVersion = other.BlobEngineVersion;
        BlobSceneHash = other.BlobSceneHash;
        EngineBlob = (byte[]?)other.EngineBlob?.Clone();
        BlobSchema = other.BlobSchema;
        AlienDeviceName = other.AlienDeviceName;
        AlienTechFoundBy = new Dictionary<int, DateTime>(other.AlienTechFoundBy);
        DetectedBy = new Dictionary<int, DateTime>(other.DetectedBy);
        AlienCoreDestroyed = other.AlienCoreDestroyed;
    }

    public override object Clone() => new DoomsdayAsteroidDB(this);
}
