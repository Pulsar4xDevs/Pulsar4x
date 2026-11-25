using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;

namespace Pulsar4X.Movement
{
    /// <summary>
    /// Advances <see cref="LowThrustSpiralDB"/> legs (low-thrust phase 2).
    ///
    /// Timing: a coarse hotloop (<see cref="RunFrequency"/>, one hour) instead of the 1 s Newtonian
    /// step, because a 1 s hotloop pins the whole system's sub-pulse to one second for a burn that
    /// lasts months. Between ticks the ship coasts on the circular <see cref="OrbitDB"/> the last
    /// tick set, which is where a low-thrust spiral is to well under a kilometre. Start and arrival
    /// are entity interrupts at the exact instant (the <see cref="WarpMoveProcessor"/> pattern), so
    /// neither is quantised to the hour.
    ///
    /// Each tick: power first (<see cref="ShipPower.DrawEnergy"/> for PowerDraw_kW over the burn
    /// span; the share delivered is the throttle, scaling thrust and mass flow together so
    /// exhaust velocity is unchanged), then propellant (the rocket equation; a short tank cuts the
    /// burn), then the analytic spiral (<see cref="LowThrustSpiral.Advance"/>).
    /// </summary>
    public class LowThrustSpiralProcessor : IInstanceProcessor, IHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromHours(1);
        public TimeSpan FirstRunOffset => TimeSpan.Zero;
        public Type GetParameterType => typeof(LowThrustSpiralDB);

        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if (entity.TryGetDataBlob<LowThrustSpiralDB>(out var db))
                Advance(db, entity.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds));
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var dbs = manager.GetAllDataBlobsOfType<LowThrustSpiralDB>();
            DateTime to = manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            int burning = 0;
            foreach (var db in dbs)
            {
                Advance(db, to);
                if (db.Status == LowThrustSpiralStatus.Burning)
                    burning++;
            }
            // Waiting legs do not need the hourly tick (their start is an interrupt, which re-arms it),
            // so a long phase wait does not hold the system to hourly sub-pulses.
            return burning;
        }

        /// <summary>Start / arrival interrupt: advance to this instant, then let the order see the result.</summary>
        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            if (!entity.TryGetDataBlob<LowThrustSpiralDB>(out var db) || db.IsDone)
                return;
            Advance(db, atDateTime);
            if (db.IsDone)
                WakeActionQueue(entity, atDateTime);
        }

        static void WakeActionQueue(Entity entity, DateTime at)
        {
            if (entity.Manager?.Game == null || !entity.HasDataBlob<ActionQueueDB>())
                return;
            entity.Manager.Game.ProcessorManager
                .GetInstanceProcessor(nameof(ActionQueueProcessor))
                .ProcessEntity(entity, at);
        }

        /// <summary>Gravitational parameter the processor and the orbit it sets agree on.</summary>
        internal static double Mu(Entity parent, Entity ship)
            => GeneralMath.StandardGravitationalParameter(
                parent.GetDataBlob<MassVolumeDB>().MassDry + ship.GetDataBlob<MassVolumeDB>().MassDry);

        /// <summary>Schedule the start interrupt for a freshly set leg.</summary>
        internal static void ScheduleStart(Entity entity, LowThrustSpiralDB db)
        {
            var pulse = entity.Manager.ManagerSubpulses;
            if (db.StartDateTime > pulse.NextSafeInterruptTime)
                pulse.AddEntityInterupt(db.StartDateTime, nameof(LowThrustSpiralProcessor), entity);
        }

        public static void Advance(LowThrustSpiralDB db, DateTime to)
        {
            if (db.IsDone)
                return;
            var entity = db.OwningEntity;
            if (entity == null || to <= db.LastProcessDateTime && db.Status != LowThrustSpiralStatus.Waiting)
                return;

            if (db.Status == LowThrustSpiralStatus.Waiting)
            {
                if (to < db.StartDateTime)
                    return;
                // Leave the parking orbit from the planned state (the leg was phased on it).
                db.Status = LowThrustSpiralStatus.Burning;
                db.LastProcessDateTime = db.StartDateTime;
                SetCircularOrbit(entity, db, db.StartDateTime);
                entity.Manager?.ManagerSubpulses.AddSystemInterupt(db);
                if (to <= db.StartDateTime)
                {
                    ScheduleArrival(entity, db, 1);
                    return;
                }
            }

            if (!StillOurs(entity, db))
            {
                db.Status = LowThrustSpiralStatus.Aborted;
                return;
            }

            var thrust = entity.GetDataBlob<NewtonThrustAbilityDB>();
            double dt = (to - db.LastProcessDateTime).TotalSeconds;
            double mass = entity.GetDataBlob<MassVolumeDB>().MassTotal;
            double mu = Mu(db.SOIParent, entity);
            var start = new LowThrustSpiral.State(db.Radius_m, db.Angle_rad, mass);

            // Burn span at full thrust; power is only asked for while the drive runs.
            double fullToTarget = LowThrustSpiral.SecondsBetween(mu, db.Radius_m, db.TargetRadius_m, mass,
                thrust.ThrustInNewtons, thrust.FuelBurnRate);
            double span = double.IsFinite(fullToTarget) ? Math.Min(dt, Math.Max(fullToTarget, 0)) : dt;

            double throttle = 1;
            if (thrust.PowerDraw_kW > 0 && span > 0)
            {
                double wanted = thrust.PowerDraw_kW * span;
                double got = ShipPower.DrawEnergy(entity, wanted, span, to);
                throttle = Math.Clamp(got / wanted, 0, 1);
                db.EnergyWanted_kJ += wanted;
                db.EnergyDrawn_kJ += Math.Min(got, wanted);
            }
            db.LastThrottle = throttle;

            double force = thrust.ThrustInNewtons * throttle;
            double flow = thrust.FuelBurnRate * throttle;
            double burnLimit = span;
            ICargoable? fuel = null;
            double fuelOnBoard = double.PositiveInfinity;
            if (flow > 0)
            {
                fuel = entity.GetFactionOwner.GetDataBlob<FactionInfoDB>().Data.CargoGoods.GetAny(thrust.FuelType);
                fuelOnBoard = fuel != null && entity.TryGetDataBlob<CargoStorageDB>(out var cargo)
                    ? cargo.GetMassStored(fuel, false) : 0;
                burnLimit = Math.Min(burnLimit, fuelOnBoard / flow);
            }

            var step = LowThrustSpiral.Advance(mu, start, db.TargetRadius_m, force, flow, burnLimit, db.Sense);
            // Whatever the drive did not use of this tick is a coast on the new circle.
            double rest = dt - step.Seconds;
            var state = rest > 0
                ? LowThrustSpiral.Advance(mu, step.State, db.TargetRadius_m, 0, 0, rest, db.Sense).State
                : step.State;

            if (step.PropellantKg > 0 && fuel != null)
                CargoTransferProcessor.AddRemoveCargoMass(entity, fuel, -step.PropellantKg);

            db.Radius_m = state.Radius;
            db.Angle_rad = state.Angle;
            db.DeltaVSpent += step.DeltaV;
            db.PropellantBurned_kg += step.PropellantKg;
            db.BurnSeconds += step.Seconds;
            var tickStart = db.LastProcessDateTime;
            db.LastProcessDateTime = to;
            SetCircularOrbit(entity, db, to);

            if (step.Reached)
            {
                db.Radius_m = db.TargetRadius_m;
                db.ArrivedAt = tickStart + TimeSpan.FromSeconds(step.Seconds);
                db.Status = LowThrustSpiralStatus.Arrived;
                return;
            }
            if (flow > 0 && fuelOnBoard - step.PropellantKg <= 1e-6)
            {
                db.Status = LowThrustSpiralStatus.OutOfPropellant;
                return;
            }
            ScheduleArrival(entity, db, throttle);
        }

        /// <summary>When the burn will end before the next (possibly background-scaled) tick, pin an interrupt to that instant.</summary>
        static void ScheduleArrival(Entity entity, LowThrustSpiralDB db, double throttle)
        {
            if (!(throttle > 0) || entity.Manager == null)
                return;
            var thrust = entity.GetDataBlob<NewtonThrustAbilityDB>();
            double mass = entity.GetDataBlob<MassVolumeDB>().MassTotal;
            double seconds = LowThrustSpiral.SecondsBetween(Mu(db.SOIParent, entity), db.Radius_m, db.TargetRadius_m,
                mass, thrust.ThrustInNewtons * throttle, thrust.FuelBurnRate * throttle);
            var pulse = entity.Manager.ManagerSubpulses;
            // The hotloop period is scaled for background systems, so look one scaled tick ahead.
            double horizon = 3600 * Math.Max(1, pulse.FrequencyMultiplier) + 60;
            if (!double.IsFinite(seconds) || seconds > horizon)
                return;
            DateTime at = db.LastProcessDateTime + TimeSpan.FromSeconds(Math.Max(seconds, 1));
            if (at > pulse.NextSafeInterruptTime)
                pulse.AddEntityInterupt(at, nameof(LowThrustSpiralProcessor), entity);
        }

        /// <summary>
        /// The ship is still flying this leg: on an orbit around the leg's parent, and no warp,
        /// Newtonian burn or SOI change has replaced it.
        /// </summary>
        static bool StillOurs(Entity entity, LowThrustSpiralDB db)
        {
            if (entity.HasDataBlob<WarpMovingDB>() || entity.HasDataBlob<NewtonMoveDB>() || entity.HasDataBlob<NewtonSimpleMoveDB>())
                return false;
            return entity.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.Parent == db.SOIParent;
        }

        /// <summary>Put the ship on the circular orbit at the leg's current radius and angle.</summary>
        internal static void SetCircularOrbit(Entity entity, LowThrustSpiralDB db, DateTime at)
            => SetCircularOrbit(entity, db.SOIParent, db.Radius_m, db.Angle_rad, db.Sense, at);

        internal static void SetCircularOrbit(Entity entity, Entity parent, double radius, double angle, int sense, DateTime at)
        {
            double mu = Mu(parent, entity);
            var pos = new Vector3(radius * Math.Cos(angle), radius * Math.Sin(angle), 0);
            double speed = Math.Sqrt(mu / radius) * (sense >= 0 ? 1 : -1);
            var vel = new Vector3(-Math.Sin(angle) * speed, Math.Cos(angle) * speed, 0);
            var orbit = OrbitDB.FromVector(parent, entity.GetDataBlob<MassVolumeDB>().MassDry,
                parent.GetDataBlob<MassVolumeDB>().MassDry, pos, vel, at);
            entity.SetDataBlob(orbit);
            if (entity.TryGetDataBlob<PositionDB>(out var position))
            {
                if (position.Parent != parent)
                    position.SetParent(parent);
                position.RelativePosition = pos;
            }
        }
    }
}
