using System;
using System.Collections.Generic;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>The state of a missile at the moment it detonates: the input to <see cref="MissileImpactBuilder.Build"/>.</summary>
    public sealed class MissileDetonationContext
    {
        public int MissileEntityId { get; init; }
        public int TargetEntityId { get; init; }
        public int LaunchedByEntityId { get; init; }
        public int FactionId { get; init; }
        public int TargetFactionId { get; init; }
        public string? SystemId { get; init; }
        public int MissileCount { get; init; } = 1;
        public MissileDetonationTrigger Trigger { get; init; }
        public DateTime DetonationTime { get; init; }
        public double MissDistance_m { get; init; }
        public Vector3 DetonationPoint_m { get; init; }
        /// <summary>Missile position minus target position at detonation, m.</summary>
        public Vector3 DetonationOffset_m { get; init; }
        public Vector3 RelativeVelocity_ms { get; init; }
        public Vector3 Facing { get; init; }
        public double MissileMass_kg { get; init; }
        public double MissileRadius_m { get; init; }
        public double MissileLength_m { get; init; }
        public IReadOnlyList<MissileWarheadSpec> Warheads { get; init; } = Array.Empty<MissileWarheadSpec>();
        public ulong Seed { get; init; }
        /// <summary>
        /// Ships a bomb-pumped laser may fire at, the target first. Empty: the target alone, from
        /// <see cref="DetonationOffset_m"/> and <see cref="TargetRadius_m"/>.
        /// </summary>
        public IReadOnlyList<MissileLaserTarget> LaserTargets { get; init; } = Array.Empty<MissileLaserTarget>();
        /// <summary>Radius of the target, m. Only read for laser rods when <see cref="LaserTargets"/> is empty.</summary>
        public double TargetRadius_m { get; init; }
    }

    /// <summary>
    /// Turns a detonating missile and its payloads into plain impact descriptors. Deterministic: the only randomness
    /// is fragment directions, drawn from a <see cref="Pcg32Random"/> seeded from the detonation.
    /// </summary>
    public static class MissileImpactBuilder
    {
        public const double TntJoulesPerKg = 4.184e6;

        /// <summary>Gurney velocity sqrt(2E) of TNT, m/s.</summary>
        public const double TntGurneyVelocity_ms = 2440;

        /// <summary>Blast radius = this * (TNT kg)^(1/3), m. Hopkinson-Cranz scaled distance, used as a game constant.</summary>
        public const double BlastScaledDistance = 3.0;

        /// <summary>Speed the detonation products spread at (TNT detonation velocity), m/s. Blast duration = radius / this.</summary>
        public const double DetonationProductSpeed_ms = 6900;

        public const double FragmentDensity_kgm3 = 7850;  // steel
        public const double LinerDensity_kgm3 = 8940;     // copper, as in the ordnance template
        public const double MaxShapedJetSpeed_ms = 12000;
        /// <summary>Jet length over liner slant length.</summary>
        public const double ShapedJetStretch = 2;
        /// <summary>Liner thickness when the payload gives none, as a fraction of the liner radius.</summary>
        public const double DefaultLinerThicknessFraction = 0.02;
        /// <summary>Part of an EFP liner that forms the slug; the rest breaks off as the dish folds.</summary>
        public const double EfpSlugMassFraction = 0.7;
        /// <summary>Fastest an EFP slug leaves the charge, m/s. A dish folds into a slug rather than a stretching jet.</summary>
        public const double MaxEfpSlugSpeed_ms = 3000;
        /// <summary>Resource id of a shaped-charge liner, passed to the damage engine as the projectile material.</summary>
        public const string LinerMaterialKey = "copper";

        /// <summary>How long a bomb-pumped laser pulse lasts, s.</summary>
        public const double LaserPulseDuration_s = 1e-8;

        /// <summary>More fragments than this are grouped: each entry then carries a Count.</summary>
        public const int MaxFragmentEntries = 256;

        /// <summary>Seed of a detonation, from the missile entity and the detonation tick. No clock, no Guid.</summary>
        public static ulong MakeSeed(int missileEntityId, long tick)
        {
            return SeedTree.Mix(SeedTree.Mix(unchecked((ulong)(uint)missileEntityId) ^ 0x4D495353494C4521UL) ^ unchecked((ulong)tick));
        }

        /// <summary>
        /// The impact descriptors of a detonation. On a Contact detonation the body strikes, less the mass of any
        /// armour-piercing penetrators, which strike on their own with their filler (<see cref="BuildPenetrator"/>); an
        /// armour-piercing warhead adds no blast of its own, its filler is the penetrator's. A squash head's blast is a
        /// contact blast on a Contact detonation and a plain one otherwise.
        /// </summary>
        public static MissileDetonationResult Build(MissileDetonationContext ctx)
        {
            bool contact = ctx.Trigger == MissileDetonationTrigger.Contact;
            double penetratorMass = 0;
            foreach (var spec in ctx.Warheads)
            {
                if (spec.Kind == MissileWarheadKind.ArmourPiercing)
                    penetratorMass += Math.Max(0, spec.PenetratorMass_kg);
            }

            var result = new MissileDetonationResult
            {
                MissileEntityId = ctx.MissileEntityId,
                TargetEntityId = ctx.TargetEntityId,
                LaunchedByEntityId = ctx.LaunchedByEntityId,
                FactionId = ctx.FactionId,
                TargetFactionId = ctx.TargetFactionId,
                SystemId = ctx.SystemId,
                MissileCount = ctx.MissileCount,
                Trigger = ctx.Trigger,
                DetonationTime = ctx.DetonationTime,
                MissDistance_m = ctx.MissDistance_m,
                DetonationPoint_m = ctx.DetonationPoint_m,
                DetonationOffset_m = ctx.DetonationOffset_m,
                RelativeVelocity_ms = ctx.RelativeVelocity_ms,
                Facing = ctx.Facing,
                Seed = ctx.Seed,
                Body = contact
                    ? BuildBodyImpact(Math.Max(0, ctx.MissileMass_kg - penetratorMass), ctx.MissileRadius_m, ctx.MissileLength_m,
                        ctx.RelativeVelocity_ms, ctx.DetonationPoint_m, ctx.Facing)
                    : null,
            };

            for (int i = 0; i < ctx.Warheads.Count; i++)
            {
                var spec = ctx.Warheads[i];
                if (spec.Kind == MissileWarheadKind.None)
                    continue;

                if (spec.Kind == MissileWarheadKind.Squash)
                {
                    if (spec.TntEquivalent_kg > 0)
                        result.Blasts.Add(BuildSquashBlast(spec, ctx.DetonationPoint_m, contact));
                }
                else if (spec.Kind == MissileWarheadKind.ArmourPiercing)
                {
                    var penetrator = contact ? BuildPenetrator(spec, ctx.DetonationPoint_m, ctx.Facing, ctx.RelativeVelocity_ms) : null;
                    if (penetrator != null)
                        result.Penetrators.Add(penetrator);
                }
                else if (spec.TntEquivalent_kg > 0)
                {
                    result.Blasts.Add(BuildBlast(spec.TntEquivalent_kg, ctx.DetonationPoint_m));
                }

                if (spec.Kind == MissileWarheadKind.Explosive)
                {
                    ulong seed = SeedTree.Derive(ctx.Seed, "missile-fragments", i);
                    result.Fragments.AddRange(BuildFragments(spec, ctx.DetonationPoint_m, ctx.Facing, ctx.RelativeVelocity_ms, seed));
                }
                else if (spec.Kind == MissileWarheadKind.Shaped)
                {
                    var jet = BuildShapedJet(spec, ctx.DetonationPoint_m, ctx.Facing, ctx.RelativeVelocity_ms);
                    if (jet != null)
                        result.ShapedJets.Add(jet);
                }
                else if (spec.Kind == MissileWarheadKind.BombPumpedLaser)
                {
                    var targets = ctx.LaserTargets.Count > 0
                        ? ctx.LaserTargets
                        : new[] { new MissileLaserTarget(ctx.TargetEntityId, ctx.DetonationOffset_m, ctx.TargetRadius_m) };
                    result.LaserRods.AddRange(BuildLaserRods(spec, targets));
                }
            }

            return result;
        }

        /// <summary>The missile body itself striking the target.</summary>
        public static MissileKineticImpact BuildBodyImpact(double mass_kg, double radius_m, double length_m,
            Vector3 relativeVelocity_ms, Vector3 point_m, Vector3 facing)
        {
            return new MissileKineticImpact
            {
                Source = MissileKineticSource.Body,
                Mass_kg = mass_kg,
                Count = 1,
                Radius_m = radius_m,
                Length_m = length_m,
                RelativeVelocity_ms = relativeVelocity_ms,
                ImpactPoint_m = point_m,
                Direction = MissileGuidance.Facing(Vector3.Zero, relativeVelocity_ms, facing),
            };
        }

        public static MissileBlastImpact BuildBlast(double tntEquivalent_kg, Vector3 center_m)
        {
            double radius = BlastScaledDistance * Math.Cbrt(tntEquivalent_kg);
            return new MissileBlastImpact
            {
                TntEquivalent_kg = tntEquivalent_kg,
                Energy_J = tntEquivalent_kg * TntJoulesPerKg,
                Radius_m = radius,
                Duration_s = radius / DetonationProductSpeed_ms,
                Center_m = center_m,
            };
        }

        /// <summary>
        /// A squash head's blast: <see cref="BuildBlast"/> of its filler, flat on the hull over its pad when
        /// <paramref name="contact"/> (the charge only spreads on the hull it struck).
        /// </summary>
        public static MissileBlastImpact BuildSquashBlast(MissileWarheadSpec spec, Vector3 center_m, bool contact)
        {
            var blast = BuildBlast(spec.TntEquivalent_kg, center_m);
            return new MissileBlastImpact
            {
                TntEquivalent_kg = blast.TntEquivalent_kg,
                Energy_J = blast.Energy_J,
                Radius_m = blast.Radius_m,
                Duration_s = blast.Duration_s,
                Center_m = blast.Center_m,
                IsContact = contact,
                PadRadius_m = contact ? Math.Max(0, spec.PadRadius_m) : 0,
            };
        }

        /// <summary>
        /// An armour-piercing penetrator striking along the missile's line at the closing speed: a steel cylinder of the
        /// spec's mass and radius, carrying its filler as a <see cref="MissileInternalBurst"/>. The case breaks into the
        /// spec's fragments, their total mass capped at the penetrator's, at the Gurney speed of that case mass round the
        /// filler. Null without a penetrator mass.
        /// </summary>
        public static MissileKineticImpact? BuildPenetrator(MissileWarheadSpec spec, Vector3 point_m, Vector3 facing, Vector3 relativeVelocity_ms)
        {
            double mass = spec.PenetratorMass_kg;
            if (mass <= 0)
                return null;

            double radius = spec.PenetratorRadius_m > 0 ? spec.PenetratorRadius_m : Math.Cbrt(mass / (2 * Math.PI * FragmentDensity_kgm3));
            double length = mass / (FragmentDensity_kgm3 * Math.PI * radius * radius);

            int fragments = Math.Max(0, (int)Math.Round(spec.FragmentCount));
            double fragmentMass = fragments > 0 ? Math.Min(Math.Max(0, spec.FragmentMass_kg), mass / fragments) : 0;
            double tnt = Math.Max(0, spec.TntEquivalent_kg);

            return new MissileKineticImpact
            {
                Source = MissileKineticSource.Penetrator,
                Mass_kg = mass,
                Count = 1,
                Radius_m = radius,
                Length_m = length,
                RelativeVelocity_ms = relativeVelocity_ms,
                ImpactPoint_m = point_m,
                Direction = MissileGuidance.Facing(Vector3.Zero, relativeVelocity_ms, facing),
                InternalBurst = new MissileInternalBurst
                {
                    TntEquivalent_kg = tnt,
                    Energy_J = tnt * TntJoulesPerKg,
                    FuzeDelay_s = Math.Max(0, spec.FuzeDelay_s),
                    FragmentCount = fragmentMass > 0 ? fragments : 0,
                    FragmentMass_kg = fragmentMass,
                    FragmentSpeed_ms = fragmentMass > 0 ? FragmentSpeed_ms(fragmentMass * fragments, tnt) : 0,
                },
            };
        }

        /// <summary>Gurney speed of a spherical charge with case mass M around charge mass C: G / sqrt(M/C + 3/5).</summary>
        public static double FragmentSpeed_ms(double caseMass_kg, double tntEquivalent_kg)
        {
            if (tntEquivalent_kg <= 0)
                return 0;
            return TntGurneyVelocity_ms / Math.Sqrt(caseMass_kg / tntEquivalent_kg + 0.6);
        }

        /// <summary>
        /// Radius of one HE/frag fragment, m: a round steel ball (a BB) of <paramref name="mass_kg"/>,
        /// r = cbrt(3 m / (4 pi rho)) at <see cref="FragmentDensity_kgm3"/>.
        /// </summary>
        public static double FragmentRadius_m(double mass_kg)
            => Math.Cbrt(3 * Math.Max(0, mass_kg) / (4 * Math.PI * FragmentDensity_kgm3));

        /// <summary>
        /// Fragments thrown uniformly over the spherical cap of the warhead cone (half-angle = FragmentConeAngle / 2)
        /// around <paramref name="axis"/>. Each fragment is a round steel ball (<see cref="FragmentRadius_m"/>; its
        /// length is its diameter), not a rod. Total fragment mass is FragmentMass * FragmentCount exactly; above
        /// <see cref="MaxFragmentEntries"/> fragments the entries are grouped and carry a Count.
        /// </summary>
        public static List<MissileKineticImpact> BuildFragments(MissileWarheadSpec spec, Vector3 point_m, Vector3 axis,
            Vector3 relativeVelocity_ms, ulong seed)
        {
            var list = new List<MissileKineticImpact>();
            if (spec.FragmentMass_kg <= 0 || spec.FragmentCount <= 0)
                return list;

            int n = Math.Max(1, (int)Math.Round(spec.FragmentCount));
            double totalMass = spec.FragmentMass_kg * spec.FragmentCount;
            double massEach = totalMass / n;
            double speed = FragmentSpeed_ms(totalMass, spec.TntEquivalent_kg);
            double radius = FragmentRadius_m(massEach);

            double halfAngle = Math.Clamp(spec.FragmentConeAngle_deg * 0.5, 0, 180) * Math.PI / 180;
            double cosMax = Math.Cos(halfAngle);
            var (ax, u, w) = Basis(axis);

            int entries = Math.Min(n, MaxFragmentEntries);
            int perEntry = n / entries;
            int extra = n % entries;

            var rng = new Pcg32Random(seed);
            for (int i = 0; i < entries; i++)
            {
                double cosT = 1 - rng.NextDouble() * (1 - cosMax);
                double sinT = Math.Sqrt(Math.Max(0, 1 - cosT * cosT));
                double phi = 2 * Math.PI * rng.NextDouble();
                Vector3 dir = ax * cosT + u * (sinT * Math.Cos(phi)) + w * (sinT * Math.Sin(phi));
                Vector3 vel = relativeVelocity_ms + dir * speed;

                list.Add(new MissileKineticImpact
                {
                    Source = MissileKineticSource.Fragment,
                    Mass_kg = massEach,
                    Count = perEntry + (i < extra ? 1 : 0),
                    Radius_m = radius,
                    Length_m = 2 * radius,
                    RelativeVelocity_ms = vel,
                    ImpactPoint_m = point_m,
                    Direction = MissileGuidance.Facing(Vector3.Zero, vel, dir),
                });
            }

            return list;
        }

        /// <summary>
        /// The shaped-charge jet, from steady-state (Birkhoff) collapse with the collapse angle taken as the liner
        /// half-angle a = atan(R/H): liner mass m = rho pi R s t (s = slant), collapse speed V0 = G / sqrt(m/C + 1/3),
        /// jet speed V0 cot(a/2) (capped), jet mass m sin^2(a/2), jet length = s * stretch.
        /// An EFP liner (<see cref="LinerShapes.EFP"/>) folds into one compact slug instead: <see cref="EfpSlugMassFraction"/>
        /// of the liner at V0 (at most <see cref="MaxEfpSlugSpeed_ms"/>), as long as it is wide.
        /// </summary>
        public static MissileKineticImpact? BuildShapedJet(MissileWarheadSpec spec, Vector3 point_m, Vector3 axis, Vector3 relativeVelocity_ms)
        {
            double r = spec.LinerRadius_m;
            double h = spec.LinerHeight_m;
            double c = spec.TntEquivalent_kg;
            if (r <= 0 || h <= 0 || c <= 0)
                return null;

            double t = spec.LinerThickness_m > 0 ? spec.LinerThickness_m : r * DefaultLinerThicknessFraction;
            double alpha = Math.Atan(r / h);
            double slant = Math.Sqrt(r * r + h * h);
            double linerMass = LinerDensity_kgm3 * Math.PI * r * slant * t;

            double v0 = TntGurneyVelocity_ms / Math.Sqrt(linerMass / c + 1.0 / 3.0);
            var (ax, _, _) = Basis(axis);

            if (spec.LinerShape == LinerShapes.EFP)
            {
                double slugMass = linerMass * EfpSlugMassFraction;
                double slugSpeed = Math.Min(v0, MaxEfpSlugSpeed_ms);
                double slugRadius = Math.Cbrt(slugMass / (2 * Math.PI * LinerDensity_kgm3)); // a cylinder 2r long
                Vector3 slugVel = relativeVelocity_ms + ax * slugSpeed;
                return new MissileKineticImpact
                {
                    Source = MissileKineticSource.EfpSlug,
                    Mass_kg = slugMass,
                    Count = 1,
                    Radius_m = slugRadius,
                    Length_m = 2 * slugRadius,
                    RelativeVelocity_ms = slugVel,
                    ImpactPoint_m = point_m,
                    Direction = MissileGuidance.Facing(Vector3.Zero, slugVel, ax),
                };
            }

            double jetSpeed = Math.Min(v0 / Math.Tan(alpha / 2), MaxShapedJetSpeed_ms);
            double sinHalf = Math.Sin(alpha / 2);
            double jetMass = linerMass * sinHalf * sinHalf;
            double jetLength = slant * ShapedJetStretch;
            double jetRadius = Math.Sqrt(jetMass / (LinerDensity_kgm3 * Math.PI * jetLength));

            Vector3 vel = relativeVelocity_ms + ax * jetSpeed;
            return new MissileKineticImpact
            {
                Source = MissileKineticSource.ShapedJet,
                Mass_kg = jetMass,
                Count = 1,
                Radius_m = jetRadius,
                Length_m = jetLength,
                RelativeVelocity_ms = vel,
                ImpactPoint_m = point_m,
                Direction = MissileGuidance.Facing(Vector3.Zero, vel, ax),
            };
        }

        /// <summary>
        /// Spot radius of a laser rod at <paramref name="standoff_m"/> from the rod, m: the rod's own radius plus the
        /// divergence half-angle times the distance.
        /// </summary>
        public static double LaserSpotRadius_m(double rodRadius_m, double divergence_rad, double standoff_m)
        {
            return Math.Max(0, rodRadius_m) + Math.Max(0, divergence_rad) * Math.Max(0, standoff_m);
        }

        /// <summary>
        /// Part of a spot of radius <paramref name="spotRadius_m"/> that lands on a ship of radius
        /// <paramref name="targetRadius_m"/>: 1 while the spot is smaller than the ship, then (ship / spot)^2.
        /// </summary>
        public static double LaserCaptureFraction(double spotRadius_m, double targetRadius_m)
        {
            if (targetRadius_m <= 0)
                return 0;
            if (spotRadius_m <= targetRadius_m)
                return 1;
            double f = targetRadius_m / spotRadius_m;
            return f * f;
        }

        /// <summary>
        /// The rods of a bomb-pumped laser, shared out in turn over the ships in reach (hull no further than
        /// <see cref="MissileWarheadSpec.MaxStandoff_m"/>), in the order given: rod i goes to the i-th ship in reach,
        /// round again. No ship in reach: no rods. Each rod carries its emitted energy times the capture fraction of its
        /// spot at that ship.
        /// </summary>
        public static List<MissileLaserRod> BuildLaserRods(MissileWarheadSpec spec, IReadOnlyList<MissileLaserTarget> targets)
        {
            var rods = new List<MissileLaserRod>();
            if (spec.RodCount <= 0 || spec.EnergyPerRod_J <= 0)
                return rods;

            var inReach = new List<(MissileLaserTarget target, double standoff)>();
            foreach (var t in targets)
            {
                double standoff = Math.Max(0, t.Offset_m.Length() - t.Radius_m);
                if (standoff <= spec.MaxStandoff_m)
                    inReach.Add((t, standoff));
            }
            if (inReach.Count == 0)
                return rods;

            double emitted = spec.EnergyPerRod_J;
            for (int i = 0; i < spec.RodCount; i++)
            {
                var (t, standoff) = inReach[i % inReach.Count];
                double spot = LaserSpotRadius_m(spec.RodRadius_m, spec.Divergence_rad, standoff);
                double length = t.Offset_m.Length();
                rods.Add(new MissileLaserRod
                {
                    TargetEntityId = t.EntityId,
                    EmittedEnergy_J = emitted,
                    Energy_J = emitted * LaserCaptureFraction(spot, t.Radius_m),
                    Standoff_m = standoff,
                    SpotRadius_m = spot,
                    Wavelength_nm = spec.Wavelength_nm,
                    Duration_s = LaserPulseDuration_s,
                    Offset_m = t.Offset_m,
                    Direction = length > 0 ? t.Offset_m / -length : Vector3.Zero,
                });
            }
            return rods;
        }

        /// <summary>A right-handed orthonormal basis (axis, u, w), the same for the same axis.</summary>
        internal static (Vector3 axis, Vector3 u, Vector3 w) Basis(Vector3 axis)
        {
            Vector3 a = MissileGuidance.Facing(axis, Vector3.Zero, Vector3.UnitX);
            Vector3 helper = Math.Abs(a.X) < 0.9 ? Vector3.UnitX : Vector3.UnitY;
            Vector3 u = Vector3.Normalise(Vector3.Cross(a, helper));
            Vector3 w = Vector3.Cross(a, u);
            return (a, u, w);
        }
    }
}
