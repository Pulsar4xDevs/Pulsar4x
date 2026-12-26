using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Ships;

namespace Pulsar4X.Salvage;

/// <summary>One part of a wreck: the dead ship's slot, its design and its health. Health 0 is a part destroyed in the fight.</summary>
public class WreckPart
{
    [JsonProperty] public string SlotId { get; set; } = "";
    [JsonProperty] public ComponentDesign Design { get; set; } = null!;
    [JsonProperty] public float Health { get; set; }

    /// <summary>Share of a destroyed part's scrap still there, 0..1: decay wears it away.</summary>
    [JsonProperty] public float ScrapShare { get; set; } = 1f;

    /// <summary>Kg of a working part a Thrumbrood creature has eaten so far (<see cref="WreckTakeOrder.Eat"/>); it is gone from the wreck.</summary>
    [JsonProperty] public double EatenKg { get; set; }

    [JsonConstructor]
    public WreckPart() { }

    public WreckPart(string slotId, ComponentDesign design, float health)
    {
        SlotId = slotId;
        Design = design;
        Health = health;
    }

    public WreckPart(WreckPart other) : this(other.SlotId, other.Design, other.Health)
    {
        ScrapShare = other.ScrapShare;
        EatenKg = other.EatenKg;
    }

    /// <summary>True when the part comes out whole (<see cref="WreckRules.IntactPartHealth"/>).</summary>
    [JsonIgnore]
    public bool Intact => Health >= WreckRules.IntactPartHealth;

    /// <summary>
    /// What is left of the part, kg: its mass while it has health (less what a creature ate of it), else the scrap of it
    /// (<see cref="WreckRules.DestroyedPartRemains"/> × <see cref="ScrapShare"/>).
    /// </summary>
    [JsonIgnore]
    public double MassKg => Health > 0 ? Math.Max(0, Design.MassPerUnit - EatenKg) : Design.MassPerUnit * WreckRules.DestroyedPartRemains * ScrapShare;
}

/// <summary>
/// A wreck (docs/plans/wrecks-salvage-spec.md): a neutral body left where a ship died. A lightweight record of what is left, not
/// the dead ship: its parts and their health, its hull, its crew still aboard, its heat and what it was. Its cargo and fuel are
/// in its own <see cref="Pulsar4X.Storage.CargoStorageDB"/>. No damage-engine state is kept (no ShipDamageStateDB).
/// </summary>
public class WreckDB : BaseDataBlob
{
    /// <summary>The dead ship's design, by reference: its outline, its slots, and what it was.</summary>
    [JsonProperty] public ShipDesign Design { get; set; } = null!;

    [JsonProperty] public int FormerOwnerId { get; set; }

    [JsonProperty] public string FormerShipName { get; set; } = "";

    [JsonProperty] public DateTime DiedAt { get; set; }

    /// <summary>Every slot of the dead ship: surviving parts at their health, destroyed ones at 0.</summary>
    [JsonProperty] public List<WreckPart> Parts { get; set; } = new();

    /// <summary>Hull (armour and supports) of the design, whole, kg.</summary>
    [JsonProperty] public double DesignHullMassKg { get; set; }

    /// <summary>Hull left, kg: the design's hull times the integrity at death, less what salvage, shots and decay took.</summary>
    [JsonProperty] public double HullMassKg { get; set; }

    /// <summary>Damaged armour plates and supports at death (as <see cref="Pulsar4X.Damage.ShipArmorDamageDB"/> keeps them), for a claimed hull.</summary>
    [JsonProperty] public Dictionary<string, float> PlateHealth { get; set; } = new();

    /// <summary>Heat 0..1 (<see cref="WreckRules"/>): set at death from its working power, a fire and freshness, then cooling to 0.</summary>
    [JsonProperty] public double Heat { get; set; }

    /// <summary>True while the wreck's power still runs (crew aboard with life support): it cools slowly.</summary>
    [JsonProperty] public bool Active { get; set; }

    /// <summary>When <see cref="Heat"/> was last brought up to date.</summary>
    [JsonProperty] public DateTime HeatAt { get; set; }

    /// <summary>Surviving crew still aboard (the bridge is gone, life support works) and the faction they belong to.</summary>
    [JsonProperty] public int CrewAboard { get; set; }

    [JsonProperty] public int CrewFactionId { get; set; }

    /// <summary>A creature's body: its parts are organs, which give materials only.</summary>
    [JsonProperty] public bool Organic { get; set; }

    /// <summary>Mass at death, kg: decay above the system cap takes a share of it each day.</summary>
    [JsonProperty] public double InitialMassKg { get; set; }

    [JsonConstructor]
    public WreckDB() { }

    public WreckDB(WreckDB other)
    {
        Design = other.Design;
        FormerOwnerId = other.FormerOwnerId;
        FormerShipName = other.FormerShipName;
        DiedAt = other.DiedAt;
        Parts = other.Parts.Select(p => new WreckPart(p)).ToList();
        DesignHullMassKg = other.DesignHullMassKg;
        HullMassKg = other.HullMassKg;
        PlateHealth = new Dictionary<string, float>(other.PlateHealth);
        Heat = other.Heat;
        Active = other.Active;
        HeatAt = other.HeatAt;
        CrewAboard = other.CrewAboard;
        CrewFactionId = other.CrewFactionId;
        Organic = other.Organic;
        InitialMassKg = other.InitialMassKg;
    }

    public override object Clone() => new WreckDB(this);

    /// <summary>Share of the design's hull left, 0..1; 1 for a design with no hull mass.</summary>
    [JsonIgnore]
    public double HullIntegrity => DesignHullMassKg > 0 ? Math.Clamp(HullMassKg / DesignHullMassKg, 0, 1) : 1;
}
