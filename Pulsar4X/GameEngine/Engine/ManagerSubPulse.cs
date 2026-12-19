using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using GameEngine.Engine.Orders;
using Pulsar4X.Datablobs;
using Pulsar4X.Interfaces;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Engine
{

    /// <summary>
    /// handles and processes entities for a specific datetime.
    /// TODO:  handle removal of entities from the system.
    /// TODO:  handle removal of ability datablobs from an entity
    /// TODO:  handle passing an entity from this system to another, and carry it's subpulses/interupts across.
    /// </summary>
    [JsonObject(MemberSerialization.OptIn)]
    public class ManagerSubPulse
    {
        private Game _game;

        public PerformanceStopwatch Performance { get; private set; } = new PerformanceStopwatch();

        private readonly object _lock = new();
        [JsonProperty]
        private TimeQueue<(string, Entity)> _instanceProcessorsQueue = new();
        public TimeQueue<(string, Entity)> InstanceProcessorsQueue {
            get {
                lock (_lock)
                {
                    return new TimeQueue<(string, Entity)>(_instanceProcessorsQueue);
                }
            }
            private set {}
        }

        [JsonProperty]
        public SafeDictionary<Type , DateTime?> HotLoopProcessorsNextRun { get; private set;} = new();

        /// <summary>
        /// Multiplier applied to hotloop processor RunFrequency.
        /// 1.0 = normal (Foreground), >1.0 = slower (Background).
        /// </summary>
        [JsonProperty]
        public double FrequencyMultiplier { get; set; } = 1.0;

        //public readonly ConcurrentDictionary<Type, TimeSpan> ProcessTime = new ConcurrentDictionary<Type, TimeSpan>();
        public bool IsProcessing = false;
        bool _instanceProcessorsRunning = false;
        public string CurrentProcess = "Waiting";

        private ProcessorManager _processManager;

        private EntityManager _entityManager;

        /// <summary>
        /// Fires when the system date is updated,
        /// Any entitys that have move (though not neccicarly orbits) will have updated
        /// other systems may not be in sync on this event.
        /// </summary>
        public event DateChangedEventHandler SystemDateChangedEvent;

        /// <summary>
        /// Invoke the SystemDateChangedEvent
        /// </summary>
        /// <param name="state"></param>
        private void InvokeDateChange(object state)
        {
            //Event logevent = new Event(_systemLocalDateTime, "System Date Change", _entityManager.ID, null, null, null);
            //logevent.EventType = EventType.SystemDateChange;
            //_entityManager.Game.EventLog.AddEvent(logevent);
            int threadID = Thread.CurrentThread.ManagedThreadId;
            SystemDateChangedEvent?.Invoke(StarSysDateTime);
        }


        [JsonProperty] private DateTime _systemLocalDateTime;
        private DateTime _processToDateTime;
        private DateTime _subStepDateTime;
        public DateTime StarSysDateTime
        {
            get { return _systemLocalDateTime; }
            private set
            {
                if (value < _systemLocalDateTime)
                    throw new Exception("Temproal Anomaly Exception. Cannot go back in time!"); //because this was actualy happening somehow.
                _systemLocalDateTime = value;
                // Fire on the processing thread (no UI marshaling — the old SyncContext.Post path was
                // unreliable). Subscribers must be thread-safe; the API server bridges this to push the
                // focused system's sub-step clock, which is what keeps client rendering smooth during a
                // long pulse. Cheap no-op when nothing is subscribed.
                InvokeDateChange(value);
            }
        }

        /// <summary>
        /// Clock for "schedule this after the current sub-step". During ProcessToNextInterupt
        /// StarSysDateTime still lags <see cref="_subStepDateTime"/> (hotloops need the delta).
        /// AddEntityInterupt at that lagged now, or at the current sub-step after Split(),
        /// re-queues the same instant and 0-spans the outer ProcessSystem loop.
        /// </summary>
        internal DateTime NextSafeInterruptTime
        {
            get
            {
                if (IsProcessing && _subStepDateTime > _systemLocalDateTime)
                    return _subStepDateTime;
                return _systemLocalDateTime;
            }
        }

        /// <summary>
        /// True while the hotloop processors of a sub-step run. Some of them have not yet moved their entities to the
        /// sub-step (the orbit and movement passes run after the weapons and guidance passes), so a PositionDB read now
        /// can be a pass old. The instance processors that follow see every position at the sub-step.
        /// </summary>
        internal bool HotloopsRunning => IsProcessing && !_instanceProcessorsRunning;

        /// <summary>
        /// constructor for json
        /// </summary>
        [JsonConstructor]
        internal ManagerSubPulse()
        {
            InstanceProcessorsQueue = _instanceProcessorsQueue;
        }

        internal void Initialize(EntityManager entityManager, ProcessorManager processorManager)
        {
            // Run the history once so it has some data to return to the UI
            Performance.BeginInterval();
            Performance.EndInterval();
            _game = entityManager.Game;
            _systemLocalDateTime = entityManager.Game.TimePulse.GameGlobalDateTime;
            _processToDateTime = _systemLocalDateTime;
            _subStepDateTime = _systemLocalDateTime;
            _entityManager = entityManager;
            _processManager = processorManager;
            InitHotloopProcessors();
        }

        internal void PostLoadInit(EntityManager entityManager) //this one is used after loading a game.
        {
            _entityManager = entityManager;
            _processManager = entityManager.Game.ProcessorManager;
            _game = entityManager.Game;
            // Only _systemLocalDateTime is saved. These two are the "now" that AddSystemInterupt
            // schedules from. Left at default(DateTime), the first datablob added after a load
            // (for example a spawned faction on the global manager) computed a slot in year 0001
            // and threw "Trying to add an interrupt in the past".
            _processToDateTime = _systemLocalDateTime;
            _subStepDateTime = _systemLocalDateTime;
        }

        private void InitHotloopProcessors()
        {
            foreach (var item in _processManager.HotloopProcessors)
            {
                //the date time here is going to be inconsistant when a game is saved then loaded, vs running without a save/load. needs fixing.
                //also we may want to run many of these before the first turn, and still have this offset.
                AddSystemInterupt(StarSysDateTime + item.Value.FirstRunOffset, item.Key);
            }
        }

        /// <summary>
        /// adds a system(non pausing) interupt, causing this system to process an entity with a given processor on a specific datetime
        /// </summary>
        /// <param name="nextDateTime"></param>
        /// <param name="action"></param>
        /// <param name="entity"></param>
        internal void AddEntityInterupt(DateTime nextDateTime, string actionProcessor, Entity entity)
        {
            if(nextDateTime < StarSysDateTime)
                throw new Exception("Trying to add an interrupt in the past");
            // After Split() of this sub-step, a same-instant re-queue 0-spans
            // the outer ProcessSystem loop. Callers that mean "now" should
            // ProcessEntity. Hotloops run before Split and may still pin now.
            if (_instanceProcessorsRunning && nextDateTime <= _subStepDateTime)
                return;

            if (nextDateTime < _subStepDateTime)
                _subStepDateTime = nextDateTime;

            lock (_lock)
            {
                _instanceProcessorsQueue.Add(nextDateTime, (actionProcessor, entity));
            }
        }

        /// <summary>True when <paramref name="actionProcessor"/> is already queued for <paramref name="entity"/>.</summary>
        internal bool HasEntityInterupt(string actionProcessor, Entity entity)
        {
            lock (_lock)
            {
                foreach (var qi in _instanceProcessorsQueue)
                {
                    if (qi.Item.Item1 == actionProcessor && qi.Item.Item2 == entity)
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Queues <paramref name="actionProcessor"/> for <paramref name="entity"/> at the first time it can still run,
        /// unless one is already queued for it. While the instance processors run, the current sub-step is already
        /// split off (<see cref="AddEntityInterupt"/> would drop it), so it goes one second later.
        /// </summary>
        internal void AddEntityInteruptOnce(string actionProcessor, Entity entity)
        {
            if (HasEntityInterupt(actionProcessor, entity))
                return;
            var at = NextSafeInterruptTime;
            if (_instanceProcessorsRunning)
                at = at.AddSeconds(1);
            AddEntityInterupt(at, actionProcessor, entity);
        }

        /// <summary>
        /// this type of interupt will attempt to run the action processor on all entities within the system
        /// </summary>
        /// <param name="nextDateTime"></param>
        /// <param name="action"></param>
        internal void AddSystemInterupt(DateTime nextDateTime, Type dbType)
        {
            if(!dbType.IsSubclassOf(typeof(BaseDataBlob)))
            {
                throw new Exception("Trying to add non datablob type");
            }
            if(!HotLoopProcessorsNextRun.ContainsKey((dbType)))
            {
                HotLoopProcessorsNextRun.Add((dbType), nextDateTime);
            }
            else
            {
                // We only want to set the next run time if it is currently null
                // if it isn't null then it will already be queued to run!
                if(HotLoopProcessorsNextRun[(dbType)] == null)
                    HotLoopProcessorsNextRun[(dbType)] = nextDateTime;
            }
        }

        /// <summary>
        /// Gets the run frequency for a hotloop processor by its datablob type.
        /// </summary>
        /// <param name="dbType">The datablob type associated with the processor</param>
        /// <returns>The run frequency TimeSpan, or null if the processor is not found</returns>
        public TimeSpan? GetProcessorRunFrequency(Type dbType)
        {
            if (_processManager != null && _processManager.HotloopProcessors.TryGetValue(dbType, out var processor))
                return processor.RunFrequency;
            return null;
        }


        internal void AddSystemInterupt(BaseDataBlob db)
        {
            //we need to use _processToDateTime in this function instead of StarSysDateTime (or _systemLocalDateTime)
            //due to this method being called while/by a child of the "ProcessToNextInterupt()" function is running.
            //ie if a datablob gets added to the manager, this gets called. a datablob can get added at any time.
            //we want to add processors to the correct timeslots (processor offset and frequency)
            //using StarSysDateTime we were adding a processor in a timeslot that would end up after the current datetime,
            //but before the NextInterupt dateTime, which would cause a Temporal Anomaly Exception.

            if (!_game.ProcessorManager.HotloopProcessors.ContainsKey(db.GetType()))
                return;
            var proc = _game.ProcessorManager.HotloopProcessors[db.GetType()];

            DateTime startDate = _game.Settings.StartDateTime;
            var elapsed = _processToDateTime - startDate;
            elapsed -= proc.FirstRunOffset;

            var nextInSec = proc.RunFrequency.TotalSeconds - elapsed.TotalSeconds % proc.RunFrequency.TotalSeconds;
            var next = TimeSpan.FromSeconds(nextInSec);
            DateTime nextDT = _processToDateTime + next;

            if(nextDT < StarSysDateTime) throw new Exception("Trying to add an interrupt in the past");

            Type dbType = db.GetType();
            AddSystemInterupt(nextDT, dbType);

        }

        /// <summary>
        /// Drop queued <see cref="AgentProcessor"/> rows for one entity.
        /// Warp arrivals and action-queue interrupts on that entity stay.
        /// High index first: <see cref="TimeQueue{T}.RemoveAt"/> shifts the tail.
        /// </summary>
        internal void RemoveAgentInterrupts(Entity entity)
        {
            lock (_lock)
            {
                var queued = _instanceProcessorsQueue.ToList();
                for (int i = queued.Count - 1; i >= 0; i--)
                {
                    var item = queued[i].Item;
                    if (item.Item1 == nameof(AgentProcessor) && item.Item2 == entity)
                        _instanceProcessorsQueue.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// removes all references of an entity from the dictionary
        /// </summary>
        /// <param name="entity"></param>
        internal void RemoveEntity(Entity entity)
        {
            //possibly need to implement a reverse dictionary so entities can be looked up backwards, rather than itterating through?

            List<int> removekeys = new();
            var idx = 0;

            lock (_lock)
            {
                foreach (var qi in _instanceProcessorsQueue)
                {
                    if (qi.Item.Item2 == entity)
                        removekeys.Add(idx);
                    idx += 1;
                }

                // Highest index first: removing a lower one first would shift the rest (and hit the wrong items, or
                // run past the end when the entity had two or more queued processors).
                for (int k = removekeys.Count - 1; k >= 0; k--)
                    _instanceProcessorsQueue.RemoveAt(removekeys[k]);
            }
        }

        internal void FastForwardTo(DateTime targetDateTime)
        {
            _systemLocalDateTime = targetDateTime;
            _processToDateTime = targetDateTime;
            _subStepDateTime = targetDateTime;

            var types = HotLoopProcessorsNextRun.Keys.ToList();
            foreach (var type in types)
            {
                if (HotLoopProcessorsNextRun[type] == null)
                    continue;
                var proc = _processManager.HotloopProcessors[type];
                HotLoopProcessorsNextRun[type] = targetDateTime + proc.FirstRunOffset;
            }

            lock (_lock)
            {
                _instanceProcessorsQueue = new TimeQueue<(string, Entity)>();
            }
        }

        internal void ProcessSystem(DateTime targetDateTime)
        {
            if(targetDateTime < StarSysDateTime)
                throw new Exception("Temproal Anomaly Exception. Cannot go back in time!"); //because this was actualy happening somehow.
            //the system may need to run several times for a target datetime
            //keep processing the system till we've reached the wanted datetime
            Performance.BeginInterval();
            IsProcessing = true;
            // While this system runs, game.RNG, portrait seeds and new ids come from this system (see EntityManager.Current).
            using var scope = _entityManager.EnterProcessing();

            // TODO: fix this. it doesn't let time progress in SM mode
            // if (!SpinWait.SpinUntil(_entityManager.HaveAllListnersProcessed, TimeSpan.FromMilliseconds(500)))
            //     throw new Exception("timeout on listnerProcessing.");

            _entityManager.RemoveTaggedEntitys();
            while (StarSysDateTime < targetDateTime)
            {
                Performance.BeingSubInterval();
                //calculate max time the system can run/time to next interupt
                //this should handle predicted events, ie econ, production, shipjumps, sensors etc.
                TimeSpan timeDeltaMax = targetDateTime - StarSysDateTime;

                //this bit is a bit messy, we're storing this as a class variable
                //the reason we're storing it, is because one of the functions (AddSystemInterupt)
                    //is called from elsewhere, possibly during the processing loop.
                    //we may need to make this more flexable and shorten the processing loop if this happens?
                    //that might cause issues elsewhere.
                _processToDateTime = GetNextInterupt(timeDeltaMax);
                _subStepDateTime = _processToDateTime;
                ProcessToNextInterupt();

                // One pass may run an interrupt that was already due. If the earliest
                // interrupt is still this instant, another pass would be a zero span.
                if (StarSysDateTime < targetDateTime)
                    ThrowIfClockDidNotAdvance();

                Performance.EndSubInterval();
            }

            CurrentProcess = "Waiting";
            Performance.EndInterval();

            IsProcessing = false;
        }

        private DateTime GetNextInterupt(TimeSpan maxSpan)
        {
            DateTime nextInteruptDateTime = StarSysDateTime + maxSpan;

            if(HotLoopProcessorsNextRun.Count > 0 && nextInteruptDateTime >= HotLoopProcessorsNextRun.Values.Min())
            {
                nextInteruptDateTime = HotLoopProcessorsNextRun.Values.Min() ?? nextInteruptDateTime;
            }

            lock (_lock)
            {
                if (_instanceProcessorsQueue.Any() && nextInteruptDateTime >= _instanceProcessorsQueue.First().Time)
                    nextInteruptDateTime = _instanceProcessorsQueue.First().Time;
            }

            if (nextInteruptDateTime < StarSysDateTime)
                throw new Exception("Temproal Anomaly Exception. Cannot go back in time!"); //because this was actualy happening somehow.
            return nextInteruptDateTime;
        }

        /// <summary>
        /// process to next subpulse
        /// </summary>
        /// <param name="currentDateTime"></param>
        /// <param name="maxSpan">maximum time delta</param>
        /// <returns>datetime processed to</returns>
        private void ProcessToNextInterupt()
        {
            Debug.Assert(_game.ProcessorManager == _processManager, "ProcessorManager mismatch");

            bool consumedZeroSpan = false;
            while (StarSysDateTime <= _processToDateTime)
            {
                bool zeroSpan = _subStepDateTime <= _systemLocalDateTime;
                if (zeroSpan)
                {
                    // A second pass still sitting on this instant is reported by the
                    // caller. Running it again would not move the clock.
                    if (consumedZeroSpan)
                        break;
                    consumedZeroSpan = true;
                }
                else
                    consumedZeroSpan = false;

                TimeSpan span = (_subStepDateTime - _systemLocalDateTime);
                int deltaSeconds = (int)span.TotalSeconds;

                foreach (var (type, runAt) in HotLoopProcessorsNextRun)
                {
                    if (runAt == null || runAt > _subStepDateTime)
                        continue;

                    Trace.WriteLine($"[{StarSysDateTime:u}|{_subStepDateTime:u}] running hotloop processor: {type.Name} with entity manager: {_entityManager.ManagerID}");

                    Performance.Start(_entityManager.ManagerID + "-" + type.Name);
                    CurrentProcess = type.ToString();

                    var proc = _processManager.HotloopProcessors[type];
                    int count = proc.ProcessManager(_entityManager, deltaSeconds);
                    Performance.Stop(_entityManager.ManagerID + "-" + type.Name);

                    if (count == 0)
                    {
                        HotLoopProcessorsNextRun[type] = null;
                    }
                    else
                    {
                        var baseFrequency = proc.RunFrequency;
                        // Combat passes keep their one-second cadence in a Background system (see IFullRateHotloopProcessor).
                        double multiplier = proc is IFullRateHotloopProcessor ? 1.0 : FrequencyMultiplier;
                        var scaledFrequency = TimeSpan.FromTicks((long)(baseFrequency.Ticks * multiplier));
                        HotLoopProcessorsNextRun[type] = _subStepDateTime + scaledFrequency;
                    }
                }

                TimeQueueItem<(string, Entity)>[] split;
                lock (_lock)
                {
                    split = _instanceProcessorsQueue.Split(_subStepDateTime);
                }

                _instanceProcessorsRunning = true;
                try
                {
                    foreach (var qi in split)
                    {
                        var itm = qi.Item;
                        var s = itm.Item1;
                        var e = itm.Item2;

                        CurrentProcess = s;
                        var processor = _processManager.GetInstanceProcessor(s);
                        var pn = processor.GetType().Name;

                    Trace.WriteLine($"[{StarSysDateTime:u}|{_subStepDateTime:u}] running instance processor: {pn} with entity: {e.DebuggerDisplay}");

                        Performance.Start(pn);
                        processor.ProcessEntity(e, qi.Time);
                        Performance.Stop(pn);
                    }
                }
                finally
                {
                    _instanceProcessorsRunning = false;
                }

                StarSysDateTime = _subStepDateTime; //update the localDateTime and invoke the SystemDateChangedEvent

                // Need to run this on each sub-step otherwise processors will continue to be called on subsequent sub-steps when they shouldn't
                _entityManager.RemoveTaggedEntitys();

                //this lets us run through at least once.
                if(StarSysDateTime >= _processToDateTime)
                    break;

                DateTime nextStep = GetNextInterupt(_processToDateTime - StarSysDateTime);
                _subStepDateTime = nextStep;
            }
        }

        /// <summary>
        /// The queue head is still at or before <see cref="StarSysDateTime"/>.
        /// Name that processor and entity so the fault report can stop the clock.
        /// </summary>
        void ThrowIfClockDidNotAdvance()
        {
            DateTime earliest = GetNextInterupt(TimeSpan.FromDays(1));
            if (earliest > StarSysDateTime)
                return;

            string which = "unknown interrupt";
            lock (_lock)
            {
                if (_instanceProcessorsQueue.Any() && _instanceProcessorsQueue.First().Time <= StarSysDateTime)
                {
                    var head = _instanceProcessorsQueue.First();
                    CurrentProcess = head.Item.Item1;
                    which = head.Item.Item1 + " on " + head.Item.Item2.DebuggerDisplay;
                }
            }

            if (which == "unknown interrupt")
            {
                foreach (var (type, runAt) in HotLoopProcessorsNextRun)
                {
                    if (runAt != null && runAt <= StarSysDateTime)
                    {
                        CurrentProcess = type.Name;
                        which = type.Name;
                        break;
                    }
                }
            }

            throw new InvalidOperationException(
                "Interrupt still due at " + StarSysDateTime.ToString("u") + ": " + which);
        }
    }
}
