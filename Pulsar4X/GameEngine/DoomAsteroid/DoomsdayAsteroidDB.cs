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
    /// <summary>Pushed off course (or, for a piece, flung off it at the split): it will miss the target.</summary>
    Deflected,
    /// <summary>
    /// Broken up by a hit at or above its Q*D,eff (<see cref="DoomSplit"/>): its pieces are bodies of their own, each with its own
    /// chance of hitting the target, and the rest is a debris cloud. It replaces the old "shattered = safe".
    /// </summary>
    Split,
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
    /// Catastrophic disruption threshold Q*D,eff, J/kg: one hit coupling this much per kilogram splits the rock. Set from its interior
    /// at creation (<see cref="AsteroidInteriorGenerator.EffectiveQStarD"/>: 250 J/kg stony, 115 icy, × 1.5 for a rubble pile,
    /// × 0.7 with a weak seam); 1e3 J/kg without one. Passed to DamageSim3D's <c>AsteroidHit</c> as the body's fixed Q*D
    /// (<see cref="DoomAsteroidDamage.BodyOf"/>).
    /// </summary>
    [JsonProperty] public double DisruptionEnergyJPerKg { get; internal set; } = 1e3;

    /// <summary>Weapon energy coupled into the rock so far, J (DamageSim3D's <c>AsteroidHitResult.CoupledEnergyJ</c>, summed).</summary>
    [JsonProperty] public double DeliveredEnergyJ { get; internal set; }

    /// <summary>Speed change the hits gave the rock so far, m/s (DamageSim3D's Δv of each hit, ejecta recoil included, summed along the track).</summary>
    [JsonProperty] public double DeflectionDeltaVMs { get; internal set; }

    /// <summary>What the last hit did to the whole rock: the fracture's <see cref="Fracture.SplitOutcome"/> (Cratered, Split), or for a
    /// chemical blast or a beam DamageSim3D's <c>AsteroidHitOutcome</c> (Intact, Cratered, ...); "" before any hit.</summary>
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

    /// <summary>
    /// A campaign start (end-of-life on): when an NPC faction in the rock's system comes across it by chance and makes it public,
    /// alerting every faction that has not seen it yet (<see cref="DoomAsteroidComms.CheckLateDiscovery"/>). Set by the game setup
    /// (<see cref="DoomAsteroidComms.LateDiscoveryDate"/>). Null: no late discovery, or it has already run.
    /// </summary>
    [JsonProperty] public DateTime? LateDiscoveryDate { get; internal set; }

    /// <summary>The NPC faction that made the rock public (<see cref="LateDiscoveryDate"/>); null before then, or when there was none.</summary>
    [JsonProperty] public int? LateDiscoveryBy { get; internal set; }

    /// <summary>
    /// The first NPC faction whose own sensors picked the rock up (<see cref="DoomAsteroidComms.CheckDetection"/>), when it has a colony
    /// in the rock's system; it makes the rock public <see cref="DoomAsteroidComms.SightingCheckDays"/> later
    /// (<see cref="DoomAsteroidComms.CheckNpcSighting"/>). Null before then, or when the rock was made public another way first.
    /// </summary>
    [JsonProperty] public int? NpcSightingBy { get; internal set; }

    /// <summary>When <see cref="NpcSightingBy"/>'s sensors first picked the rock up.</summary>
    [JsonProperty] public DateTime? NpcSightingOn { get; internal set; }

    /// <summary>True once weapons have destroyed the alien device's slot of the impact-site scene.</summary>
    [JsonProperty] public bool AlienCoreDestroyed { get; internal set; }

    /// <summary>
    /// How far its own orbit passes from the target's centre at closest approach, m, before any later push: 0 for the rock aimed at
    /// the target, a piece's closest approach worked out from its orbit when it was made (<see cref="DoomTracking.Encounter"/>).
    /// </summary>
    [JsonProperty] public double BaseMissM { get; internal set; }

    /// <summary>When tracking of its present orbit began: first detection, or the last hit or split (which reset it).</summary>
    [JsonProperty] public DateTime TrackedSince { get; internal set; }

    /// <summary>Spread (1 σ) of its predicted miss distance when tracking began, m; 0: the data file's starting spread.</summary>
    [JsonProperty] public double UncertaintyStartM { get; internal set; }

    /// <summary>
    /// 0..1: 1 - energy delivered so far / (Q*D,eff × current mass), floored at 0. Only a single hit at or above Q*D,eff splits the rock
    /// (<see cref="DoomAsteroidDamage"/>); hits below it add up here as wear, for display.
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
        LateDiscoveryDate = other.LateDiscoveryDate;
        LateDiscoveryBy = other.LateDiscoveryBy;
        NpcSightingBy = other.NpcSightingBy;
        NpcSightingOn = other.NpcSightingOn;
        AlienCoreDestroyed = other.AlienCoreDestroyed;
        BaseMissM = other.BaseMissM;
        TrackedSince = other.TrackedSince;
        UncertaintyStartM = other.UncertaintyStartM;
    }

    public override object Clone() => new DoomsdayAsteroidDB(this);
}
