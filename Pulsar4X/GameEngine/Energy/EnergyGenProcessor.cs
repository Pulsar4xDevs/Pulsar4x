using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Orbital;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine;

namespace Pulsar4X.Energy
{
    public class EnergyGenProcessor : IInstanceProcessor
    {

        public static void EnergyGen(Entity entity, DateTime atDateTime)
        {
            if (!entity.TryGetDataBlob<EnergyGenAbilityDB>(out var _energyGenDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));

            // Lasers draw only while engaged: a target lost without an order is noticed here (LaserEngagement).
            LaserEngagement.RefreshAuxDemand(entity);

            // Kilowatts are kilojoules per second. Warp books the bubble by rewinding
            // one second and integrating forward with the creation demand set, so a
            // backwards call only moves the mark. A zero step does not add energy;
            // AddDemand processes the current instant before it changes the demand.
            double dt = (atDateTime - _energyGenDB.dateTimeLastProcess).TotalSeconds;
            if (dt < 0)
            {
                _energyGenDB.dateTimeLastProcess = atDateTime;
                return;
            }

            // A ship with loads (sensors) or batteries but no generator has nothing to run yet.
            if (_energyGenDB.EnergyType == null
                || !_energyGenDB.EnergyStored.ContainsKey(_energyGenDB.EnergyType.UniqueID)
                || !_energyGenDB.EnergyStoreMax.ContainsKey(_energyGenDB.EnergyType.UniqueID))
            {
                _energyGenDB.dateTimeLastProcess = atDateTime;
                return;
            }

            _energyGenDB.LocalFuel = EnergyGenAbilityDB.SaneFuel(_energyGenDB.LocalFuel);

            // If the reactor (or the fuel cells' propellant) runs dry inside this step, run up
            // to the empty instant with it on, then the rest of the step without it. The empty
            // instant accounts for the store filling or emptying in the same step. Both can run
            // out in one step, so up to two passes.
            for (int pass = 0; pass < 2 && dt > 0; pass++)
            {
                double left = (atDateTime - _energyGenDB.dateTimeLastProcess).TotalSeconds;
                if (!(left > 0))
                    break;
                double tReactor = _energyGenDB.ReactorOutOfFuel ? double.PositiveInfinity : FuelOutTime(_energyGenDB, left);
                double tCells = _energyGenDB.CellsOutputMax > 0 ? CellFuelOutTime(_energyGenDB, left) : double.PositiveInfinity;
                double tEmpty = Math.Min(tReactor, tCells);
                if (!(tEmpty < left))
                    break;
                DateTime emptyAt = _energyGenDB.dateTimeLastProcess + TimeSpan.FromSeconds(tEmpty);
                if (emptyAt > _energyGenDB.dateTimeLastProcess && emptyAt < atDateTime)
                    Integrate(entity, _energyGenDB, emptyAt);
                if (tReactor <= tCells)
                    _energyGenDB.LocalFuel = 0;
                else
                    EmptyCellFuel(entity, _energyGenDB);
            }
            Integrate(entity, _energyGenDB, atDateTime);
        }

