using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.DataStructures;
using Pulsar4X.Components;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    public enum MissileKineticSource
    {
        Body,
        Fragment,
        ShapedJet,
        /// <summary>The slug of an explosively formed penetrator (an EFP liner).</summary>
        EfpSlug,
        /// <summary>An armour-piercing penetrator; carries its filler as <see cref="MissileKineticImpact.InternalBurst"/>.</summary>
        Penetrator,
    }

    /// <summary>The filler a penetrator carries, going off after a delay inside whatever it struck.</summary>
    public sealed class MissileInternalBurst
    {
        public double TntEquivalent_kg { get; init; }
        public double Energy_J { get; init; }
        /// <summary>Time from the penetrator meeting the hull to the burst, s.</summary>
        public double FuzeDelay_s { get; init; }
        /// <summary>Fragments the case breaks into, thrown out evenly round the burst.</summary>
        public int FragmentCount { get; init; }
        public double FragmentMass_kg { get; init; }
        /// <summary>Gurney speed of the fragments relative to the penetrator, m/s.</summary>
        public double FragmentSpeed_ms { get; init; }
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
        /// <summary>The filler of a <see cref="MissileKineticSource.Penetrator"/>; null for everything else.</summary>
        public MissileInternalBurst? InternalBurst { get; init; }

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
        /// <summary>A squash head that went off flat on the hull (a contact detonation of <see cref="MissileWarheadKind.Squash"/>).</summary>
        public bool IsContact { get; init; }
        /// <summary>Radius of the pad a squash head spreads over, m.</summary>
        public double PadRadius_m { get; init; }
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
        /// <summary>Missile position minus target position at detonation, m. Its length is <see cref="MissDistance_m"/>.</summary>
        public Vector3 DetonationOffset_m { get; init; }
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
        /// <summary>Armour-piercing penetrators (only on a Contact detonation), each carrying its filler.</summary>
        public List<MissileKineticImpact> Penetrators { get; init; } = new();
        /// <summary>Bomb-pumped laser rods, each aimed at one ship (not only the target). For one missile, like the rest.</summary>
        public List<MissileLaserRod> LaserRods { get; init; } = new();
    }

    /// <summary>A ship a bomb-pumped laser can fire at: its id, burst position minus its centre, and its radius.</summary>
    public readonly record struct MissileLaserTarget(int EntityId, Vector3 Offset_m, double Radius_m);

    /// <summary>One X-ray laser rod fired at one ship by a bomb-pumped laser.</summary>
    public sealed class MissileLaserRod
    {
        public int TargetEntityId { get; init; }
        /// <summary>Energy the rod emits, J.</summary>
        public double EmittedEnergy_J { get; init; }
        /// <summary>Energy that lands on the ship, J: the emitted energy times the part of the spot the ship covers.</summary>
        public double Energy_J { get; init; }
        /// <summary>Distance from the burst to the hull, m.</summary>
        public double Standoff_m { get; init; }
        /// <summary>Spot radius at the hull, m, before it is cut to the ship's radius.</summary>
        public double SpotRadius_m { get; init; }
        public double Wavelength_nm { get; init; }
        public double Duration_s { get; init; }
        /// <summary>Burst position minus the ship's centre, m.</summary>
        public Vector3 Offset_m { get; init; }
        /// <summary>Unit direction from the burst to the ship's centre.</summary>
        public Vector3 Direction { get; init; }
    }

    public enum MissileWarheadKind
    {
        None,
        Explosive,
        Shaped,
        /// <summary>A bomb-pumped X-ray laser: beam hits, see <see cref="MissileLaserRod"/>.</summary>
        BombPumpedLaser,
        /// <summary>A submunition bay: releases missiles, delivers no damage itself.</summary>
        Submunitions,
        /// <summary>Armour-piercing high explosive: a penetrator whose filler goes off inside after a delay.</summary>
        ArmourPiercing,
        /// <summary>High explosive squash head: a contact charge that throws spall off the inner face of the plate.</summary>
        Squash,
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

        /// <summary>Mass of each fragment, kg. Explosive: the round steel balls (BBs) of the fragment cone. Armour piercing: the case's internal fragments.</summary>
        [JsonProperty] public double FragmentMass_kg;
        [JsonProperty] public double FragmentCount;
        /// <summary>Full apex angle of the fragment cone, degrees (180 = hemisphere, 360 = sphere).</summary>
        [JsonProperty] public double FragmentConeAngle_deg;

        [JsonProperty] public double LinerRadius_m;
        /// <summary>Height of the liner cone, m.</summary>
        [JsonProperty] public double LinerHeight_m;
        [JsonProperty] public double LinerThickness_m;
        /// <summary>Cone (HEAT jet) or EFP (slug). Cone for a missile saved before the option existed.</summary>
        [JsonProperty] public LinerShapes LinerShape = LinerShapes.Cone;

        /// <summary>Armour piercing: the penetrator's mass and radius, and the delay from contact to the burst.</summary>
        [JsonProperty] public double PenetratorMass_kg;
        [JsonProperty] public double PenetratorRadius_m;
        [JsonProperty] public double FuzeDelay_s;

        /// <summary>Squash head: radius of the pad it spreads over, m.</summary>
        [JsonProperty] public double PadRadius_m;

        /// <summary>Bomb-pumped laser: device yield, J.</summary>
        [JsonProperty] public double Yield_J;
        [JsonProperty] public int RodCount;
        [JsonProperty] public double LasingEfficiency;
        [JsonProperty] public double Wavelength_nm;
        /// <summary>Half-angle beam divergence, radians.</summary>
        [JsonProperty] public double Divergence_rad;
        [JsonProperty] public double RodRadius_m;
        /// <summary>
        /// Proximity fuze range, m: an explosive or shaped warhead's standoff from the electronics suite (or its own, on
        /// a design from before the fuze moved; zero: the default, see <see cref="MissileProcessor.ArmFuzes"/>), a laser's
        /// detonation standoff, or a submunition bay's release range.
        /// </summary>
        [JsonProperty] public double Standoff_m;
        [JsonProperty] public double MaxStandoff_m;

        /// <summary>Submunition bay: the carried design's id and how many.</summary>
        [JsonProperty] public string? SubmunitionDesignId;
        [JsonProperty] public int SubmunitionCount;
        [JsonProperty] public double EjectionSpeed_ms;
        [JsonProperty] public double EjectionCone_deg;
        [JsonProperty] public double RetargetRadius_m;

        /// <summary>Energy each laser rod emits, J.</summary>
        public double EnergyPerRod_J => RodCount > 0 ? Yield_J * LasingEfficiency / RodCount : 0;

        /// <summary>
        /// A copy with <paramref name="share"/> (0..1) of the yield: the explosive's TNT equivalent and a laser device's yield.
        /// A damaged warhead (<see cref="MissileDamage"/>).
        /// </summary>
        public MissileWarheadSpec WithYieldScaled(double share)
        {
            var copy = (MissileWarheadSpec)MemberwiseClone();
            share = Math.Clamp(share, 0, 1);
            copy.TntEquivalent_kg *= share;
            copy.Yield_J *= share;
            return copy;
        }

        /// <summary>
        /// The warheads of a missile made of <paramref name="components"/>, one per payload row, fuzed by the first
        /// electronics suite that sets a fuze (<see cref="ElectronicsSuite.FuzeOf"/>).
        /// </summary>
        public static List<MissileWarheadSpec> FromComponents(IEnumerable<(ComponentDesign design, int count)> components)
        {
            var fuze = ElectronicsSuite.FuzeOf(components);
            var specs = new List<MissileWarheadSpec>();
            foreach (var (component, _) in components)
            {
                foreach (var atb in component.AttributesByType.Values)
                {
                    if (atb is OrdnancePayloadAtb payload)
                        specs.Add(FromPayload(payload, fuze));
                }
            }
            return specs;
        }

        /// <summary>
        /// <see cref="FromPayload(OrdnancePayloadAtb)"/>, fuzed by the electronics suite <paramref name="fuze"/> when it
        /// sets a trigger. HE and shaped charge: the suite's trigger and proximity standoff. Bomb-pumped laser: a Timer
        /// suite fires it by timer, anything else by proximity, both at its own detonation standoff. Submunition bay: the
        /// suite's trigger (it always releases at its release range). APHE and HESH keep their own contact fuzes.
        /// With no suite fuze the payload's own trigger and standoff stand (a design from before the fuze moved).
        /// </summary>
        public static MissileWarheadSpec FromPayload(OrdnancePayloadAtb payload, ElectronicsSuite? fuze)
        {
            var spec = FromPayload(payload);
            if (fuze?.Trigger is not { } trigger)
                return spec;
            switch (spec.Kind)
            {
                case MissileWarheadKind.Explosive:
                case MissileWarheadKind.Shaped:
                    spec.Trigger = trigger;
                    spec.Standoff_m = fuze.ProximityStandoff_m;
                    break;
                case MissileWarheadKind.BombPumpedLaser:
                    spec.Trigger = trigger == TriggerTypes.Timer ? TriggerTypes.Timer : TriggerTypes.Prox;
                    break;
                case MissileWarheadKind.Submunitions:
                    spec.Trigger = trigger;
                    break;
            }
            return spec;
        }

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
                spec.TntEquivalent_kg = explosive.TntEquivalentMass;
                spec.FragmentMass_kg = explosive.FragmentMass;
                spec.FragmentCount = explosive.FragmentCount;
                spec.FragmentConeAngle_deg = explosive.FragmentConeAngle;
                spec.Standoff_m = explosive.ProximityStandoff_m;
            }
            else if (payload is OrdnanceShapedPayload shaped)
            {
                spec.Kind = MissileWarheadKind.Shaped;
                spec.TntEquivalent_kg = shaped.TntEquivalentMass;
                spec.LinerRadius_m = shaped.LinerRadius_mm / 1000;
                spec.LinerHeight_m = shaped.LinerDepth_mm / 1000;
                spec.LinerThickness_m = shaped.LinerThickness_mm / 1000;
                spec.LinerShape = shaped.LinerShape;
                spec.Standoff_m = shaped.ProximityStandoff_m;
            }
            else if (payload is OrdnanceApHePayload aphe)
            {
                spec.Kind = MissileWarheadKind.ArmourPiercing;
                spec.TntEquivalent_kg = aphe.TntEquivalentMass;
                spec.PenetratorMass_kg = aphe.PenetratorMass;
                spec.PenetratorRadius_m = aphe.PenetratorRadius_mm / 1000;
                spec.FuzeDelay_s = aphe.FuzeDelay_ms / 1000;
                spec.FragmentCount = aphe.FragmentCount;
                spec.FragmentMass_kg = aphe.FragmentMass;
            }
            else if (payload is OrdnanceHeshPayload hesh)
            {
                spec.Kind = MissileWarheadKind.Squash;
                spec.TntEquivalent_kg = hesh.TntEquivalentMass;
                spec.PadRadius_m = hesh.PadRadius_mm / 1000;
            }
            else if (payload is OrdnanceBombPumpedLaserPayload laser)
            {
                spec.Kind = MissileWarheadKind.BombPumpedLaser;
                spec.Yield_J = laser.Yield_kt * OrdnanceBombPumpedLaserPayload.JoulesPerKiloton;
                spec.RodCount = laser.RodCount;
                spec.LasingEfficiency = laser.LasingEfficiency;
                spec.Wavelength_nm = laser.Wavelength_nm;
                spec.Divergence_rad = laser.Divergence_urad * 1e-6;
                spec.RodRadius_m = laser.RodRadius_mm / 1000;
                spec.Standoff_m = laser.DetonationStandoff_m;
                spec.MaxStandoff_m = laser.MaxStandoff_m;
            }
            else if (payload is OrdnanceSubmunitionsPayload bay)
            {
                spec.Kind = MissileWarheadKind.Submunitions;
                spec.SubmunitionDesignId = bay.DesignId;
                spec.SubmunitionCount = bay.Count;
                spec.Standoff_m = bay.ReleaseRange_m;
                spec.EjectionSpeed_ms = bay.EjectionSpeed_ms;
                spec.EjectionCone_deg = bay.EjectionCone_deg;
                spec.RetargetRadius_m = bay.RetargetRadius_m;
            }

            return spec;
        }
    }
}
