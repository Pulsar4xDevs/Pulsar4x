using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using System;
using Pulsar4X.Engine;
using Pulsar4X.Components;
using Pulsar4X.Interfaces;
using Pulsar4X.DataStructures;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.Movement;

namespace Pulsar4X.Weapons
{
    public class GenericBeamWeaponAtb : IComponentDesignAttribute, IFireWeaponInstr
    {
        [JsonProperty]
        public double MaxRange { get; internal set; }

        [JsonProperty]
        public double WaveLength { get; internal set; } = 700;

        [JsonProperty]
        public int Energy { get; internal set; }

        /// <summary>Diameter of the output lens or mirror, metres. Old designs without one get <see cref="BeamOptics.DefaultApertureM"/>.</summary>
        [JsonProperty]
        public double ApertureM { get; internal set; } = BeamOptics.DefaultApertureM;

        /// <summary>Beam quality factor M² (1 is a perfect beam). Old designs without one get <see cref="BeamOptics.DefaultBeamQualityM2"/>.</summary>
        [JsonProperty]
        public double BeamQualityM2 { get; internal set; } = BeamOptics.DefaultBeamQualityM2;

        public double LenPerPulseInSeconds = 1;

        public double BeamSpeed { get; internal set; } = UniversalConstants.Units.SpeedOfLightInMetresPerSecond; //299792458 is speed of light.
        public float BaseHitChance { get; internal set; } = 0.95f;

        public GenericBeamWeaponAtb() { }

        public GenericBeamWeaponAtb(double maxRange, double waveLen, double jules)
        {
            MaxRange = maxRange;
            WaveLength = waveLen;
            Energy = (int)jules;
        }

        /// <param name="apertureM">Lens diameter, metres.</param>
        /// <param name="beamQualityM2">M², 1 or more.</param>
        public GenericBeamWeaponAtb(double maxRange, double waveLen, double jules, double apertureM, double beamQualityM2)
            : this(maxRange, waveLen, jules)
        {
            ApertureM = apertureM;
            BeamQualityM2 = beamQualityM2;
        }

        public GenericBeamWeaponAtb(GenericBeamWeaponAtb db)
        {
            MaxRange = db.MaxRange;
            WaveLength = db.WaveLength;
            Energy = db.Energy;
            ApertureM = db.ApertureM;
            BeamQualityM2 = db.BeamQualityM2;
        }

        /*
        public override object Clone()
        {
            return new GenericBeamWeaponAtb(this);
        }*/

        public string WeaponType => "Beam";

        public void SetWeaponState(WeaponState state)
        {
            state.WeaponType = WeaponType;
            state.WeaponStats = new (string name, double value, ValueTypeStruct valueType)[5];
            state.WeaponStats[0] = ("Max Range:", MaxRange, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Distance, ValueTypeStruct.ValueSizes.BaseUnit));
            state.WeaponStats[1] = ("Wavelength:", WaveLength, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Distance, ValueTypeStruct.ValueSizes.Nano));
            state.WeaponStats[2] = ("Power:", Energy, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Power, ValueTypeStruct.ValueSizes.BaseUnit));
            state.WeaponStats[3] = ("Aperture:", ApertureM, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Distance, ValueTypeStruct.ValueSizes.BaseUnit));
            state.WeaponStats[4] = ("Beam Quality (M²):", BeamQualityM2, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Number, ValueTypeStruct.ValueSizes.BaseUnit));
        }

        public bool CanLoadOrdnance(OrdnanceDesign ordnanceDesign)
        {
            return false;
        }

        public void FireWeapon(Entity launchingEntity, Entity tgtEntity, int count)
        {

            var beamLen = Math.Min(1, count * LenPerPulseInSeconds); //our beam can't be longer than the time period.

            BeamWeaponProcessor.FireBeamWeapon(launchingEntity, tgtEntity, true, Energy, WaveLength, BeamSpeed, beamLen, ApertureM, BeamQualityM2);
        }

        /// <summary>Fires one pulse, as <see cref="FireWeapon(Entity, Entity, int)"/>, and notes it in the ship's log under the gun's name.</summary>
        public void FireWeapon(Entity launchingEntity, Entity tgtEntity, int count, WeaponState state)
        {
            // Beams on a battlefield are not modelled yet.
            if (GroundStrike.IsBattle(tgtEntity))
                return;
            if (GroundStrike.IsGroundTarget(tgtEntity))
            {
                // A colony is struck only from orbit over it (see GroundStrike).
                if (!GroundStrike.TryGetGeometry(launchingEntity, tgtEntity, out _))
                    return;
                var beamLen = Math.Min(1, count * LenPerPulseInSeconds);
                var beam = BeamWeaponProcessor.FireBeamWeapon(launchingEntity, tgtEntity, true, Energy, WaveLength, BeamSpeed, beamLen, ApertureM, BeamQualityM2);
                if (!beam.TryGetDataBlob<BeamInfoDB>(out var beamInfoDB)) throw new KeyNotFoundException(nameof(BeamInfoDB));
                beamInfoDB.AimSlotId = GroundStrike.AimOf(state);
            }
            else
                FireWeapon(launchingEntity, tgtEntity, count);
            string name = state?.ComponentInstance?.Design?.Name ?? "beam weapon";
            ShipCombatLog.NoteWeaponFired(launchingEntity, tgtEntity, name, 1, "pulse", launchingEntity.StarSysDateTime);
        }

        public float ToHitChance(Entity launchingEntity, Entity tgtEntity)
        {
            var launchPos = MoveMath.GetAbsolutePosition(launchingEntity);
            var tgtPos = MoveMath.GetAbsolutePosition(tgtEntity);
            double range = Math.Abs((launchPos - tgtPos).Length());

            //var ttt = BeamWeapnProcessor.TimeToTarget(range, launchingEntity.))
            //tempory timetotarget
            double ttt = range / BeamSpeed; //this should be the closing speed (ie the velocity of the two, the beam speed and the range)
            double missChance = ttt * ( 1 - BaseHitChance);
            return (float)(1 - missChance);
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (!parentEntity.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            if (!parentEntity.HasDataBlob<FireControlAbilityDB>())
            {
                var fcdb = new FireControlAbilityDB();
                parentEntity.SetDataBlob(fcdb);
            }

            if (!componentInstance.HasAblity<WeaponState>())
            {
                var wpnState = new WeaponState(componentInstance, this);
                SetWeaponState(wpnState);
                componentInstance.SetAbilityState<WeaponState>(wpnState);
            }
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {

        }

        public string AtbName()
        {
            return "Generic Beam Weapon";
        }

        public string AtbDescription()
        {
            return "";
        }

    }
}
