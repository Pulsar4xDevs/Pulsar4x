using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons;

/// <summary>
/// One burst of kinetic rounds in flight (<see cref="KineticWeaponAtb"/>). Everything about the shot is fixed when it is
/// fired; <see cref="KineticSalvoProcessor"/> moves it for the map and, at <see cref="ArrivalTime"/>, rolls which rounds hit.
/// </summary>
public class KineticSalvoDB : BaseDataBlob
{
    /// <summary>Entity id of the ship that fired.</summary>
    [JsonProperty] public int FiredBy;
    [JsonProperty] public Entity TargetEntity = Entity.InvalidEntity;
    [JsonProperty] public int Rounds;
    [JsonProperty] public double SlugMassKg;
    [JsonProperty] public double ProjectileRadiusM;

    /// <summary>Resource id of the slug material, passed to the damage engine as the projectile material.</summary>
    [JsonProperty] public string MaterialId = "";

    /// <summary>The slugs' drag coefficient in air, nose first (<see cref="KineticWeaponAtb.DragCoefficient"/>; 0: not given).</summary>
    [JsonProperty] public double DragCoefficient;

    /// <summary>Slug velocity relative to the target, world frame, m/s.</summary>
    [JsonProperty] public Vector3 ImpactVelocity;

    /// <summary>Slug velocity, world frame (for drawing the salvo).</summary>
    [JsonProperty] public Vector3 VelocityVector;
    [JsonProperty] public Vector3 LaunchPosition;
    [JsonProperty] public DateTime FiredAt;
    [JsonProperty] public DateTime ArrivalTime;

    /// <summary>One-sigma miss distance at the target on each axis across the line of fire, m.</summary>
    [JsonProperty] public double SpreadSigmaM;

    /// <summary>The gun's design name, for the event log.</summary>
    [JsonProperty] public string WeaponName = "";

    /// <summary>A strike on a colony: the installation (slot id) aimed at, null for the whole colony.</summary>
    [JsonProperty] public string? AimSlotId;

    PositionDB? _posDB;

    [JsonIgnore]
    public PositionDB PosDB => _posDB ??= (OwningEntity.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB)));

    [JsonConstructor]
    public KineticSalvoDB() { }

    public KineticSalvoDB(KineticSalvoDB db)
    {
        FiredBy = db.FiredBy;
        TargetEntity = db.TargetEntity;
        Rounds = db.Rounds;
        SlugMassKg = db.SlugMassKg;
        ProjectileRadiusM = db.ProjectileRadiusM;
        MaterialId = db.MaterialId;
        DragCoefficient = db.DragCoefficient;
        ImpactVelocity = db.ImpactVelocity;
        VelocityVector = db.VelocityVector;
        LaunchPosition = db.LaunchPosition;
        FiredAt = db.FiredAt;
        ArrivalTime = db.ArrivalTime;
        SpreadSigmaM = db.SpreadSigmaM;
        WeaponName = db.WeaponName;
        AimSlotId = db.AimSlotId;
    }

    public override object Clone() => new KineticSalvoDB(this);
}
