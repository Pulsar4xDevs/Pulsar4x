using System;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Orbits
{
    /// <summary>
    /// Marks a body whose <see cref="OrbitDB"/> is refreshed on the slow (hourly) cadence by
    /// <see cref="OrbitUpdateSlowProcessor"/> instead of every 5 minutes by <see cref="OrbitProcessor"/>.
    /// The slow counterpart of <see cref="OrbitUpdateOftenDB"/>, but a marker rather than an OrbitDB
    /// subclass: the body keeps its plain OrbitDB, so the ~300 places that look up OrbitDB (mining,
    /// survey, transfer windows, sensors, planners, the map) see no difference.
    /// Its <see cref="PositionDB"/> solves the orbit on read (<see cref="PositionDB.RelativePosition"/>),
    /// so positions stay exact between refreshes; only PositionDB.Velocity and GetKeplerElements
    /// are hourly. Which bodies are slow: <see cref="SlowOrbits.IsSlow"/>.
    /// </summary>
    public class OrbitUpdateSlowDB : BaseDataBlob
    {
        [JsonConstructor]
        public OrbitUpdateSlowDB() { }

        public override object Clone() => new OrbitUpdateSlowDB();

        internal override void OnSetToEntity()
        {
            if (OwningEntity != null && OwningEntity.TryGetDataBlob<OrbitDB>(out var orbit))
                SlowOrbits.Link(orbit);
        }

        internal override void OnRemovedFromEntity()
        {
            if (OwningEntity != null && OwningEntity.IsValid && OwningEntity.TryGetDataBlob<OrbitDB>(out var orbit))
                SlowOrbits.Unlink(orbit);
        }
    }

    /// <summary>
    /// The slow-cadence rule. A body is slow when its orbit sweeps no more than
    /// <see cref="MaxDegreesPerInterval"/> of mean anomaly per <see cref="Interval"/>
    /// (period of at least <see cref="MinPeriod"/>, 300 days). That keeps the hourly cache of its
    /// velocity and Kepler elements no further behind than the Moon's already is at the 5-minute
    /// cadence (0.046 degrees). Only system bodies (planets, moons, asteroids, comets) on a bound
    /// orbit around a parent qualify: ships change orbit and motion type often and stay on the 5-minute pass.
    /// </summary>
    public static class SlowOrbits
    {
        public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
        public const double MaxDegreesPerInterval = 0.05;
        public static readonly TimeSpan MinPeriod = TimeSpan.FromSeconds(360.0 * 3600.0 / MaxDegreesPerInterval);

        public static bool IsSlow(OrbitDB orbit)
        {
            var entity = orbit.OwningEntity;
            if (entity == null || !entity.IsValid)
                return false;
            if (orbit.GetType() != typeof(OrbitDB))
                return false;
            if (orbit.Parent == null || orbit.IsStationary || !(orbit.Eccentricity < 1))
                return false;
            if (orbit.OrbitalPeriod == TimeSpan.MaxValue || orbit.OrbitalPeriod < MinPeriod)
                return false;
            return entity.HasDataBlob<SystemBodyInfoDB>();
        }

        /// <summary>
        /// Decide once per OrbitDB instance (new game, first pass after a load, or a replacement orbit):
        /// add or drop the marker so the saved marker always agrees with the rule, then link the
        /// exact-position getter. Idempotent. True when this call added the marker (the body just
        /// moved to the slow cadence); false for a marker already there, as after a load.
        /// </summary>
        internal static bool Classify(OrbitDB orbit)
        {
            var entity = orbit.OwningEntity;
            if (entity == null || !entity.IsValid || entity.Manager == null)
                return false;
            orbit.SlowChecked = true;
            bool slow = IsSlow(orbit);
            bool marked = entity.HasDataBlob<OrbitUpdateSlowDB>();
            if (slow && !marked)
            {
                entity.SetDataBlob(new OrbitUpdateSlowDB()); // OnSetToEntity links
                return true;
            }
            if (!slow && marked)
                entity.RemoveDataBlob<OrbitUpdateSlowDB>();   // OnRemovedFromEntity unlinks
            else if (slow)
                Link(orbit);                                  // saved marker, after a load
            else
                orbit.UpdateSlow = false;
            return false;
        }

        internal static void Link(OrbitDB orbit)
        {
            orbit.UpdateSlow = true;
            if (orbit.OwningEntity != null && orbit.OwningEntity.TryGetDataBlob<PositionDB>(out var pos))
                pos.LinkExactOrbit(orbit);
        }

        internal static void Unlink(OrbitDB orbit)
        {
            orbit.UpdateSlow = false;
            if (orbit.OwningEntity != null && orbit.OwningEntity.TryGetDataBlob<PositionDB>(out var pos)
                && pos.ExactOrbit == orbit)
                pos.UnlinkExactOrbit();
        }
    }

    /// <summary>
    /// Hourly refresh of slow bodies (<see cref="OrbitUpdateSlowDB"/>): their OrbitDB position cache and
    /// PositionDB velocity / Kepler elements. Same maths as <see cref="OrbitProcessor"/>.
    /// </summary>
    public class OrbitUpdateSlowProcessor : IHotloopProcessor
    {
        public TimeSpan RunFrequency => SlowOrbits.Interval;

        public TimeSpan FirstRunOffset => TimeSpan.FromTicks(0);

        public Type GetParameterType => typeof(OrbitUpdateSlowDB);

        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            DateTime toDate = entity.Manager!.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            if (entity.TryGetDataBlob<OrbitDB>(out var orbit))
                Update(orbit, toDate);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            DateTime toDate = manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            var marks = manager.GetAllDataBlobsOfType<OrbitUpdateSlowDB>();
            foreach (var mark in marks)
            {
                var entity = mark.OwningEntity;
                if (entity == null || !entity.IsValid || !entity.TryGetDataBlob<OrbitDB>(out var orbit))
                    continue;
                Update(orbit, toDate);
            }
            return marks.Count;
        }

        static void Update(OrbitDB orbit, DateTime toDate)
        {
            if (!orbit.SlowChecked)
                SlowOrbits.Classify(orbit);
            if (!orbit.UpdateSlow || orbit.OwningEntity is null)
                return; // the 5-minute pass has it
            if (OrbitProcessor.TryRelativePosition(orbit, toDate, out var position, out double ta))
                orbit._position = (Vector2)position;
            MoveStateProcessor.ProcessForType(orbit, toDate, ta);
        }
    }
}
