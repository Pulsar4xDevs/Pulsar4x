using System;

namespace Pulsar4X.Salvage;

/// <summary>
/// The numbers of the wreck and salvage rules (docs/plans/wrecks-salvage-spec.md). Jon's finalized spec of 18 Dec 2026 fixes
/// the shares and the cap; the rest are defaults for Tweaker.
/// </summary>
public static class WreckRules
{
    /// <summary>No wreck decays while its system has this many wrecks or fewer (spec item 7, X = 40).</summary>
    public const int MaxWrecksPerSystem = 40;

    /// <summary>Above the cap, each excess wreck loses this share of the mass it was made with, per day (so about 20 days).</summary>
    public const double ExcessDecayPerDay = 0.05;

    /// <summary>A part at or above this health comes out of a wreck whole (spec item 5.1).</summary>
    public const double IntactPartHealth = 0.5;

    /// <summary>
    /// What is left of a destroyed part in a wreck: this share of its mass (spec item 5.2; it was also the raw-material share
    /// before scrap existed).
    /// </summary>
    public const double DestroyedPartRemains = 0.15;

    /// <summary>
    /// Scrap a damaged or destroyed part, or the hull, gives when salvaged: this share of its mass in the wreck, with the
    /// part's build composition (industry-water slice 3; it replaced the 15 % direct raw-material return).
    /// </summary>
    public const double SalvageScrapShare = 0.6;

    /// <summary>A hull at or above this integrity can be claimed (spec item 5).</summary>
    public const double ClaimHullIntegrity = 0.6;

    /// <summary>Research a studied foreign part gives: this share of its tech's cost (spec item 6).</summary>
    public const double ReverseEngineerShare = 0.25;

    /// <summary>A dumped cargo crate is removed this many days after it was thrown clear (spec item 5).</summary>
    public const double CrateLifetimeDays = 365;

    /// <summary>A wreck's albedo: burned and broken, darker than a painted hull (<see cref="Pulsar4X.Sensors.SensorProfileDB.DefaultReflectivity"/>).</summary>
    public const double WreckAlbedo = 0.2;

    /// <summary>Heat of a fresh wreck: the hull itself, still warm from the fight.</summary>
    public const double FreshHeat = 0.3;

    /// <summary>Heat added when the wreck still has working power (life support, a reactor or batteries running).</summary>
    public const double ActiveHeat = 0.5;

    /// <summary>Heat added when a fire was burning aboard at death.</summary>
    public const double FireHeat = 0.2;

    /// <summary>Half-life of a dead wreck's heat, days.</summary>
    public const double ColdHalfLifeDays = 2;

    /// <summary>Half-life of the heat of a wreck whose power still runs (crew aboard, life support on), days.</summary>
    public const double ActiveHalfLifeDays = 20;

    /// <summary>Below this the wreck is cold: its heat is set to 0 and it gives off nothing.</summary>
    public const double ColdHeat = 0.01;

    /// <summary>Infrared a wreck gives off at heat 1, watts per kg of wreck.</summary>
    public const double HeatWattsPerKg = 1.0;

    /// <summary>Temperature of a wreck's infrared at heat 1, kelvin.</summary>
    public const double HeatTemperatureK = 300;

    /// <summary>Energy a hit on a wreck needs to cut away one kg of it, J/kg.</summary>
    public const double ShotJoulesPerKg = 50_000;

    /// <summary>Prize crew a claim moves across: this share of the claimed design's crew, at least one.</summary>
    public const double PrizeCrewShare = 0.25;

    /// <summary>Lifeboat mass per person aboard, kg (the boat, its air and its people).</summary>
    public const double LifeboatKgPerPerson = 200;

    /// <summary>Prize crew for a design that needs <paramref name="crewReq"/> crew.</summary>
    public static int PrizeCrew(int crewReq) => Math.Max(1, (int)Math.Ceiling(crewReq * PrizeCrewShare));
}
