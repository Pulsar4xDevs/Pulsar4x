using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// Missiles that carry missiles: the submunition bay template, design rules (loops, depth, fit), carrier mass and
    /// Δv, and the release of live missiles in a guidance tick.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MirvCarrierTests
    {
        // Template defaults: SRB 5 kg; explosive payload 10 kg + 10 x 0.1 kg = 11 kg. Parts are 1500 kg/m^3; a bay is its capacity at 500 kg/m^3.
        const double SrbKg = 5;
        const double ExplosiveKg = 11;

        static OrdnanceDesign PlainMissile(OrdnanceTestKit kit, string name = "dart")
            => kit.Missile(name, 20, (kit.Srb(), 1), (kit.Explosive(), 1));

        // ---- template and design rules ----

        [Test]
        public void BayTemplate_BuildsABay_WithTheChosenDesignCountAndCapacity()
        {
            var kit = OrdnanceTestKit.Bare();
            var bay = kit.Bay("some-missile", 6, 1200);
            var atb = (OrdnanceSubmunitionsPayload)bay.AttributesByType[typeof(OrdnanceSubmunitionsPayload)];

            Assert.That(atb.DesignId, Is.EqualTo("some-missile"));
            Assert.That(atb.Count, Is.EqualTo(6));
            Assert.That(atb.BayCapacity_kg, Is.EqualTo(1200).Within(1e-9));
            Assert.That(atb.Mass, Is.EqualTo(120).Within(1e-9), "structure is a tenth of the capacity");
            Assert.That(bay.MassPerUnit, Is.EqualTo(120));
            Assert.That(bay.VolumePerUnit, Is.EqualTo(1200 / 500.0).Within(1e-9), "the bay's volume is its capacity packed at 500 kg/m^3");
            Assert.That(atb.ReleaseRange_m, Is.EqualTo(OrdnanceSubmunitionsPayload.DefaultReleaseRange_m));
            Assert.That(atb.EjectionSpeed_ms, Is.EqualTo(OrdnanceSubmunitionsPayload.DefaultEjectionSpeed_ms));
            Assert.That(atb.EjectionCone_deg, Is.EqualTo(OrdnanceSubmunitionsPayload.DefaultEjectionCone_deg));
            Assert.That(bay.AttributesByType.ContainsKey(typeof(OrdnanceExplosivePayload)), Is.False);
        }

        [Test]
        public void Carrier_MassAndDeltaV_IncludeTheCarriedMissiles()
        {
            var kit = OrdnanceTestKit.Bare();
            var dart = PlainMissile(kit);
            Assert.That(dart.WetMass, Is.EqualTo(SrbKg + ExplosiveKg + 20).Within(1e-9));

            var bus = kit.Missile("bus", 50, (kit.Srb(), 1), (kit.Bay(dart.UniqueID, 4, 1000), 1));

            Assert.That(bus.IsValid, Is.True, string.Join("; ", bus.ValidationErrors));
            Assert.That(bus.SubmunitionMass, Is.EqualTo(4 * dart.WetMass).Within(1e-9));
            Assert.That(bus.DryMass, Is.EqualTo(SrbKg + 100 + 4 * dart.WetMass).Within(1e-9));
            Assert.That(bus.WetMass, Is.EqualTo(bus.DryMass + 50).Within(1e-9));
            Assert.That(bus.DeltaV_ms, Is.EqualTo(4000 * Math.Log(bus.WetMass / bus.DryMass)).Within(1e-6));
            Assert.That(bus.DeltaV_ms, Is.LessThan(4000 * Math.Log((SrbKg + 100 + 50) / (SrbKg + 100))), "the payload costs Δv");
            Assert.That(bus.NestingDepth, Is.EqualTo(1));
            Assert.That(bus.ComponentCosts[dart.UniqueID], Is.EqualTo(4), "the carried missiles are built first and go in whole");
        }

        [Test]
        public void Carrier_ThatCarriesItself_IsInvalid()
        {
            var kit = OrdnanceTestKit.Bare();
            var bus = kit.Missile("ouroboros", "Ouroboros", 50, (kit.Srb(), 1), (kit.Bay("ouroboros", 2, 1000), 1));

            Assert.That(bus.IsValid, Is.False);
            Assert.That(bus.ValidationErrors.Single(), Does.Contain("circular"));
            Assert.That(bus.SubmunitionMass, Is.EqualTo(0));
        }

        [Test]
        public void Carriers_ThatCarryEachOther_AreInvalid()
        {
            var kit = OrdnanceTestKit.Bare();
            // B is made first, carrying an A that does not exist yet; then A is made carrying B.
            var b = kit.Missile("loop-b", "B", 20, (kit.Srb(), 1), (kit.Bay("loop-a", 1, 10000), 1));
            Assert.That(b.IsValid, Is.False);
            Assert.That(b.ValidationErrors.Single(), Does.Contain("does not exist"));

            var a = kit.Missile("loop-a", "A", 20, (kit.Srb(), 1), (kit.Bay("loop-b", 1, 10000), 1));
            Assert.That(a.IsValid, Is.False);
            Assert.That(a.ValidationErrors, Has.Some.Contain("circular design, A carries B carries A"));

            // Checked again now that A exists, B is a loop too.
            var errors = OrdnanceSubmunitionRules.Validate(b, id => kit.Info.MissileDesigns.TryGetValue(id, out var d) ? d : null);
            Assert.That(errors, Has.Some.Contain("circular design, B carries A carries B"));
            Assert.That(OrdnanceSubmunitionRules.NestingDepth(b, id => kit.Info.MissileDesigns.GetValueOrDefault(id)), Is.EqualTo(int.MaxValue));
        }

        [Test]
        public void Carrier_TooHeavyForItsBay_IsInvalid()
        {
            var kit = OrdnanceTestKit.Bare();
            var dart = PlainMissile(kit);
            var bus = kit.Missile("fat-bus", 50, (kit.Srb(), 1), (kit.Bay(dart.UniqueID, 4, 100), 1));

            Assert.That(bus.IsValid, Is.False);
            Assert.That(bus.ValidationErrors.Single(), Does.Contain("weigh 144 kg, the bay takes 100 kg"));
        }

        [Test]
        public void Carrier_TooBulkyForItsBay_IsInvalid()
        {
            var kit = OrdnanceTestKit.Bare();
            var dart = PlainMissile(kit);
            // A bus with a 1000 kg bay is light (about 150 kg) but takes 2 m^3 (plus its booster): it does not fit a 500 kg bay's 1 m^3.
            var inner = kit.Missile("inner", 10, (kit.Srb(), 1), (kit.Bay(dart.UniqueID, 1, 1000), 1));
            Assert.That(inner.IsValid, Is.True);
            Assert.That(inner.WetMass, Is.LessThan(500));
            Assert.That(MissileBody.ComputeVolume_m3(inner), Is.EqualTo(1000 / 500.0 + 5 / 1500.0).Within(1e-9));

            var outer = kit.Missile("outer", 10, (kit.Srb(), 1), (kit.Bay(inner.UniqueID, 1, 500), 1));
            Assert.That(outer.IsValid, Is.False);
            Assert.That(outer.ValidationErrors.Single(), Does.Contain("the bay holds 1 m^3"));
        }

        [Test]
        public void Carriers_NestThreeDeep_ButNotFour()
        {
            var kit = OrdnanceTestKit.Bare();
            var design = PlainMissile(kit);
            double capacity = 100;
            for (int level = 1; level <= OrdnanceSubmunitionRules.DefaultMaxNestingDepth; level++)
            {
                design = kit.Missile("level-" + level, 10, (kit.Srb(), 1), (kit.Bay(design.UniqueID, 1, capacity), 1));
                Assert.That(design.IsValid, Is.True, string.Join("; ", design.ValidationErrors));
                Assert.That(design.NestingDepth, Is.EqualTo(level));
                capacity *= 10;
            }

            var tooDeep = kit.Missile("level-4", 10, (kit.Srb(), 1), (kit.Bay(design.UniqueID, 1, capacity), 1));
            Assert.That(tooDeep.IsValid, Is.False);
            Assert.That(tooDeep.ValidationErrors.Single(), Does.Contain("nest more than 3 deep"));
        }

        // ---- release ----

        [Test]
        public void EjectionDirections_AreSeeded_InsideTheCone_AndSpreadRoundIt()
        {
            var facing = Vector3.Normalise(new Vector3(1, 2, 0));
            var rngA = new Pcg32Random(42);
            var rngB = new Pcg32Random(42);
            var a = Enumerable.Range(0, 6).Select(i => MissileProcessor.EjectionDirection(facing, 15, i, 6, rngA)).ToList();
            var b = Enumerable.Range(0, 6).Select(i => MissileProcessor.EjectionDirection(facing, 15, i, 6, rngB)).ToList();

            Assert.That(a, Is.EqualTo(b), "same seed, same pushes");
            foreach (var dir in a)
            {
                Assert.That(dir.Length(), Is.EqualTo(1).Within(1e-12));
                double offAxis = Math.Acos(Math.Clamp(Vector3.Dot(dir, facing), -1, 1)) * 180 / Math.PI;
                Assert.That(offAxis, Is.InRange(7.5 - 1e-9, 15 + 1e-9));
            }
            for (int i = 0; i < a.Count; i++)
                for (int j = i + 1; j < a.Count; j++)
                    Assert.That((a[i] - a[j]).Length(), Is.GreaterThan(1e-3), "no two pushes alike");

            var straight = MissileProcessor.EjectionDirection(facing, 0, 0, 1, new Pcg32Random(1));
            Assert.That((straight - facing).Length(), Is.LessThan(1e-12), "a 0 degree cone pushes straight ahead");
        }

        [Test]
        public void GuidanceTick_BusReleasesLiveMissiles_SharedOverHostileShips_AndIsSpent()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var enemy = kit.Enemy();
            var target = kit.Ship(enemy, "Target");
            var second = kit.Ship(enemy, "Second");
            // The bus shares its load only over ships its faction sees.
            second.Manager!.GetSensorContacts(kit.Faction.Id).AddContact(new SensorContact(kit.Faction, second, second.StarSysDateTime));
            var ownShip = kit.Ship(kit.Faction, "Friendly bystander");

            var dart = PlainMissile(kit);
            var bus = kit.Missile("bus", 50, (kit.Srb(), 1), (kit.Bay(dart.UniqueID, 4, 1000), 1));
            var carrier = kit.MissileInFlight(bus, target, new Vector3(20_000, 0, 0));
            if (!carrier.TryGetDataBlob<MissileGuidanceDB>(out var carrierGuidance)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            Assert.That(carrierGuidance.ProximityRadius_m, Is.EqualTo(OrdnanceSubmunitionsPayload.DefaultReleaseRange_m), "a bus fuzes at its release range");

            var sink = new RecordingImpactSink(new DamageMissileImpactSink(kit.Game));
            MissileImpactSinks.Register(kit.Game, sink);
            var manager = target.Manager;
            if (!carrier.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 busNow = positionDB.AbsolutePosition;
            if (!carrier.TryGetDataBlob<NewtonMoveDB>(out var newtonMoveDB)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
            Vector3 busVelocity = newtonMoveDB.CurrentVector_ms;
            DateTime now = carrier.StarSysDateTime;

            new MissileGuidanceProcessor().ProcessEntity(carrier, 5);

            Assert.That(carrier.IsValid, Is.False, "the bus is spent");
            Assert.That(sink.Results, Is.Empty, "a bus alone delivers no damage");

            var released = manager!.GetAllEntitiesWithDataBlob<MissileGuidanceDB>().Where(e => e.IsValid).ToList();
            Assert.That(released, Has.Count.EqualTo(4));
            var targets = released.Select(e => (e.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB) ? missileGuidanceDB : throw new KeyNotFoundException(nameof(MissileGuidanceDB))).TargetId).ToList();
            Assert.That(targets.Count(t => t == target.Id), Is.EqualTo(2), "the bus's target first, then in turn");
            Assert.That(targets.Count(t => t == second.Id), Is.EqualTo(2));
            Assert.That(targets, Has.None.EqualTo(ownShip.Id));

            // Released 5 km out, 3.75 s into the 5 s tick.
            DateTime release = now - TimeSpan.FromSeconds(1.25);
            foreach (var m in released)
            {
                if (!m.TryGetDataBlob<MissileGuidanceDB>(out var g)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
                Assert.That(g.NestingLevel, Is.EqualTo(1));
                Assert.That(g.Phase, Is.EqualTo(MissileGuidancePhase.Terminal));
                Assert.That(g.LaunchTime, Is.EqualTo(release).Within(TimeSpan.FromMilliseconds(1)));
                Assert.That(g.LastSampleTime, Is.EqualTo(release).Within(TimeSpan.FromMilliseconds(1)));
                Assert.That(g.ProximityRadius_m, Is.EqualTo(0), "a contact dart arms no proximity fuze");
                if (!m.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                Assert.That(massVolumeDB.MassTotal, Is.EqualTo(dart.WetMass).Within(1e-9));
                if (!m.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                Assert.That(newtonThrustAbilityDB.DeltaV, Is.EqualTo(dart.DeltaV_ms).Within(1e-6));

                if (!m.TryGetDataBlob<NewtonMoveDB>(out var mNewtonMoveDB)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
                Vector3 push = mNewtonMoveDB.CurrentVector_ms - busVelocity;
                Assert.That(push.Length(), Is.EqualTo(OrdnanceSubmunitionsPayload.DefaultEjectionSpeed_ms).Within(1e-6));
                double offAxis = Math.Acos(Vector3.Dot(Vector3.Normalise(push), -Vector3.UnitX)) * 180 / Math.PI;
                Assert.That(offAxis, Is.InRange(7.5 - 1e-6, 15 + 1e-6));

                if (!m.TryGetDataBlob<PositionDB>(out var mPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                double fromBus = (mPositionDB.AbsolutePosition - busNow).Length();
                // Positions are absolute, about 1.5e11 m from the star: doubles there are good to some 3e-5 m.
                Assert.That(fromBus, Is.EqualTo(carrierGuidance.BodyLength_m + 20 * 1.25).Within(1e-3));
            }
        }

        [Test]
        public void GuidanceTick_BusAtTheDepthLimit_ReleasesNothing()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var target = kit.Ship(kit.Enemy(), "Target");
            var dart = PlainMissile(kit);
            var bus = kit.Missile("bus", 50, (kit.Srb(), 1), (kit.Bay(dart.UniqueID, 4, 1000), 1));
            var carrier = kit.MissileInFlight(bus, target, new Vector3(20_000, 0, 0), OrdnanceSubmunitionRules.DefaultMaxNestingDepth);

            new MissileGuidanceProcessor().ProcessEntity(carrier, 5);

            Assert.That(carrier.IsValid, Is.False);
            Assert.That(target.Manager!.GetAllEntitiesWithDataBlob<MissileGuidanceDB>().Where(e => e.IsValid), Is.Empty);
        }

        [Test]
        public void GuidanceTick_NestedBus_ReleasesBusesOneLevelDeeper()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var target = kit.Ship(kit.Enemy(), "Target");
            var dart = PlainMissile(kit);
            var inner = kit.Missile("inner", 10, (kit.Srb(), 1), (kit.Bay(dart.UniqueID, 2, 100), 1));
            var outer = kit.Missile("outer", 10, (kit.Srb(), 1), (kit.Bay(inner.UniqueID, 3, 1000), 1));
            Assert.That(outer.IsValid, Is.True, string.Join("; ", outer.ValidationErrors));
            var carrier = kit.MissileInFlight(outer, target, new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(carrier, 5);

            var released = target.Manager!.GetAllEntitiesWithDataBlob<MissileGuidanceDB>().Where(e => e.IsValid).ToList();
            Assert.That(released, Has.Count.EqualTo(3));
            foreach (var m in released)
            {
                if (!m.TryGetDataBlob<MissileGuidanceDB>(out var g)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
                Assert.That(g.NestingLevel, Is.EqualTo(1));
                Assert.That(g.Warheads.Single().Kind, Is.EqualTo(MissileWarheadKind.Submunitions));
                if (!m.TryGetDataBlob<MassVolumeDB>(out var mMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                Assert.That(mMassVolumeDB.MassTotal, Is.EqualTo(inner.WetMass).Within(1e-9));
            }
        }
    }
}
