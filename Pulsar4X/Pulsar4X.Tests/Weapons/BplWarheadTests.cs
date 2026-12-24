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
    /// Bomb-pumped X-ray laser warheads: the template, the spot and its growth with standoff, rods shared over ships
    /// in reach, the fuzes, and beam hits on real ships through <see cref="Game.Damage"/>.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class BplWarheadTests
    {
        static readonly ShipFacing NoseX = new(Vector3.UnitX, ShipFacing.FacingSource.Default);

        /// <summary>1 kt, 8 rods, 0.1 % lasing, 1.4 nm, 20 urad, 5 mm rods, 5 km standoff, 50 km reach.</summary>
        static MissileWarheadSpec Spec(double maxStandoff_m = 50_000, double divergence_urad = 20, TriggerTypes trigger = TriggerTypes.Prox)
            => MissileWarheadSpec.FromPayload(new OrdnanceBombPumpedLaserPayload((int)trigger, 140, 1, 8, 0.001, 1.4, divergence_urad, 5, 5000, maxStandoff_m));

        [Test]
        public void Template_BuildsALaserPayload_WithTheDefaults()
        {
            var kit = OrdnanceTestKit.Bare();
            var part = kit.Laser();
            var laser = (OrdnanceBombPumpedLaserPayload)part.AttributesByType[typeof(OrdnanceBombPumpedLaserPayload)];

            Assert.That(part.AttributesByType.ContainsKey(typeof(OrdnanceSubmunitionsPayload)), Is.False);
            Assert.That(laser.Trigger, Is.EqualTo(TriggerTypes.Prox));
            Assert.That((laser.Yield_kt, laser.RodCount, laser.LasingEfficiency, laser.Wavelength_nm, laser.Divergence_urad, laser.RodRadius_mm),
                Is.EqualTo((1.0, 8, 0.001, 1.4, 20.0, 5.0)));
            Assert.That((laser.DetonationStandoff_m, laser.MaxStandoff_m), Is.EqualTo((5000.0, 50000.0)));
            Assert.That(laser.Mass, Is.EqualTo(100 + 5 * 8).Within(1e-6), "100 kg per cube root of a kiloton, 5 kg a rod");
            Assert.That(laser.EnergyPerRod_J, Is.EqualTo(4.184e12 * 0.001 / 8).Within(1));

            var missile = kit.Missile("excalibur", 30, (kit.Srb(), 1), (part, 1));
            Assert.That(missile.IsValid, Is.True);
            Assert.That(missile.WetMass, Is.EqualTo(5 + 140 + 30).Within(1e-6));
        }

        [Test]
        public void Spec_CarriesTheLaserInSIUnits()
        {
            var spec = Spec();
            Assert.That(spec.Kind, Is.EqualTo(MissileWarheadKind.BombPumpedLaser));
            Assert.That(spec.Yield_J, Is.EqualTo(4.184e12));
            Assert.That(spec.Divergence_rad, Is.EqualTo(20e-6).Within(1e-15));
            Assert.That(spec.RodRadius_m, Is.EqualTo(0.005).Within(1e-15));
            Assert.That(spec.EnergyPerRod_J, Is.EqualTo(5.23e8).Within(1e6));
        }

        [Test]
        public void Spot_GrowsWithStandoff_AndASpotWiderThanTheShipLosesTheRest()
        {
            Assert.That(MissileImpactBuilder.LaserSpotRadius_m(0.005, 20e-6, 0), Is.EqualTo(0.005));
            Assert.That(MissileImpactBuilder.LaserSpotRadius_m(0.005, 20e-6, 5000), Is.EqualTo(0.105).Within(1e-12));
            Assert.That(MissileImpactBuilder.LaserSpotRadius_m(0.005, 20e-6, 50_000), Is.EqualTo(1.005).Within(1e-12));

            Assert.That(MissileImpactBuilder.LaserCaptureFraction(0.5, 10), Is.EqualTo(1));
            Assert.That(MissileImpactBuilder.LaserCaptureFraction(20, 10), Is.EqualTo(0.25).Within(1e-12));
            Assert.That(MissileImpactBuilder.LaserCaptureFraction(1, 0), Is.EqualTo(0));
        }

        [Test]
        public void Rods_AreSharedInTurnOverShipsInReach_AndCarryTheEnergyThatLands()
        {
            var spec = Spec(maxStandoff_m: 50_000, divergence_urad: 1000);
            var targets = new[]
            {
                new MissileLaserTarget(1, new Vector3(5_010, 0, 0), 10),   // 5 km off the hull: 5 m spot, all lands
                new MissileLaserTarget(2, new Vector3(0, 40_010, 0), 10),  // 40 km: 40 m spot, 1/16 lands
                new MissileLaserTarget(3, new Vector3(0, 0, 60_010), 10),  // 60 km: out of reach
            };
            var rods = MissileImpactBuilder.BuildLaserRods(spec, targets);

            Assert.That(rods, Has.Count.EqualTo(8));
            Assert.That(rods.Select(r => r.TargetEntityId), Is.EqualTo(new[] { 1, 2, 1, 2, 1, 2, 1, 2 }));
            var near = rods.First(r => r.TargetEntityId == 1);
            var far = rods.First(r => r.TargetEntityId == 2);
            Assert.That(near.Standoff_m, Is.EqualTo(5000).Within(1e-9));
            Assert.That(near.SpotRadius_m, Is.EqualTo(5.005).Within(1e-9));
            Assert.That(near.Energy_J, Is.EqualTo(spec.EnergyPerRod_J));
            Assert.That(far.SpotRadius_m, Is.EqualTo(40.005).Within(1e-9));
            Assert.That(far.Energy_J, Is.EqualTo(spec.EnergyPerRod_J * Math.Pow(10 / 40.005, 2)).Within(1));
            Assert.That(far.Direction.Y, Is.EqualTo(-1).Within(1e-12), "from the burst toward the ship");
            Assert.That(rods.All(r => r.Wavelength_nm == 1.4 && r.EmittedEnergy_J == spec.EnergyPerRod_J), Is.True);

            Assert.That(MissileImpactBuilder.BuildLaserRods(Spec(maxStandoff_m: 1000), targets), Is.Empty, "no ship in reach, nothing fired");
        }

        [Test]
        public void Detonation_RodsBecomeBeamHits_OnTheTargetAndOnBystanders()
        {
            var result = MissileImpactBuilder.Build(new MissileDetonationContext
            {
                MissileEntityId = 9,
                TargetEntityId = 10,
                LaunchedByEntityId = 11,
                MissileCount = 2,
                Trigger = MissileDetonationTrigger.Proximity,
                DetonationOffset_m = new Vector3(5_010, 0, 0),
                MissDistance_m = 5_010,
                Facing = -Vector3.UnitX,
                Warheads = new[] { Spec() },
                LaserTargets = new[]
                {
                    new MissileLaserTarget(10, new Vector3(5_010, 0, 0), 10),
                    new MissileLaserTarget(12, new Vector3(0, 8_010, 0), 10),
                },
            });

            Assert.That(result.Blasts, Is.Empty, "the device's blast does not reach a hull kilometres away");
            Assert.That(result.LaserRods, Has.Count.EqualTo(8));

            var onTarget = DamageMissileImpactSink.ToDamageEvents(result, NoseX, 10);
            Assert.That(onTarget, Has.Count.EqualTo(2 * 4), "four rods each, for both missiles of the salvo");
            var beam = onTarget.Cast<BeamHit>().First();
            Assert.That(beam.EnergyJ, Is.EqualTo(Spec().EnergyPerRod_J));
            Assert.That(beam.WavelengthNm, Is.EqualTo(1.4));
            Assert.That(beam.BeamRadiusM, Is.EqualTo(0.105).Within(1e-9));
            Assert.That(beam.Impact.Direction, Is.EqualTo(new Vec3d(-1, 0, 0)), "travelling from the burst on +X toward the ship");
            Assert.That(beam.SourceId, Is.EqualTo("11"));

            var onBystander = DamageMissileImpactSink.LaserEvents(result, 12, NoseX);
            Assert.That(onBystander, Has.Count.EqualTo(2 * 4));
            Assert.That(((BeamHit)onBystander[0]).Impact.Direction.Y, Is.EqualTo(-1).Within(1e-12));
        }

        [Test]
        public void Fuzes_LaserFiresAtItsStandoff_BusReleasesAtItsRange()
        {
            var prox = new MissileGuidanceDB();
            prox.Warheads.Add(Spec());
            MissileProcessor.ArmFuzes(prox, 100, 1000);
            Assert.That(prox.ProximityRadius_m, Is.EqualTo(5000));
            Assert.That(prox.FuzeTimer_s, Is.EqualTo(double.PositiveInfinity));

            var timer = new MissileGuidanceDB();
            timer.Warheads.Add(Spec(trigger: TriggerTypes.Timer));
            MissileProcessor.ArmFuzes(timer, 100, 1000);
            Assert.That(timer.ProximityRadius_m, Is.EqualTo(0));
            Assert.That(timer.FuzeTimer_s, Is.EqualTo(95).Within(1e-9), "5 km before the intercept at 1 km/s");

            var bus = new MissileGuidanceDB();
            bus.Warheads.Add(MissileWarheadSpec.FromPayload(new OrdnanceSubmunitionsPayload((int)TriggerTypes.Contact, 10, "x", 2, 100, 8000, 20, 15, 0)));
            MissileProcessor.ArmFuzes(bus, 100, 1000);
            Assert.That(bus.ProximityRadius_m, Is.EqualTo(8000), "a bus fuzes at its release range whatever its trigger");
        }

        [Test]
        public void GuidanceTick_LaserAtStandoff_DamagesTheTargetAndAHostileNeighbour_ThroughGameDamage()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var enemy = kit.Enemy();
            var target = kit.Ship(enemy, "Target");
            var neighbour = kit.Ship(enemy, "Neighbour");
            var friend = kit.Ship(kit.Faction, "Friend");
            float Health(Entity ship) => ship.IsValid ? (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values.Sum(c => c.HealthPercent) : -1;
            float targetBefore = Health(target), neighbourBefore = Health(neighbour), friendBefore = Health(friend);

            // The rods go only at ships the missile's side knows of: here a sensor contact on the neighbour.
            target.Manager!.GetSensorContacts(kit.Faction.Id).AddContact(new SensorContact(kit.Faction, neighbour, target.StarSysDateTime));

            var design = kit.Missile("excalibur", 30, (kit.Srb(), 1), (kit.Laser(), 1));
            var missile = kit.MissileInFlight(design, target, new Vector3(20_000, 0, 0));
            if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            Assert.That(missileGuidanceDB.ProximityRadius_m, Is.EqualTo(5000));

            var sink = new RecordingImpactSink(new DamageMissileImpactSink(kit.Game));
            MissileImpactSinks.Register(kit.Game, sink);
            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            Assert.That(missile.IsValid, Is.False, "the warhead is spent");
            var result = sink.Results.Single();
            Assert.That(result.Trigger, Is.EqualTo(MissileDetonationTrigger.Proximity));
            Assert.That(result.MissDistance_m, Is.EqualTo(5000).Within(1e-6));
            Assert.That(result.LaserRods, Has.Count.EqualTo(8));
            Assert.That(result.LaserRods.Count(r => r.TargetEntityId == target.Id), Is.EqualTo(4));
            Assert.That(result.LaserRods.Count(r => r.TargetEntityId == neighbour.Id), Is.EqualTo(4));
            Assert.That(result.LaserRods.Any(r => r.TargetEntityId == friend.Id), Is.False);

            Assert.That(Health(target), Is.LessThan(targetBefore), "half a gigajoule a rod burns through");
            Assert.That(Health(neighbour), Is.LessThan(neighbourBefore));
            Assert.That(Health(friend), Is.EqualTo(friendBefore));
        }

        [Test]
        public void GuidanceTick_LaserAtStandoff_LeavesANeighbourItsSideDoesNotSee()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var enemy = kit.Enemy();
            var target = kit.Ship(enemy, "Target");
            var neighbour = kit.Ship(enemy, "Neighbour");

            var design = kit.Missile("excalibur", 30, (kit.Srb(), 1), (kit.Laser(), 1));
            var missile = kit.MissileInFlight(design, target, new Vector3(20_000, 0, 0));
            var sink = new RecordingImpactSink(new DamageMissileImpactSink(kit.Game));
            MissileImpactSinks.Register(kit.Game, sink);
            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            var result = sink.Results.Single();
            Assert.That(result.LaserRods, Has.Count.EqualTo(8));
            Assert.That(result.LaserRods.All(r => r.TargetEntityId == target.Id), Is.True, "no contact, no seeker: every rod at its own target");
        }
    }
}