        /// <summary>
        /// <see cref="EnergyGen"/> for warp's one-second bubble creation or collapse pulse. The pulse
        /// draws the bubble cost from the store in one second, far above any continuous discharge
        /// rate (a whole store in a second would be thousands of C), so the discharge limit is
        /// lifted for this integration only. Batteries take short pulses well above their
        /// continuous rating; holding the pulse to that rating would leave most of the bubble cost
        /// unmet without any refusal, which is worse than either.
        /// </summary>
        internal static void EnergyGenPulse(Entity entity, DateTime atDateTime)
        {
            if (!entity.TryGetDataBlob<EnergyGenAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
            bool was = db.PulseUnclamped;
            db.PulseUnclamped = true;
            try
            {
                EnergyGen(entity, atDateTime);
            }
            finally
            {
                db.PulseUnclamped = was;
            }
        }

        /// <summary>
        /// Brings the blob up to the entity's current time before an install change,
        /// when it can be processed (an energy type and a store are set up).
        /// </summary>
        internal static void CatchUp(Entity entity, EnergyGenAbilityDB db)
        {
            if (entity.Manager == null || db.EnergyType == null)
                return;
            string id = db.EnergyType.UniqueID;
            if (!db.EnergyStored.ContainsKey(id) || !db.EnergyStoreMax.ContainsKey(id))
                return;
            EnergyGen(entity, entity.StarSysDateTime);
        }

        /// <summary>
        /// A step has at most two phases. Phase A runs until the store fills (charging) or
        /// empties (draining). Phase B follows the demand with a full store, or stays at full
        /// output with an empty one. tA is phase A's length in seconds (0 if none); pA and pB are
        /// the kW produced in each phase.
        /// The battery limits shape phase A: charging takes at most <see cref="EnergyGenAbilityDB.ChargeLimit_kW"/>
        /// of the output left at Battery charge and stores that times the charge efficiency; draining gives
        /// at most <see cref="EnergyGenAbilityDB.DischargeLimit_kW"/> (the rest of the shortfall goes unmet).
        /// Who gets what follows the ship's priority order (<see cref="Dispatch"/>).
        /// </summary>
        internal static (double tA, double pA, double pB) Phases(EnergyGenAbilityDB db)
        {
            string energyType = db.EnergyType.UniqueID;
            double stored = db.EnergyStored[energyType];
            double storeMax = db.EnergyStoreMax[energyType];
            double freestore = Math.Max(0, storeMax - stored);
            var now = Dispatch(db, true, true);
            double charge = now.chargeIn * db.ChargeEfficiency;

            // With a full store, Battery charge takes nothing and the entries below it get its share.
            // Draining needs an entry above Battery charge to be short, so the output is all used and
            // stays so once the store is empty: then pB is the same as now.
            double pB = Dispatch(db, false, true).produced;
            if (freestore > 0 && charge > 0)
                return (freestore / charge, now.produced, pB);
            if (stored > 0 && now.discharge > 0)
                return (stored / now.discharge, now.produced, pB);
            return (0, pB, pB);
        }

        /// <summary>
        /// The store's rates at the current demand, whether or not it has room or charge:
        /// charge, kJ/s into the store (after the charge loss); chargeIn, kW the plant puts into
        /// charging; discharge, kJ/s out of the store toward an unmet demand. Never both at once.
        /// </summary>
        internal static (double charge, double chargeIn, double discharge) StoreRates(EnergyGenAbilityDB db)
        {
            var now = Dispatch(db, true, true);
            return (now.chargeIn * db.ChargeEfficiency, now.chargeIn, now.discharge);
        }

        /// <summary>
        /// Shares the plant's output now down the ship's <see cref="EnergyGenAbilityDB.PriorityOrder"/>, top
        /// first (docs/plans/ship-power-priority-order.md). <paramref name="room"/>: the store can take charge;
        /// <paramref name="charged"/>: it can give some.
        /// The must-run demand (always first) takes the output first, and the batteries cover its shortfall.
        /// Loads take what is left at their place, and the rest from the batteries when they stand below
        /// Battery discharge and above Battery charge. Battery charge takes up to the charge limit from what is
        /// left. Nothing below Battery charge draws on the batteries, so they never charge and discharge at once.
        /// mustRun, loads: kW served (output and batteries); chargeIn: kW into charging, before the loss;
        /// discharge: kW out of the batteries; produced: kW the plant makes.
        /// With the default order these are the old sums, in the same order, so the numbers do not change.
        /// </summary>
        internal static (double mustRun, double loads, double chargeIn, double discharge, double produced) Dispatch(
            EnergyGenAbilityDB db, bool room, bool charged)
        {
            IReadOnlyList<ShipPowerPriority> order = (IReadOnlyList<ShipPowerPriority>?)db.PriorityOrder ?? ShipPowerPriorityOrder.Default;
            double output = db.TotalOutputMax;
            double left = output;
            double battery = charged ? Math.Max(0, db.DischargeLimit_kW) : 0;
            bool batteryOn = false;
            bool belowCharge = false;
            double mustRun = 0, loads = 0, chargeIn = 0, discharge = 0, produced = 0;
            for (int i = 0; i < order.Count; i++)
            {
                switch (order[i])
                {
                    case ShipPowerPriority.MustRun:
                    {
                        // The raw demand, as before: a tiny negative left by booking and unbooking adds to the spare.
                        double grid = Math.Min(left, db.Demand);
                        left -= grid;
                        produced += Math.Max(0, grid);
                        double fromBattery = Math.Min(battery, Math.Max(0, db.Demand - grid));
                        battery -= fromBattery;
                        discharge += fromBattery;
                        mustRun = Math.Max(0, grid) + fromBattery;
                        break;
                    }
                    case ShipPowerPriority.Loads:
                    {
                        double want = Math.Max(0, db.AuxDemand);
                        double grid = Math.Min(left, want);
                        left -= grid;
                        produced += grid;
                        double fromBattery = batteryOn && !belowCharge ? Math.Min(battery, want - grid) : 0;
                        battery -= fromBattery;
                        discharge += fromBattery;
                        loads = grid + fromBattery;
                        break;
                    }
                    case ShipPowerPriority.BatteryDischarge:
                        batteryOn = true;
                        break;
                    case ShipPowerPriority.BatteryCharge:
                    {
                        belowCharge = true;
                        double want = room ? Math.Max(0, db.ChargeLimit_kW) : 0;
                        if (left > 0 && want >= left)
                        {
                            // The batteries take all that is left: the plant runs flat out.
                            chargeIn = left;
                            left = 0;
                            produced = output;
                        }
                        else
                        {
                            chargeIn = Math.Min(left, want);
                            left -= chargeIn;
                            produced += chargeIn;
                        }
                        break;
                    }
                }
            }
            return (mustRun, loads, chargeIn, discharge, produced);
        }

        /// <summary>
        /// Sets the ship's power priority order (a copy of <paramref name="order"/>). The plant runs up to now
        /// on the old order first, then a zero step books the next fill or empty at the new one. Returns why
        /// not, or null when set.
        /// </summary>
        public static string? SetPriorityOrder(Entity ship, IReadOnlyList<ShipPowerPriority> order)
        {
            if (ship == null || ship.HasDataBlob<Pulsar4X.Colonies.ColonyInfoDB>() || !ship.TryGetDataBlob<EnergyGenAbilityDB>(out var db))
                return "This ship has no power plant.";
            if (ShipPowerPriorityOrder.Refusal(order) is { } refusal)
                return refusal;
            if (ship.Manager == null)
            {
                db.PriorityOrder = order.ToList();
                return null;
            }
            DateTime at = ship.StarSysDateTime < db.dateTimeLastProcess ? db.dateTimeLastProcess : ship.StarSysDateTime;
            EnergyGen(ship, at);
            db.PriorityOrder = order.ToList();
            EnergyGen(ship, at);
            return null;
        }

        /// <summary>
        /// The battery's rate now, kJ/s: + while it charges (after loss), - while it drains, 0 when
        /// it is full with spare output, empty with a shortfall, or idle.
        /// </summary>
        public static double BatteryRate(EnergyGenAbilityDB db)
        {
            if (db.EnergyType == null || !db.EnergyStored.TryGetValue(db.EnergyType.UniqueID, out double stored)
                || !db.EnergyStoreMax.TryGetValue(db.EnergyType.UniqueID, out double storeMax))
                return 0;
            var (charge, _, discharge) = StoreRates(db);
            if (charge > 0 && storeMax - stored > 1e-9)
                return charge;
            if (discharge > 0 && stored > 1e-9)
                return -discharge;
            return 0;
        }

        /// <summary>
        /// Reactor fuel burn in kg/s while the plant produces this many kW.
        /// Solar carries the load first, the reactor the rest.
        /// </summary>
        internal static double BurnRate(EnergyGenAbilityDB db, double producedKw)
            => BurnRates(db, producedKw).reactor;

        /// <summary>
        /// Fuel burn in kg/s while the plant produces this many kW. Solar and isotopes carry the
        /// load first (they cost nothing to run), then the reactor, then the fuel cells.
        /// reactor: built-in fuel; cells: propellant from the hold.
        /// </summary>
        internal static (double reactor, double cells) BurnRates(EnergyGenAbilityDB db, double producedKw)
        {
            double rest = Math.Max(0, producedKw - db.MaxOutputFromSolar - db.DecayOutputMax);
            double reactorMax = db.ReactorOutputMax;
            double reactor = 0;
            if (reactorMax > 0)
            {
                double fromReactor = Math.Min(rest, reactorMax);
                reactor = db.TotalFuelUseAtMax.maxUse * (fromReactor / reactorMax);
                rest -= fromReactor;
            }
            double cells = 0;
            double cellsMax = db.CellsOutputMax;
            if (cellsMax > 0 && rest > 0)
                cells = db.CellFuelUseAtMax.maxUse * Math.Min(1, rest / cellsMax);
            return (reactor, cells);
        }

        /// <summary>Seconds into a dt step at which the cells' propellant in the hold runs out, or +infinity.</summary>
        internal static double CellFuelOutTime(EnergyGenAbilityDB db, double dt)
        {
            double fuel = db.CellFuelAvailable_kg;
            var (tA, pA, pB) = Phases(db);
            double a = Math.Min(tA, dt);
            double rA = BurnRates(db, pA).cells;
            double rB = BurnRates(db, pB).cells;
            if (rA * a >= fuel)
                return rA > 0 ? fuel / rA : double.PositiveInfinity;
            return rB > 0 ? a + (fuel - rA * a) / rB : double.PositiveInfinity;
        }

        /// <summary>Takes burnt cell propellant out of the hold, whole units at a time; the rest stays as a debt.</summary>
        internal static void TakeCellFuel(Entity entity, EnergyGenAbilityDB db, double kg)
        {
            if (!(kg > 0) || !double.IsFinite(kg))
                return;
            db.CellFuelDebt_kg = Math.Max(0, db.CellFuelDebt_kg) + kg;
            var fuel = db.CellFuel;
            if (fuel == null || !(fuel.MassPerUnit > 0) || !entity.TryGetDataBlob<Storage.CargoStorageDB>(out var cargo))
                return;
            long units = (long)Math.Floor(db.CellFuelDebt_kg / fuel.MassPerUnit);
            if (units <= 0)
                return;
            long removed = Storage.CargoMath.RemoveCargoByUnit(cargo, fuel, units);
            db.CellFuelDebt_kg = removed < units ? 0 : db.CellFuelDebt_kg - removed * fuel.MassPerUnit;
            if (removed > 0)
                Storage.CargoTransferProcessor.UpdateMassFuelAndDeltaV(entity);
        }

        /// <summary>The cells ran dry: whatever is left of the propellant (under a unit) is spent.</summary>
        static void EmptyCellFuel(Entity entity, EnergyGenAbilityDB db)
        {
            var fuel = db.CellFuel;
            if (fuel != null && entity.TryGetDataBlob<Storage.CargoStorageDB>(out var cargo))
            {
                long units = Storage.CargoMath.GetUnitsStored(cargo, fuel, false);
                if (units > 0 && Storage.CargoMath.RemoveCargoByUnit(cargo, fuel, units) > 0)
                    Storage.CargoTransferProcessor.UpdateMassFuelAndDeltaV(entity);
            }
            db.CellFuelDebt_kg = 0;
        }

        /// <summary>
        /// Seconds into a dt step at which LocalFuel runs out, or +infinity if it lasts.
        /// </summary>
        internal static double FuelOutTime(EnergyGenAbilityDB db, double dt)
        {
            double fuel = db.LocalFuel;
            var (tA, pA, pB) = Phases(db);
            double a = Math.Min(tA, dt);
            double rA = BurnRate(db, pA);
            double rB = BurnRate(db, pB);
            if (rA * a >= fuel)
                return rA > 0 ? fuel / rA : double.PositiveInfinity;
            return rB > 0 ? a + (fuel - rA * a) / rB : double.PositiveInfinity;
        }

        /// <summary>
        /// One step of dt seconds at the current demand and plant output.
        /// delta: kJ into (+) or out of (-) the store. load: (demand + charge rate) / max output,
        /// clamped 0..1, averaged over the step. burn: reactor fuel in kg.
        /// </summary>
        internal static (double delta, double load, double burn) Step(EnergyGenAbilityDB db, double dt)
        {
            var (delta, load, burn, _) = StepWithCells(db, dt);
            return (delta, load, burn);
        }

        /// <summary><see cref="Step"/> plus the fuel cells' propellant burn in kg.</summary>
        internal static (double delta, double load, double burn, double cellBurn) StepWithCells(EnergyGenAbilityDB db, double dt)
        {
            string energyType = db.EnergyType.UniqueID;
            double stored = db.EnergyStored[energyType];
            double storeMax = db.EnergyStoreMax[energyType];
            double freestore = Math.Max(0, storeMax - stored);

            double maxOutput = db.TotalOutputMax;
            var (charge, _, discharge) = StoreRates(db);
            double delta = charge > 0 ? Math.Min(charge * dt, freestore)
                : discharge > 0 ? -Math.Min(discharge * dt, stored)
                : 0;

            var (tA, pA, pB) = Phases(db);
            double produced;
            double burn = 0;
            double cellBurn = 0;
            if (dt > 0)
            {
                double a = Math.Min(tA, dt);
                produced = (pA * a + pB * (dt - a)) / dt;
                var rA = BurnRates(db, pA);
                var rB = BurnRates(db, pB);
                burn = rA.reactor * a + rB.reactor * (dt - a);
                cellBurn = rA.cells * a + rB.cells * (dt - a);
            }
            else
            {
                produced = tA > 0 ? pA : pB;
            }

            double load = 0;
            if (maxOutput > 0)
                load = GeneralMath.Clamp(produced / maxOutput, 0, 1);
            return (delta, load, burn, cellBurn);
        }

        /// <summary>
        /// Stores further off than this never fill or empty as far as interrupts go: the processor's regular run covers
        /// them, and a near-zero rate would otherwise overflow TimeSpan or DateTime.
        /// </summary>
        internal const double MaxInteruptSeconds = 100.0 * 365.25 * 24 * 3600;

        /// <summary>
        /// When a store that fills or empties in <paramref name="seconds"/> needs its interrupt (at least 1 s, whole
        /// seconds), or null when that is never or beyond <see cref="MaxInteruptSeconds"/> (or the calendar's end).
        /// </summary>
        internal static DateTime? InteruptAfter(DateTime atDateTime, double seconds)
        {
            if (double.IsNaN(seconds) || seconds > MaxInteruptSeconds)
                return null;
            double whole = Math.Max(1, Math.Ceiling(seconds));
            if (whole > (DateTime.MaxValue - atDateTime).TotalSeconds)
                return null;
            return atDateTime + TimeSpan.FromSeconds(whole);
        }

        static void Integrate(Entity entity, EnergyGenAbilityDB _energyGenDB, DateTime atDateTime)
        {
            double dt = (atDateTime - _energyGenDB.dateTimeLastProcess).TotalSeconds;
            string energyType = _energyGenDB.EnergyType.UniqueID;
            var stored = _energyGenDB.EnergyStored[energyType];
            var storeMax = _energyGenDB.EnergyStoreMax[energyType];
            double freestore = Math.Max(0, storeMax - stored);

            double totaldemand = _energyGenDB.Demand + freestore;
            var (charge, _, discharge) = StoreRates(_energyGenDB);
            var (delta, load, burn, cellBurn) = StepWithCells(_energyGenDB, dt);
            if (dt > 0)
                ShipPowerLog.Add(_energyGenDB.PowerLog, _energyGenDB.dateTimeLastProcess, atDateTime, ShipPowerLog.Flow(entity, _energyGenDB, dt));
            _energyGenDB.EnergyStored[energyType] = stored + delta;

            double nowStored = stored + delta;
            double nowFree = Math.Max(0, storeMax - nowStored);
            if (charge > 0 && nowFree > 0)
            {
                if (InteruptAfter(atDateTime, nowFree / charge) is { } interuptTime)
                    entity.Manager.ManagerSubpulses.AddEntityInterupt(interuptTime, nameof(EnergyGenProcessor), entity);
            }
            else if (discharge > 0 && nowStored > 0)
            {
                if (InteruptAfter(atDateTime, nowStored / discharge) is { } interuptTime)
                    entity.Manager.ManagerSubpulses.AddEntityInterupt(interuptTime, nameof(EnergyGenProcessor), entity);
            }

            _energyGenDB.Load = load;
            _energyGenDB.Output = dt > 0 ? delta / dt : 0;
            _energyGenDB.LocalFuel = Math.Max(0, _energyGenDB.LocalFuel - burn);
            TakeCellFuel(entity, _energyGenDB, cellBurn);

            _energyGenDB.dateTimeLastProcess = atDateTime;

            // Crew plan phase 4: life support is must-run; an empty store the plant cannot cover is an event.
            Pulsar4X.Ships.ShipCrew.CheckLifeSupport(entity, _energyGenDB, nowStored, atDateTime);

            var histogram = _energyGenDB.Histogram;
            int hgFirstIdx = _energyGenDB.HistogramIndex;
            int hgLastIdx;
            if (hgFirstIdx == 0)
                hgLastIdx = histogram.Count - 1;
            else
                hgLastIdx = hgFirstIdx - 1;

            var hgFirstObj = histogram[hgFirstIdx];
            var hgLastObj = histogram[hgLastIdx];
            int optime = hgLastObj.seconds;

            int newoptime = (int)(optime + dt);

            var nexval = (foo: _energyGenDB.Output, demand: totaldemand, store: stored, newoptime);

            if(histogram.Count < _energyGenDB.HistogramSize)
                histogram.Add(nexval);
            else
            {
                histogram[hgFirstIdx] = nexval;
                if (hgFirstIdx == histogram.Count - 1)
                    _energyGenDB.HistogramIndex = 0;
                else
                {
                    _energyGenDB.HistogramIndex++;
                }
            }
        }


        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            EnergyGen(entity, atDateTime);
        }
    }
}