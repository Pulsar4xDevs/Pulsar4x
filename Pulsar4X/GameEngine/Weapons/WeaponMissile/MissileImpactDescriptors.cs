using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json;
using Pulsar4X.DataStructures;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    public enum MissileKineticSource
    {
        Body,
        Fragment,
        ShapedJet,
    }

    /// <summary>
    /// One or more identical projectiles striking the target. Plain data: the damage model reads it, this code never
    /// applies damage itself.
    /// </summary>
    public sealed class MissileKineticImpact
    {
        public MissileKineticSource Source { get; init; }
        /// <summary>Mass of one projectile, kg.</summary>
        public double Mass_kg { get; init; }
        /// <summary>Number of identical projectiles this entry stands for. Total mass = Mass_kg * Count.</summary>
        public int Count { get; init; } = 1;
        public double Radius_m { get; init; }
        public double Length_m { get; init; }
        /// <summary>Projectile velocity minus target velocity, m/s.</summary>
        public Vector3 RelativeVelocity_ms { get; init; }
        /// <summary>Absolute position the projectile leaves from (the detonation point; the missile itself for the body).</summary>
        public Vector3 ImpactPoint_m { get; init; }
        /// <summary>Unit direction of travel relative to the target.</summary>
        public Vector3 Direction { get; init; }

        public double KineticEnergyEach_J => 0.5 * Mass_kg * RelativeVelocity_ms.LengthSquared();
    }

    /// <summary>The explosive blast of a warhead.</summary>
    public sealed class MissileBlastImpact
    {
        public double TntEquivalent_kg { get; init; }
        public double Energy_J { get; init; }
        public double Radius_m { get; init; }
        public double Duration_s { get; init; }
        public Vector3 Center_m { get; init; }
    }

    /// <summary>Everything a missile detonation delivers, handed to <see cref="IMissileImpactSink"/>.</summary>
    public sealed class MissileDetonationResult
    {
        public int MissileEntityId { get; init; }
        public int TargetEntityId { get; init; }
        public int LaunchedByEntityId { get; init; }
        public int FactionId { get; init; }
        public int TargetFactionId { get; init; }
        public string? SystemId { get; init; }
        /// <summary>Missiles in the salvo entity. Every descriptor below is for one missile.</summary>
        public int MissileCount { get; init; } = 1;
        public MissileDetonationTrigger Trigger { get; init; }
        public DateTime DetonationTime { get; init; }
        public double MissDistance_m { get; init; }
        public Vector3 DetonationPoint_m { get; init; }
        /// <summary>Missile velocity minus target velocity at detonation, m/s.</summary>
        public Vector3 RelativeVelocity_ms { get; init; }
        /// <summary>Unit facing of the missile at detonation; warhead cones point along it.</summary>
        public Vector3 Facing { get; init; }
        public ulong Seed { get; init; }

        /// <summary>The missile body striking the target. Only on a Contact detonation.</summary>
        public MissileKineticImpact? Body { get; init; }
        public List<MissileBlastImpact> Blasts { get; init; } = new();
        public List<MissileKineticImpact> Fragments { get; init; } = new();
        public List<MissileKineticImpact> ShapedJets { get; init; } = new();
    }

    public enum MissileWarheadKind
    {
        None,
        Explosive,
        Shaped,
    }

    /// <summary>
    /// A warhead as plain numbers, in SI units, read once from the payload attribute at launch so the missile in
    /// flight (and its save) does not need the component design.
    /// </summary>
    public sealed class MissileWarheadSpec
    {
        [JsonProperty] public MissileWarheadKind Kind;
        [JsonProperty] public TriggerTypes Trigger;
        [JsonProperty] public double TotalMass_kg;
        [JsonProperty] public double TntEquivalent_kg;

        /// <summary>Mass of each fragment, kg.</summary>
        [JsonProperty] public double FragmentMass_kg;
        [JsonProperty] public double FragmentCount;
        /// <summary>Full apex angle of the fragment cone, degrees (180 = hemisphere, 360 = sphere).</summary>
        [JsonProperty] public double FragmentConeAngle_deg;

        [JsonProperty] public double LinerRadius_m;
        /// <summary>Height of the liner cone, m.</summary>
        [JsonProperty] public double LinerHeight_m;
        [JsonProperty] public double LinerThickness_m;

        public static MissileWarheadSpec FromPayload(OrdnancePayloadAtb payload)
        {
            var spec = new MissileWarheadSpec
            {
                Trigger = payload.Trigger,
                TotalMass_kg = payload.Mass,
            };

            if (payload is OrdnanceExplosivePayload explosive)
            {
                spec.Kind = MissileWarheadKind.Explosive;
                spec.TntEquivalent_kg = explosive.ExposiveTnTEQMass;
                spec.FragmentMass_kg = explosive.FragMass;
                spec.FragmentCount = explosive.FragCount;
                spec.FragmentConeAngle_deg = explosive.FragCone;
            }
            else if (payload is OrdnanceShapedPayload shaped)
            {
                // OrdnanceShapedPayload keeps its numbers in private fields (and lives outside this folder), so they
                // are read by name. The template gives liner sizes in mm.
                spec.Kind = MissileWarheadKind.Shaped;
                spec.TntEquivalent_kg = ReadShaped(shaped, "ExposiveTnTEQMass");
                spec.LinerRadius_m = ReadShaped(shaped, "LinerRadius") / 1000;
                spec.LinerHeight_m = ReadShaped(shaped, "LinerDepth") / 1000;
                spec.LinerThickness_m = ReadShaped(shaped, "LinerThickness") / 1000;
            }

            return spec;
        }

        static double ReadShaped(OrdnanceShapedPayload payload, string field)
        {
            var info = typeof(OrdnanceShapedPayload).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (info == null)
                throw new MissingFieldException(nameof(OrdnanceShapedPayload), field);
            return (double)info.GetValue(payload)!;
        }
    }
}
