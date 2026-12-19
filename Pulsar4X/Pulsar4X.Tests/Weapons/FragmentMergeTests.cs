using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.DataStructures;
using Pulsar4X.Orbital;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>A big fragmenting warhead reaches the damage engine as at most 16 heavier hits per ship, mass and momentum kept.</summary>
    [TestFixture]
    public class FragmentMergeTests
    {
        static readonly ShipFacing NoseX = new(Vector3.UnitX, ShipFacing.FacingSource.Default);

        static MissileWarheadSpec Frag(int count) => new()
        {
            Kind = MissileWarheadKind.Explosive,
            Trigger = TriggerTypes.Prox,
            TntEquivalent_kg = 10,
            FragmentMass_kg = 0.05,
            FragmentCount = count,
            FragmentConeAngle_deg = 60,
        };

        /// <summary>A burst 30 m short of a 20 m ship, flying at it: most of a 60° cone lands.</summary>
        static MissileDetonationResult Burst(int fragments, int missiles = 1, ulong seed = 42) => MissileImpactBuilder.Build(new MissileDetonationContext
        {
            Trigger = MissileDetonationTrigger.Proximity,
            MissileCount = missiles,
            DetonationOffset_m = new Vector3(-30, 0, 0),
            RelativeVelocity_ms = new Vector3(800, 0, 0),
            Facing = Vector3.UnitX,
            Warheads = new[] { Frag(fragments) },
            Seed = seed,
        });

        static (double mass, Vector3 momentum) Totals(IEnumerable<(double mass, Vector3 velocity)> hits)
        {
            double mass = 0;
            Vector3 momentum = Vector3.Zero;
            foreach (var (m, v) in hits)
            {
                mass += m;
                momentum += v * m;
            }
            return (mass, momentum);
        }

        [Test]
        public void Merge_KeepsMassAndMomentum_AndIsTheSameEveryTime()
        {
            var fragments = MissileImpactBuilder.BuildFragments(Frag(300), Vector3.Zero, Vector3.UnitX, new Vector3(800, 0, 0), 1234);
            var hits = fragments.Select(f => (f, f.Count)).ToList();
            var merged = DamageMissileImpactSink.MergeFragmentHits(hits, 16);
            var again = DamageMissileImpactSink.MergeFragmentHits(hits, 16);

            Assert.That(merged, Has.Count.EqualTo(16));
            var before = Totals(fragments.Select(f => (f.Mass_kg * f.Count, f.RelativeVelocity_ms)));
            var after = Totals(merged.Select(m => (m.Mass_kg * m.Count, m.RelativeVelocity_ms)));
            Assert.That(after.mass, Is.EqualTo(before.mass).Within(1e-9));
            Assert.That((after.momentum - before.momentum).Length(), Is.LessThan(1e-6 * before.momentum.Length()));
            Assert.That(merged.Select(m => m.Mass_kg), Is.All.EqualTo(0.05 * 300 / 16).Within(0.05 + 1e-9), "near-equal runs of 18 or 19 fragments");
            Assert.That(merged.Select(m => (m.Mass_kg, m.RelativeVelocity_ms)), Is.EqualTo(again.Select(m => (m.Mass_kg, m.RelativeVelocity_ms))));
        }

        [Test]
        public void Merge_LeavesSixteenOrFewerAlone()
        {
            var fragments = MissileImpactBuilder.BuildFragments(Frag(12), Vector3.Zero, Vector3.UnitX, Vector3.Zero, 5);
            var merged = DamageMissileImpactSink.MergeFragmentHits(fragments.Select(f => (f, f.Count)).ToList(), 16);
            Assert.That(merged, Is.EqualTo(fragments));
        }

        [Test]
        public void ToDamageEvents_AThreeHundredFragmentWarhead_GivesAtMostSixteenFragmentHits_WithTheMassThatLanded()
        {
            foreach (int missiles in new[] { 1, 3 })
            {
                var result = Burst(300, missiles);
                double landed = result.Fragments
                    .Where(f => DamageMissileImpactSink.LineHitsSphere(result.DetonationOffset_m, f.RelativeVelocity_ms, 20))
                    .Sum(f => f.Mass_kg * f.Count) * missiles;
                Assume.That(landed, Is.GreaterThan(0.05 * 16));

                var kinetic = DamageMissileImpactSink.ToDamageEvents(result, NoseX, 20).OfType<KineticHit>().ToList();
                Assert.That(kinetic, Has.Count.EqualTo(DamageMissileImpactSink.MaxFragmentHitsPerTarget), $"{missiles} missile(s)");
                Assert.That(kinetic.Sum(k => k.MassKg), Is.EqualTo(landed).Within(1e-9));

                var again = DamageMissileImpactSink.ToDamageEvents(Burst(300, missiles), NoseX, 20).OfType<KineticHit>().ToList();
                Assert.That(again.Select(k => (k.MassKg, k.RelativeVelocityMs)), Is.EqualTo(kinetic.Select(k => (k.MassKg, k.RelativeVelocityMs))));
            }
        }
    }
}
