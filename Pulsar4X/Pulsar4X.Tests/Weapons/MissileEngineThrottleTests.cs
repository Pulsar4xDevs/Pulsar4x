using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// The two missile engines: <c>missile-srb</c>, a solid booster that cannot shut off or throttle down once lit and burns
    /// at full thrust until its propellant is gone, and <c>missile-liquid-engine</c>, which burns only what it is asked for,
    /// coasts with the burn off and relights, at a higher exhaust velocity. Flown one Newtonian second at a time.
    /// </summary>
    [TestFixture]
    public class MissileEngineThrottleTests
    {
        OrdnanceTestKit _kit = null!;
        StarSystem _system = null!;
        Entity _star = null!;

        [OneTimeSetUp]
        public void Setup()
        {
            _kit = OrdnanceTestKit.Bare();
            _system = new StarSystem();
            _system.Initialize(_kit.Game, "MissileEngines", -1);
            _star = TestingUtilities.BasicSol(_system);
        }

        /// <summary>A one-engine missile with <paramref name="fuel_kg"/> of fuel, at rest far enough out (1e13 m) that the star's pull is negligible.</summary>
        (Entity missile, NewtonMoveDB move, NewtonThrustAbilityDB thrust) Missile(ComponentDesign engine, double fuel_kg)
        {
            var design = _kit.Missile("throttle-" + engine.Name, fuel_kg, (engine, 1));
            var position = new PositionDB(new Vector3(1e13, 0, 0), _star);
            var move = new NewtonMoveDB(_star, Vector3.Zero);
            var missile = Entity.Create();
            missile.FactionOwnerID = _kit.Faction.Id;
            _system.AddEntity(missile, new List<BaseDataBlob>
            {
                position,
                MassVolumeDB.NewFromMassAndVolume(design.WetMass, MissileBody.ComputeVolume_m3(design)),
                new ComponentInstancesDB(),
                new NameDB("Missile", _kit.Faction.Id, design.Name),
                move,
                // A missile stays on its Newtonian state while coasting (no hand-over to an orbit).
                new MissileGuidanceDB(),
            });
            missile.AddComponent(engine, 1);
            if (!missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            thrust.SetFuel(design.WetMass - design.DryMass, design.WetMass);
            return (missile, move, thrust);
        }

        static void Step(NewtonMoveDB move) => NewtonionMovementProcessor.NewtonMove(move, move.LastProcessDateTime + TimeSpan.FromSeconds(1));

        [Test]
        public void Templates_SrbCannotThrottle_LiquidCan_AndTheLiquidHasTheHigherExhaustVelocity()
        {
            var srb = _kit.Srb().GetAttribute<NewtonionThrustAtb>();
            var liquid = _kit.LiquidEngine().GetAttribute<NewtonionThrustAtb>();

            Assert.That(srb.CanThrottle, Is.False);
            Assert.That(liquid.CanThrottle, Is.True);
            Assert.That(liquid.ExhaustVelocity, Is.GreaterThan(srb.ExhaustVelocity * 1.15), "the liquid engine is clearly the higher-Isp engine");
            // Per kilogram of engine the booster pushes harder.
            Assert.That(srb.ExhaustVelocity * srb.FuelBurnRate / 5, Is.GreaterThan(liquid.ExhaustVelocity * liquid.FuelBurnRate / 5));

            Assert.That(MissileStackView.ThrottleNote(_kit.Srb()), Does.Contain("cannot shut off"));
            Assert.That(MissileStackView.ThrottleNote(_kit.LiquidEngine()), Does.Contain("relights"));
        }

        [Test]
        public void OldSavedEngineAndAbility_WithoutTheFlag_StayThrottleable()
        {
            var atb = JsonConvert.DeserializeObject<NewtonionThrustAtb>("{\"ExhaustVelocity\":3000,\"FuelType\":\"rp-1\",\"FuelBurnRate\":2}")!;
            Assert.That(atb.CanThrottle, Is.True);
            Assert.That(new NewtonionThrustAtb(3000, "rp-1", 2, 5).CanThrottle, Is.True);

            var ability = new NewtonThrustAbilityDB("rp-1");
            Assert.That(ability.CanThrottle, Is.True);
            var burn = new Vector3(3, 0, 0);
            Assert.That(ability.HeldBurn(burn), Is.EqualTo(burn), "a throttleable engine flies exactly what it is asked");
        }

        [Test]
        public void Srb_OnceLit_BurnsAtFullThrustUntilEmpty_EvenWhenTheBurnIsTakenAway()
        {
            var (_, move, thrust) = Missile(_kit.Srb(), 20);
            double startDv = thrust.DeltaV;
            double burnRate = thrust.FuelBurnRate;
            double fullBurn_s = 20 / burnRate;

            // Ask for a 1 m/s nudge: a solid booster cannot burn just that, it lights and goes to full thrust.
            move.ManuverDeltaV = new Vector3(1, 0, 0);
            Step(move);
            Assert.That(thrust.Ignited, Is.True);
            Assert.That(20 - thrust.TotalFuel_kg, Is.EqualTo(burnRate).Within(1e-6), "one full second of fuel, not a 1 m/s sip");
            Assert.That(move.CurrentVector_ms.X, Is.GreaterThan(10));

            // Try to shut it down: it keeps burning at full thrust along its last direction.
            int seconds = 1;
            while (thrust.DeltaV > NewtonThrustAbilityDB.BurnoutDeltaV_ms && seconds < 1000)
            {
                double before = thrust.TotalFuel_kg;
                move.ManuverDeltaV = Vector3.Zero;
                Step(move);
                seconds++;
                if (thrust.TotalFuel_kg > 1e-9)
                    Assert.That(before - thrust.TotalFuel_kg, Is.EqualTo(burnRate).Within(1e-6), $"full thrust at second {seconds}");
            }

            Assert.That(seconds, Is.EqualTo((int)Math.Ceiling(fullBurn_s)), "burnt out in fuel / burn rate seconds");
            Assert.That(thrust.TotalFuel_kg, Is.LessThanOrEqualTo(1e-6));
            Assert.That(move.CurrentVector_ms.Y, Is.EqualTo(0).Within(1e-3));
            Assert.That(move.CurrentVector_ms.X, Is.EqualTo(startDv).Within(0.01 * startDv), "the whole Δv went along the burn");

            // Burnt out: the burn is off and stays off.
            Step(move);
            Assert.That(move.ManuverDeltaV.Length(), Is.EqualTo(0));
        }

        [Test]
        public void Srb_StillSteersWhileItBurns()
        {
            var (_, move, thrust) = Missile(_kit.Srb(), 20);
            move.ManuverDeltaV = new Vector3(1, 0, 0);
            Step(move);
            double vx = move.CurrentVector_ms.X;

            // Point it along +Y with a small ask: it turns, still at full thrust.
            double before = thrust.TotalFuel_kg;
            move.ManuverDeltaV = new Vector3(0, 0.5, 0);
            Step(move);
            Assert.That(before - thrust.TotalFuel_kg, Is.EqualTo(thrust.FuelBurnRate).Within(1e-6));
            Assert.That(move.CurrentVector_ms.Y, Is.GreaterThan(10));
            Assert.That(move.CurrentVector_ms.X, Is.EqualTo(vx).Within(1e-2));
        }

        [Test]
        public void LiquidEngine_BurnsWhatItIsAsked_CoastsWithTheBurnOff_AndRelights()
        {
            var (_, move, thrust) = Missile(_kit.LiquidEngine(), 20);
            double start = thrust.TotalFuel_kg;

            // A 1 m/s burn costs a sip of fuel, well under a second at full thrust.
            move.ManuverDeltaV = new Vector3(1, 0, 0);
            Step(move);
            double used = start - thrust.TotalFuel_kg;
            Assert.That(used, Is.GreaterThan(0));
            Assert.That(used, Is.LessThan(thrust.FuelBurnRate / 10));
            Assert.That(move.CurrentVector_ms.X, Is.EqualTo(1).Within(1e-3));
            Assert.That(move.ManuverDeltaV.Length(), Is.EqualTo(0).Within(1e-9));
            Assert.That(thrust.Ignited, Is.False);

            // Shut down: it coasts for a while and burns nothing.
            double coasting = thrust.TotalFuel_kg;
            for (int i = 0; i < 10; i++)
                Step(move);
            Assert.That(thrust.TotalFuel_kg, Is.EqualTo(coasting));
            Assert.That(move.CurrentVector_ms.X, Is.EqualTo(1).Within(1e-3));

            // Relight at full thrust for a terminal burn.
            move.ManuverDeltaV = new Vector3(0, 1000, 0);
            Step(move);
            Assert.That(coasting - thrust.TotalFuel_kg, Is.EqualTo(thrust.FuelBurnRate).Within(1e-6), "relit at full thrust");
            // And throttle back down to a small correction.
            double mid = thrust.TotalFuel_kg;
            move.ManuverDeltaV = new Vector3(0, 0.5, 0);
            Step(move);
            Assert.That(mid - thrust.TotalFuel_kg, Is.LessThan(thrust.FuelBurnRate / 10));
        }

        [Test]
        public void SameFuel_TheLiquidEngineGetsMoreDeltaV()
        {
            var (_, _, srb) = Missile(_kit.Srb(), 20);
            var (_, _, liquid) = Missile(_kit.LiquidEngine(), 20);
            Assert.That(liquid.DeltaV, Is.GreaterThan(srb.DeltaV));
        }
    }
}
