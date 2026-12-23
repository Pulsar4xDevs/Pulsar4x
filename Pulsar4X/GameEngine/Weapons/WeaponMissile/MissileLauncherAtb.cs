using System;
using Pulsar4X.Interfaces;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// A missile tube. Its drive pushes a missile out at <see cref="LaunchVelocity"/>; a missile fits when it is no wider
    /// than <see cref="MaxCalibre"/> and no longer than <see cref="MaxLength"/> (its mass is not limited).
    /// A design from before the drive rework has 0 for the velocity, calibre and length: no limits, and the old kick
    /// (<see cref="LaunchForce"/> / wet mass).
    /// </summary>
    public class MissileLauncherAtb : IComponentDesignAttribute, IFireWeaponInstr
    {
        /// <summary>Most acceleration a missile body takes in the tube, m/s^2. The template's "Structural Limit".</summary>
        public const double StructuralLimit_ms2 = 10000;

        /// <summary>Speed given to a missile no heavier than the design's reference missile, m/s, relative to the ship.</summary>
        public double LaunchVelocity;
        public LauncherDriveTypes DriveType;
        /// <summary>Widest missile it takes, mm.</summary>
        public double MaxCalibre;
        /// <summary>Longest missile it takes, and the stroke the drive pushes over, m.</summary>
        public double MaxLength;
        /// <summary>Drive pressure on the bore, N.</summary>
        public double LaunchForce;
        /// <summary>Seconds between launches.</summary>
        public double ReloadTime;

        public MissileLauncherAtb()
        {
        }

        public MissileLauncherAtb(double launchVelocity, double driveType, double maxCalibre, double maxLength, double launchForce, double reloadTime)
        {
            LaunchVelocity = launchVelocity;
            DriveType = (LauncherDriveTypes)(int)driveType;
            MaxCalibre = maxCalibre;
            MaxLength = maxLength;
            LaunchForce = launchForce;
            ReloadTime = reloadTime;
        }

        public string WeaponType => "Missile Launcher";

        public void SetWeaponState(WeaponState state)
        {
            state.WeaponType = WeaponType;
            state.WeaponStats = new (string name, double value, ValueTypeStruct valueType)[6];
            state.WeaponStats[0] = ("Launch Velocity:", LaunchVelocity, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Velocity, ValueTypeStruct.ValueSizes.BaseUnit));
            state.WeaponStats[1] = ("Drive Type: " + DriveType, (int)DriveType, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Number, ValueTypeStruct.ValueSizes.BaseUnit));
            state.WeaponStats[2] = ("Launch Force:", LaunchForce, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Force, ValueTypeStruct.ValueSizes.BaseUnit));
            state.WeaponStats[3] = ("Max Calibre:", MaxCalibre, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Distance, ValueTypeStruct.ValueSizes.Milli));
            state.WeaponStats[4] = ("Max Length:", MaxLength, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Distance, ValueTypeStruct.ValueSizes.BaseUnit));
            state.WeaponStats[5] = ("Reload Time (s):", ReloadTime, new ValueTypeStruct(ValueTypeStruct.ValueTypes.Number, ValueTypeStruct.ValueSizes.BaseUnit));
        }

        /// <summary>
        /// A missile fits when its body (<see cref="OrdnanceDesign.BodyDiameter_m"/>, <see cref="OrdnanceDesign.BodyLength_m"/>)
        /// is no wider than <see cref="MaxCalibre"/> and no longer than <see cref="MaxLength"/>. Mass is not checked.
        /// A limit of 0 (a design from before the rework) is not checked.
        /// </summary>
        public bool CanLoadOrdnance(OrdnanceDesign ordnanceDesign)
        {
            if (ordnanceDesign == null)
                return false;
            // A hair of slack so a missile sized exactly to the tube is not refused by rounding.
            const double slack = 1e-9;
            if (MaxCalibre > 0 && ordnanceDesign.BodyDiameter_m * 1000 > MaxCalibre * (1 + slack))
                return false;
            if (MaxLength > 0 && ordnanceDesign.BodyLength_m > MaxLength * (1 + slack))
                return false;
            return true;
        }

        /// <summary>
        /// Speed this launcher gives a missile of <paramref name="wetMass_kg"/>, m/s: <see cref="LaunchVelocity"/>, or less
        /// when the missile is too heavy for the drive to get it there. The drive does the work of its force (held to the
        /// structural limit of the missile) over the tube length: v = min(LaunchVelocity, sqrt(2 F_eff L / m)) with
        /// F_eff = min(LaunchForce, m x <see cref="StructuralLimit_ms2"/>). A design from before the rework
        /// (no velocity) gives LaunchForce / mass, as before.
        /// </summary>
        public double LaunchSpeedFor(double wetMass_kg)
        {
            if (wetMass_kg <= 0)
                return 0;
            if (LaunchVelocity <= 0)
                return LaunchForce / wetMass_kg;
            if (MaxLength <= 0 || LaunchForce <= 0)
                return LaunchVelocity;
            double force = Math.Min(LaunchForce, wetMass_kg * StructuralLimit_ms2);
            return Math.Min(LaunchVelocity, Math.Sqrt(2 * force * MaxLength / wetMass_kg));
        }

        /// <summary>Without a launcher's state nothing fires: the loaded missile is per launcher (<see cref="WeaponState.AssignedOrdnance"/>).</summary>
        public void FireWeapon(Entity launchingEntity, Entity tgtEntity, int count) { }

        /// <summary>
        /// Launches the missile this launcher is loaded with (<see cref="WeaponState.AssignedOrdnance"/>) on the track of
        /// its fire control (its <see cref="WeaponState.ParentState"/>), which the missile's data link then follows.
        /// </summary>
        public void FireWeapon(Entity launchingEntity, Entity tgtEntity, int count, WeaponState state)
        {
            var fc = state.ParentState as FireControlAbilityState;
            MissileProcessor.LaunchMissile(launchingEntity, tgtEntity, this, state.AssignedOrdnance!, count, fc?.Track, fc?.ID, fc?.AimSlotId, fc?.GroundStrikeAt);
        }

        /// <summary>
        /// The missile loaded in the launcher of <paramref name="state"/> can reach the fire control's track
        /// (<see cref="MissileProcessor.InLaunchRange"/>): its Δv and the track's age set the range. True with no missile
        /// loaded (nothing will launch anyway).
        /// </summary>
        public bool InLaunchRange(Entity launchingEntity, FireControlTrack track, WeaponState state)
        {
            var ordnance = state.AssignedOrdnance;
            if (ordnance == null || !launchingEntity.Manager!.TryGetGlobalEntityById(track.TargetId, out var target) || !target.IsValid)
                return true;
            return MissileProcessor.InLaunchRange(launchingEntity, this, ordnance, track.Estimate, target, out _, (state.ParentState as FireControlAbilityState)?.GroundStrikeAt);
        }

        /// <summary>
        /// The missile loaded in the launcher of <paramref name="state"/> can reach a colony below the horizon: it has ground attack
        /// guidance and a launch plan onto it (<see cref="GroundAttackGuidance.PlanFor"/>).
        /// </summary>
        public bool ReachesOverHorizon(Entity launchingEntity, Entity target, WeaponState state)
        {
            var ordnance = state.AssignedOrdnance;
            return ordnance != null && GroundAttackGuidance.PlanFor(launchingEntity, target, ordnance, LaunchSpeedFor(ordnance.WetMass),
                (state.ParentState as FireControlAbilityState)?.GroundStrikeAt) != null;
        }

        public float ToHitChance(Entity launchingEntity, Entity tgtEntity)
        {
            //should change this to 1 or 0 depending if the missile is "in range"
            //ie can actualy reach the target with the given amount of fuel on board.
            return 1;
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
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
            return "Missile Launcher";
        }

        public string AtbDescription()
        {

            return " ";
        }
    }
}
