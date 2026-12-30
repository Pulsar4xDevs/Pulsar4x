using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Energy
{
    /// <summary>Where a ship's power comes from and goes to, kW: what each kind of source makes and the batteries give, and what each kind of load gets.</summary>
    public sealed record ShipPowerFlow(double Solar, double Isotopes, double Reactor, double Cells, double Batteries,
        double LifeSupport, double Engines, double Sensors, double OtherLoads)
    {
        double[] Values => new[] { Solar, Isotopes, Reactor, Cells, Batteries, LifeSupport, Engines, Sensors, OtherLoads };

        /// <summary>The mean of this over <paramref name="mine"/> seconds and <paramref name="other"/> over <paramref name="its"/>.</summary>
        public ShipPowerFlow Mean(double mine, ShipPowerFlow other, double its)
        {
            double M(double a, double b) => Math.Round((a * mine + b * its) / (mine + its), 3);
            return new(M(Solar, other.Solar), M(Isotopes, other.Isotopes), M(Reactor, other.Reactor), M(Cells, other.Cells), M(Batteries, other.Batteries),
                M(LifeSupport, other.LifeSupport), M(Engines, other.Engines), M(Sensors, other.Sensors), M(OtherLoads, other.OtherLoads));
        }

        /// <summary>True when no figure differs by more than half a percent.</summary>
        public bool Near(ShipPowerFlow other)
        {
            var (a, b) = (Values, other.Values);
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(a[i] - b[i]) > Math.Max(0.001, 0.005 * Math.Max(Math.Abs(a[i]), Math.Abs(b[i]))))
                    return false;
            return true;
        }
    }

    /// <summary>A stretch of a ship's time and its mean flow over it.</summary>
    public sealed record ShipPowerSample(DateTime From, DateTime To, ShipPowerFlow Flow);

    /// <summary>
    /// A ship's recent power, for the graphs of the Power window (<see cref="EnergyGenAbilityDB.PowerLog"/>). A steady ship is one long
    /// stretch, however often its plant runs, and changes within an hour are one: a warp bubble's second is spread over it.
    /// </summary>
    public static class ShipPowerLog
    {
        public const double Days = 10;
        const int MostSamples = 120;
        const double Shortest_s = 3600;

        /// <summary>Adds what the ship did from <paramref name="from"/> to <paramref name="to"/>, and drops what is too old.</summary>
        internal static void Add(List<ShipPowerSample> log, DateTime from, DateTime to, ShipPowerFlow flow)
        {
            double seconds = (to - from).TotalSeconds;
            if (!(seconds > 0))
                return;
            if (log.Count > 0 && log[^1] is var last && (last.To - last.From).TotalSeconds is var length
                && (length < Shortest_s || last.Flow.Near(flow)))
                log[^1] = last with { To = to > last.To ? to : last.To, Flow = last.Flow.Near(flow) ? last.Flow : last.Flow.Mean(length, flow, seconds) };
            else
                log.Add(new ShipPowerSample(from, to, flow));
            int old = 0;
            while (old < log.Count - 1 && ((to - log[old].To).TotalDays > Days || log.Count - old > MostSamples))
                old++;
            if (old > 0)
                log.RemoveRange(0, old);
        }

        /// <summary>
        /// The mean flow over the next <paramref name="seconds"/> from the ship's state now: until its batteries are full or empty,
        /// and after it (<see cref="EnergyGenProcessor.Phases"/>). With 0 seconds, the flow now.
        /// </summary>
        internal static ShipPowerFlow Flow(Entity ship, EnergyGenAbilityDB db, double seconds)
        {
            double life = ShipCrew.LifeSupport(ship);
            var now = EnergyGenProcessor.Dispatch(db, true, true);
            double until = EnergyGenProcessor.Phases(db).tA;
            if (until > seconds || (until > 0 && seconds <= 0))
                return Of(db, life, now);
            var after = Of(db, life, now.discharge > 0 ? EnergyGenProcessor.Dispatch(db, true, false) : EnergyGenProcessor.Dispatch(db, false, true));
            return until > 0 ? Of(db, life, now).Mean(until, after, seconds - until) : after;
        }

        /// <summary>The log up to <paramref name="now"/>. A ship with nothing changing is not run, so its last stretch is added here.</summary>
        internal static List<ShipPowerSample> UpTo(Entity ship, EnergyGenAbilityDB db, DateTime now)
        {
            var log = new List<ShipPowerSample>(db.PowerLog);
            if (CanRun(db))
            {
                Add(log, db.dateTimeLastProcess, now, Flow(ship, db, (now - db.dateTimeLastProcess).TotalSeconds));
                // A new ship has no past yet: how it stands now.
                if (log.Count == 0)
                    log.Add(new ShipPowerSample(now, now, Flow(ship, db, 0)));
            }
            return log;
        }

        internal static bool CanRun(EnergyGenAbilityDB db)
            => db.EnergyType?.UniqueID is { } id && db.EnergyStored.ContainsKey(id) && db.EnergyStoreMax.ContainsKey(id);

        /// <summary>Splits a dispatch by source, in the order they carry the load (<see cref="EnergyGenProcessor.BurnRates"/>), and by load.</summary>
        static ShipPowerFlow Of(EnergyGenAbilityDB db, double life, (double mustRun, double loads, double chargeIn, double discharge, double produced) d)
        {
            double rest = Math.Max(0, d.produced);
            double Take(double most)
            {
                double part = Math.Min(rest, Math.Max(0, most));
                rest -= part;
                return Math.Round(part, 3);
            }
            double lifeSupport = db.Demand > 0 ? d.mustRun * Math.Clamp(life / db.Demand, 0, 1) : 0;
            double sensors = db.AuxDemand > 0 ? d.loads * Math.Clamp(db.SensorDemand / db.AuxDemand, 0, 1) : 0;
            return new(Take(db.MaxOutputFromSolar), Take(db.DecayOutputMax), Take(db.ReactorOutputMax), Take(db.CellsOutputMax), Math.Round(d.discharge, 3),
                Math.Round(lifeSupport, 3), Math.Round(d.mustRun - lifeSupport, 3), Math.Round(sensors, 3), Math.Round(d.loads - sensors, 3));
        }

        /// <summary>True for a part whose draw counts as sensors, not as one of the other loads.</summary>
        internal static bool IsSensorLoad(ComponentDesign design)
            => design.HasAttribute<SensorReceiverAtb>()
               || design.HasAttribute<GeoSurveys.GeoSurveyAtb>()
               || design.HasAttribute<global::Pulsar4X.JumpPoints.GravSurveyAtb>();
    }
}
