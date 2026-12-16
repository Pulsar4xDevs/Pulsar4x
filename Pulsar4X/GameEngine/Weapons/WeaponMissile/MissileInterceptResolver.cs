using System;
using System.Collections.Generic;
using Pulsar4X.Engine;

namespace Pulsar4X.Weapons
{
    /// <summary>What one burst did to a missile salvo.</summary>
    /// <param name="Hits">Fragments, jets and bodies that struck a missile of the salvo.</param>
    /// <param name="Kills">Missiles of the salvo destroyed.</param>
    /// <param name="Left">Missiles of the salvo still flying.</param>
    public readonly record struct MissileInterceptOutcome(int Hits, int Kills, int Left);

    /// <summary>
    /// A detonation against a missile salvo instead of a ship (an anti-missile interceptor). The salvo entity stands for
    /// <c>count</c> missiles flying close together, so it is a cluster of that many bodies: a line from the burst hits the
    /// cluster when it passes within <see cref="ClusterRadius_m"/> of its centre, and each line that hits strikes one
    /// member, drawn from a <see cref="Pcg32Random"/> seeded from the detonation. A contact burst strikes one member with
    /// the interceptor's body. Every member keeps the energy that struck it; one that has taken its
    /// <see cref="Toughness_J"/> is destroyed. Blasts do nothing in vacuum to a body this small and are left out.
    /// The same detonation always gives the same outcome.
    /// </summary>
    public static class MissileInterceptResolver
    {
        /// <summary>
        /// Energy that wrecks a missile, per kg of its mass per point of hits-to-kill, J. A missile is thin-skinned: one
        /// 10 g fragment at 3 km/s (45 kJ) wrecks a 30 kg missile of one hit-to-kill. A balance number.
        /// </summary>
        public const double SpecificToughness_Jkg = 1_000;
        /// <summary>Hits-to-kill of a missile whose parts give none.</summary>
        public const double MinHitsToKill = 0.5;

        /// <summary>Energy that destroys a missile of <paramref name="mass_kg"/> whose parts add up to <paramref name="hitsToKill"/>, J.</summary>
        public static double Toughness_J(double mass_kg, double hitsToKill)
            => Math.Max(0, mass_kg) * SpecificToughness_Jkg * Math.Max(MinHitsToKill, hitsToKill);

        /// <summary>
        /// Radius of the sphere a salvo of <paramref name="count"/> bodies presents to the burst, m: each body is seen
        /// side on (diameter x length, at least its own disc), and the salvo has <paramref name="count"/> times that area.
        /// </summary>
        public static double ClusterRadius_m(double bodyRadius_m, double bodyLength_m, int count)
        {
            double r = Math.Max(0, bodyRadius_m);
            double sideArea = Math.Max(Math.PI * r * r, 2 * r * Math.Max(0, bodyLength_m));
            return Math.Sqrt(sideArea * Math.Max(1, count) / Math.PI);
        }

        /// <summary>
        /// What <paramref name="result"/> (every missile of the interceptor salvo) does to a salvo of
        /// <paramref name="count"/> missiles, each with a body of <paramref name="bodyRadius_m"/> by
        /// <paramref name="bodyLength_m"/> and <paramref name="toughness_J"/>.
        /// </summary>
        public static MissileInterceptOutcome Resolve(MissileDetonationResult result, int count, double bodyRadius_m, double bodyLength_m, double toughness_J)
            => Resolve(result, count, bodyRadius_m, bodyLength_m, toughness_J, out _, out _);

        /// <summary>
        /// <see cref="Resolve(MissileDetonationResult,int,double,double,double)"/>, also giving each member's energy taken,
        /// J (<paramref name="energy"/>), and what struck it (<paramref name="struck"/>, in the order it struck), so a damage engine can
        /// resolve a member's own hits (<see cref="MissileDamage"/>).
        /// </summary>
        public static MissileInterceptOutcome Resolve(MissileDetonationResult result, int count, double bodyRadius_m, double bodyLength_m, double toughness_J,
            out double[] energy, out List<MissileKineticImpact>[] struck)
        {
            energy = new double[Math.Max(0, count)];
            struck = new List<MissileKineticImpact>[Math.Max(0, count)];
            for (int i = 0; i < struck.Length; i++)
                struck[i] = new List<MissileKineticImpact>();
            if (count <= 0)
                return new MissileInterceptOutcome(0, 0, 0);

            var damage = energy;
            var hitBy = struck;
            var rng = new Pcg32Random(SeedTree.Derive(result.Seed, "missile-intercept", 0));
            double cluster = ClusterRadius_m(bodyRadius_m, bodyLength_m, count);
            var offset = result.DetonationOffset_m;
            int hits = 0;

            void Strike(MissileKineticImpact impact, int times)
            {
                for (int k = 0; k < times; k++)
                {
                    int member = rng.Next(count);
                    damage[member] += impact.KineticEnergyEach_J;
                    hitBy[member].Add(impact);
                    hits++;
                }
            }

            for (int m = 0; m < Math.Max(1, result.MissileCount); m++)
            {
                if (result.Body != null)
                    Strike(result.Body, 1);
                foreach (var fragment in result.Fragments)
                {
                    if (DamageMissileImpactSink.LineHitsSphere(offset, fragment.RelativeVelocity_ms, cluster))
                        Strike(fragment, fragment.Count);
                }
                foreach (var jet in result.ShapedJets)
                {
                    if (DamageMissileImpactSink.LineHitsSphere(offset, jet.RelativeVelocity_ms, cluster))
                        Strike(jet, jet.Count);
                }
                foreach (var penetrator in result.Penetrators)
                {
                    if (DamageMissileImpactSink.LineHitsSphere(offset, penetrator.RelativeVelocity_ms, cluster))
                        Strike(penetrator, penetrator.Count);
                }
            }

            int kills = 0;
            foreach (double d in damage)
            {
                if (d > 0 && d >= toughness_J)
                    kills++;
            }
            return new MissileInterceptOutcome(hits, kills, count - kills);
        }
    }
}
