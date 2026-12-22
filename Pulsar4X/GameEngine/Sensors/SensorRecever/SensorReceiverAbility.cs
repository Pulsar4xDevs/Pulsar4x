using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Orbital;

namespace Pulsar4X.Sensors
{
    /// <summary>Where an active sensor's torch points (docs/plans/sensor-rework.md, "Beams and sweeps").</summary>
    public enum SensorPointing
    {
        /// <summary>Sweeps the whole sky once a scan: lights everyone, heard by everyone at main-beam strength. The default.</summary>
        Sweep = 0,
        /// <summary>Held on a cone (<see cref="SensorReceiverAbility.SectorAxis"/>, <see cref="SensorReceiverAbility.SectorHalfAngle_rad"/>).</summary>
        Sector = 1,
        /// <summary>Held on one target (<see cref="SensorReceiverAbility.LockTargetId"/>); falls back to a sweep when it is gone.</summary>
        Lock = 2,
    }

    public class SensorReceiverAbility : ComponentAbilityState
    {
        [JsonProperty]
        public Dictionary<int, SensorReturnValues> CurrentContacts = new ();
        [JsonProperty]
        public Dictionary<int, SensorReturnValues> OldContacts = new ();

        /// <summary>Where the torch points; only an active sensor reads it.</summary>
        [JsonProperty] public SensorPointing Pointing = SensorPointing.Sweep;
        /// <summary>The entity a <see cref="SensorPointing.Lock"/> torch is held on.</summary>
        [JsonProperty] public int LockTargetId = -1;
        /// <summary>Axis of a <see cref="SensorPointing.Sector"/>, absolute direction.</summary>
        [JsonProperty] public Vector3 SectorAxis = new Vector3(1, 0, 0);
        /// <summary>Half-angle of a <see cref="SensorPointing.Sector"/>, rad.</summary>
        [JsonProperty] public double SectorHalfAngle_rad = Math.PI / 6;

        [JsonConstructor]
        private SensorReceiverAbility(){}
        public SensorReceiverAbility(ComponentInstance componentInstance) : base(componentInstance)
        {
        }
    }
}
