using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Every Thrumbrood number (backlog item 18, docs/plans/thrumbrood.md). All are placeholders for Tweaker. The faction
/// keeps its own copy (<see cref="ThrumbroodFactionDB.Settings"/>), so a test or a scenario can replace any of them.
/// </summary>
public class ThrumbroodSettings
{
    /// <summary>
    /// How often the processor runs. Static because the processor is made before any faction exists. A daily run at
    /// 12 h shares its instant with the obsolete-design sweep, so it adds no step boundary.
    /// </summary>
    public static TimeSpan ProcessorRunFrequency = TimeSpan.FromDays(1);
    public static TimeSpan ProcessorFirstRunOffset = TimeSpan.FromHours(12);

    public string FactionName = "The Thrumbrood";
    public string Abbreviation = "THB";
    public string LarvaDesignName = "Thrumbrood Larva";

    /// <summary>Armour of the larva design (thickness <see cref="ArmorThickness"/>).</summary>
    public string ArmorId = "plastic-armor";
    public float ArmorThickness = 0f;

    /// <summary>
    /// Cumulative growth mass (kg) at which each stage starts, stage 1 first. Its length is the number of stages (12).
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)] // a load replaces the defaults, not appends to them
    public List<double> StageThresholds_kg = new() { 0, 500, 1_500, 3_500, 7_000, 12_000, 20_000, 32_000, 50_000, 75_000, 110_000, 160_000 };

    /// <summary>The organ each stage's evolution trigger adds, stage 1 first (stage 1 fires at birth). Same length as the thresholds.</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> EvolutionOrgans = new()
    {
        "solar-skin", "ion-drive", "energy-store", "mandibles", "carapace", "sensor-pits",
        "gut", "spine-launcher", "solar-fins", "heat-vents", "brood-sac", "resonance-crown",
    };

    /// <summary>Mass (kg) of an organ when its trigger adds it.</summary>
    public double NewOrganMass_kg = 100;

    /// <summary>A meal is split into chunks of this many kg; each chunk enlarges one existing organ chosen at random.</summary>
    public double EnlargeChunk_kg = 100;

    /// <summary>Days between a queen's spawns.</summary>
    public double SpawnInterval_days = 30;

    /// <summary>Reserve (kg) a queen spends on one larva.</summary>
    public double SpawnMassCost_kg = 400;

    /// <summary>Reserve (kg) a queen gains per day without eating (stand-in for her solar intake).</summary>
    public double QueenReservePerDay_kg = 20;

    /// <summary>Most Thrumbrood of one faction in one system, the queen included.</summary>
    public int MaxPerSystem = 30;

    /// <summary>Days a candidate takes to grow into a queen in a system that has none.</summary>
    public double NewQueenGrowth_days = 365;

    /// <summary>Body density (kg/m³), for the creature's volume from its mass.</summary>
    public double Density_kgm3 = 1_000;

    [JsonIgnore]
    public int StageCount => StageThresholds_kg.Count;
}
