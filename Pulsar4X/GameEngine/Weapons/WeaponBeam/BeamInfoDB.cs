using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons;
public class BeamInfoDB : BaseDataBlob
{
    public enum BeamStates
    {
        Fired,
        AtTarget,
        HitTarget,
        MissedTarget
    };

    public BeamStates BeamState;
    /// <summary>Wavelength of the beam, nm.</summary>
    public double WavelengthNm;
    /// <summary>Diameter of the optic that fired it, metres (sets the spot size at the target, see <see cref="BeamOptics"/>).</summary>
    public double ApertureM = BeamOptics.DefaultApertureM;
    /// <summary>Beam quality factor M² of the laser that fired it.</summary>
    public double BeamQualityM2 = BeamOptics.DefaultBeamQualityM2;
    public double Energy;
    public double StartingEnergy;
    public int FiredBy;
    public Vector3 VelocityVector;
    public (Vector3, Vector3) Positions;
    public bool HitsTarget;
    public Entity TargetEntity;
    public Vector3 LaunchPosition;
    /// <summary>A strike on a colony: the installation (slot id) aimed at, null for the whole colony.</summary>
    public string? AimSlotId;
    /// <summary>Saves made before the rename called the wavelength "Frequency"; read only.</summary>
    [JsonProperty("Frequency")]
    private double LegacyFrequency { set => WavelengthNm = value; }

    private PositionDB _posDB;
    [JsonIgnore]
    public PositionDB PosDB {
        get
        {
            if (_posDB == null)
            {
                if (!OwningEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                _posDB = positionDB;
            }
            return _posDB;
        }}

    public BeamInfoDB(int launchedBy, Entity targetEntity, bool hitsTarget, double energy)
    {
        FiredBy = launchedBy;
        TargetEntity = targetEntity;
        HitsTarget = hitsTarget;
        BeamState = BeamStates.Fired;
        Energy = energy;
        StartingEnergy = Energy;
    }

    public override object Clone()
    {
        throw new NotImplementedException();
    }
}