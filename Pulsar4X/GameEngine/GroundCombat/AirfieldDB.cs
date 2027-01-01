using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.GroundCombat;

/// <summary>A facility of a colony that aircraft fly from.</summary>
public class AirfieldAtb : IComponentDesignAttribute
{
    /// <summary>How many aircraft can be based there.</summary>
    [JsonProperty] public int Stands { get; internal set; }

    [JsonConstructor]
    private AirfieldAtb() { }

    public AirfieldAtb(double stands) => Stands = (int)stands;

    public AirfieldAtb(AirfieldAtb db) => Stands = db.Stands;

    public string AtbName() => "Airfield";
    public string AtbDescription() => $"Aircraft Stands: {Stands}";

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.HasDataBlob<AirfieldDB>())
            parentEntity.SetDataBlob(new AirfieldDB());
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    /// <summary>Air groups that have no stand any more stay on the ground, until there is one again or they are sent elsewhere.</summary>
    public void OnComponentRemoved(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (parentEntity.TryGetDataBlob<AirfieldDB>(out var airfield) && airfield.Groups.Count == 0 && Airfields.StandsOf(parentEntity) == 0)
            parentEntity.RemoveDataBlob<AirfieldDB>();
    }
}

/// <summary>Aircraft of one kind that are based at a colony and fly together.</summary>
public sealed class AirGroup
{
    /// <summary>Its number at its base, from 1; none is used twice.</summary>
    public int Number { get; init; }
    public int FactionId { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Its aircraft, without those that were lost, and the fuel and munitions that the base holds for it.</summary>
    public GroupState Group { get; set; } = null!;
    /// <summary>When it can fly: it is being raised, rearmed, or is on its way to another base. Null when it can now.</summary>
    public DateTime? ReadyAt { get; set; }
    /// <summary>The battle that it flies to in the window that is open now, or -1.</summary>
    public int BattleId { get; set; } = -1;
    /// <summary>It flies to every battle in its reach. Otherwise it stays at its base.</summary>
    public bool StandsBy { get; set; } = true;

    [JsonIgnore] public int Aircraft => Group.Members.Sum(m => m.Count);
}

/// <summary>The air groups at a colony. The facilities that have the room for them are components (<see cref="AirfieldAtb"/>).</summary>
public class AirfieldDB : BaseDataBlob
{
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<AirGroup> Groups { get; internal set; } = new();
    [JsonProperty] internal int LastNumber { get; set; }
    /// <summary>When a group is next ready. An interrupt of any other time is out of date.</summary>
    [JsonProperty] internal DateTime? NextEvent { get; set; }

    public AirfieldDB() { }

    public override object Clone() => new AirfieldDB { Groups = GroundBattleJson.Copy(Groups), LastNumber = LastNumber, NextEvent = NextEvent };
}

/// <summary>Runs when an air group is ready (<see cref="AirfieldDB.NextEvent"/>).</summary>
public class AirfieldProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime) => Airfields.Goes(entity, atDateTime);
}
