using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Pulsar4X.DataStructures;
using Pulsar4X.Events;
using System.Threading;

namespace Pulsar4X.Engine
{
    public delegate void DateChangedEventHandler(DateTime newDate);

    //[JsonConverter(typeof(MasterTimePulseConverter))]
    public class MasterTimePulse : IEquatable<MasterTimePulse>
    {
        [JsonProperty]
        internal SortedDictionary<DateTime, Dictionary<PulseActionEnum, List<SystemEntityJumpPair>>> EntityDictionary = new SortedDictionary<DateTime, Dictionary<PulseActionEnum, List<SystemEntityJumpPair>>>();

        [JsonIgnore]
        private Stopwatch _stopwatch = new Stopwatch();

        [JsonIgnore]
        Stopwatch _subpulseStopwatch = new Stopwatch();

        /// <summary>
        /// A timer that generates a tick for the continious time simulation.
        /// 
        /// It is used to introduce a realtime delay between individual ticks.
        /// </summary>
        /// <remarks>
        /// If set to <see langword="null"/> the time simulation will proceed as fast as possible, with no delay between ticks.
        /// </remarks>
        private PeriodicTimer? _tickSource = null;

        /// <summary>
        /// Stores the task that is running the active time simulation.
        /// 
        /// If <see langword="null"/>, no time simulation is active. 
        /// </summary>
        private Task? _timeSimulationTask = null;
        private CancellationTokenSource? _timeSimulationCts = null;

        /// <summary>
        /// Returns true if the time loop is currently running (not paused)
        /// </summary>
        [JsonIgnore]
        public bool IsRunning => _timeSimulationTask is not null && !_timeSimulationTask.IsCompleted;

        /// <summary>
        /// Returns <see langword="true"/> if the time loop is running and has a pending stop request.
        /// </summary>
        [JsonIgnore]
        public bool IsStopping => IsRunning && (_timeSimulationCts?.IsCancellationRequested ?? false);

        /// <summary>
        /// Fired when the simulation loop ends — pause/cancel, single-step completion, or natural end.
        /// Lets push-based clients learn the clock has stopped (<see cref="IsRunning"/> is now false)
        /// without polling; without it a paused client never sees the run-state clear.
        /// </summary>
        public event Action? SimulationStopped;

        /// <summary>Set when a processor throws and the clock stops. Cleared when a new run starts.
        /// The UI reads this; it is not a save.</summary>
        [JsonIgnore]
        public SimulationFault? LastFault { get; private set; }

        // The task's exception used to be read and dropped here, so a processor fault looked like a
        // pause. A fault caught inside the step is already on LastFault. One that escapes the task
        // is recorded from here, then listeners run.
        private void NotifyWhenStopped(Task simulationTask)
            => simulationTask.ContinueWith(t =>
            {
                if (t.IsFaulted && t.Exception != null)
                {
                    var real = t.Exception.Flatten().InnerExceptions
                        .FirstOrDefault(e => e is not OperationCanceledException);
                    if (real != null && LastFault == null)
                        NoteFault(real, system: null);
                }

                SimulationStopped?.Invoke();
            }, TaskScheduler.Default);

        [JsonIgnore]
        private TimeSpan _tickInterval = TimeSpan.FromMilliseconds(100);

        [JsonProperty]
        public TimeSpan TickFrequency
        {
            get { return _tickInterval; }
            set
            {
                // Prevent values outside PeriodicTimer's supported range.
                TimeSpan minTickInterval = TimeSpan.FromMilliseconds(1);
                TimeSpan maxTickInterval = TimeSpan.FromMilliseconds(uint.MaxValue - 1d);

                if (value < minTickInterval)
                    _tickInterval = minTickInterval;
                else if (value > maxTickInterval)
                    _tickInterval = maxTickInterval;
                else
                    _tickInterval = value;

                if (_tickSource is not null)
                    _tickSource.Period = _tickInterval;
            }
        }

        [JsonProperty]
        public TimeSpan Ticklength { get; set; } = TimeSpan.FromSeconds(3600);

        /// <summary>
        /// Fraction of the normal game-time-per-tick the running clock uses (1 = normal). A multiplayer slowdown sets it
        /// below 1 instead of stopping the clock. Not saved, so a loaded game always starts at full speed, and
        /// <see cref="Ticklength"/> (the player's setting) is never altered.
        /// </summary>
        [JsonIgnore]
        public double SpeedScale { get; set; } = 1.0;

        private TimeSpan EffectiveTicklength
            => SpeedScale >= 1.0 ? Ticklength : TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond, (long)(Ticklength.Ticks * SpeedScale)));

        /// <summary>
        /// Set by the multiplayer server. Asked after a halt is recorded; returning true means the server handled it
        /// (by slowing the clock) and it must not be stopped.
        /// </summary>
        [JsonIgnore]
        internal Func<int, Event, bool>? HaltHandler { get; set; }

        /// <summary>When set, the running clock stops by itself on reaching this game date (a scheduled chunk's end).
        /// Not saved.</summary>
        [JsonIgnore]
        public DateTime? RunUntil { get; set; }

        /// <summary>
        /// The persistent clock: game seconds per real second, or 0 for the ordinary clock, which advances one
        /// <see cref="Ticklength"/> per tick however long that took. Set by the server from the time policy. Not saved.
        /// </summary>
        [JsonIgnore]
        public double RealtimeRate
        {
            get => _realtimeRate;
            internal set { _realtimeMark = RealtimeSource.GetTimestamp(); _realtimeRate = value; }
        }
        private double _realtimeRate;
        private long _realtimeMark;   // the real time up to which game time has been given

        [JsonIgnore]
        internal TimeProvider RealtimeSource { get; set; } = TimeProvider.System;

        /// <summary>The persistent clock steps at most this often: every step refreshes every connected client.</summary>
        internal static readonly TimeSpan RealtimeStep = TimeSpan.FromSeconds(1);

        /// <summary>After a longer hold-up (a slow step, the machine asleep) only this much is made up in one step.</summary>
        internal static readonly TimeSpan MaxRealtimeStep = TimeSpan.FromSeconds(10);

        // Whole game seconds only; what is left over stays owed, so the rate is kept over time.
        private DateTime NextRealtimeTarget()
        {
            long now = RealtimeSource.GetTimestamp();
            var owed = RealtimeSource.GetElapsedTime(_realtimeMark, now);
            if (owed < RealtimeStep) return GameGlobalDateTime;
            if (owed > MaxRealtimeStep)
            {
                _realtimeMark = now;
                return GameGlobalDateTime.AddSeconds(Math.Floor(MaxRealtimeStep.TotalSeconds * _realtimeRate));
            }
            double gameSeconds = Math.Floor(owed.TotalSeconds * _realtimeRate);
            _realtimeMark += (long)(gameSeconds / _realtimeRate * RealtimeSource.TimestampFrequency);
            return GameGlobalDateTime.AddSeconds(gameSeconds);
        }

        // Held for each step, and by whatever else must not meet one half done.
        private readonly object _stepGate = new();

        /// <summary>Runs <paramref name="work"/> on this thread while no step is in progress, whether the clock runs or not.</summary>
        internal void BetweenSteps(Action work)
        {
            lock (_stepGate) work();
        }

        private DateTime NextTarget()
        {
            if (_realtimeRate > 0) return NextRealtimeTarget();
            var next = GameGlobalDateTime + EffectiveTicklength;
            return RunUntil is { } until && next > until ? until : next;
        }

        private bool ReachedRunUntil => RunUntil is { } until && GameGlobalDateTime >= until;

        /// <summary>Forgets the recorded halt reasons without touching the clock (the end of a slowdown).</summary>
        internal void ForgetHaltReasons() => ClearPauseReasons();

        [JsonIgnore]
        private Game _game;

        /// <summary>
        /// length of time it took to process the last DoProcess
        /// </summary>
        [JsonProperty]
        public TimeSpan LastProcessingTime { get; internal set; } = TimeSpan.Zero;

        [JsonProperty]
        public TimeSpan LastSubtickTime { get; internal set; } = TimeSpan.Zero;
        /// <summary>
        /// This invokes the DateChangedEvent.
        /// </summary>
        /// <param name="state"></param>
        private void InvokeDateChange(object state)
        {
            Event e = Event.Create(EventType.GlobalDateChange, GameGlobalDateTime, "Game Global Date Change");
            // Null while the save is read (the setter runs before Initialize); nobody listens yet then.
            _game?.Events.Publish(e);

            GameGlobalDateChangedEvent?.Invoke(GameGlobalDateTime);
        }

        [JsonIgnore]
        private DateTime _gameGlobalDateTime;

        [JsonProperty]
        public DateTime GameGlobalDateTime
        {
            get { return _gameGlobalDateTime; }
            internal set
            {
                _gameGlobalDateTime = value;
                // FIXME: needs to get rid of StaticRefLib references
                // if (StaticRefLib.SyncContext != null)
                //     StaticRefLib.SyncContext.Post(InvokeDateChange, value); //marshal to the main (UI) thread, so the event is invoked on that thread.
                // else
                InvokeDateChange(value);//if context is null, we're probibly running tests or headless. in this case we're not going to marshal this.
            }
        }
        /// <summary>
        /// Fired when the game date is incremented.
        /// All systems are in sync at this event.
        /// </summary>
        public event DateChangedEventHandler GameGlobalDateChangedEvent;

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="game"></param>
        internal MasterTimePulse(Game game)
        {
            _game = game;
            _gameGlobalDateTime = game.Settings.StartDateTime;
        }

        public MasterTimePulse() { }

        public void Initialize(Game game)
        {
            _game = game;
            _tickSource = new PeriodicTimer(_tickInterval);
        }

        #region Public Time Methods. UI interacts with time here

        /// <summary>
        /// While set, nothing starts or steps the clock (<see cref="StartTime"/> and <see cref="TimeStep(DateTime)"/> do nothing):
        /// the hosted server holds it while the console is in a paused SM session. Not saved.
        /// </summary>
        [JsonIgnore]
        public string? HoldReason { get; internal set; }

        /// <summary>
        /// Pauses the timeloop
        /// </summary>
        public void PauseTime()
        {
            // Requests a simulation halt if it is running.
            _timeSimulationCts?.Cancel();
        }

        /// <summary>
        /// Why the clock stopped, per faction. Set by an event or one-shot order pause, cleared when
        /// time resumes. A plain player pause leaves it empty. Not saved.
        /// </summary>
        [JsonIgnore]
        private readonly Dictionary<int, PauseReason> _pauseReasons = new();

        /// <summary>
        /// Pauses the timeloop and records <paramref name="reason"/> for <paramref name="factionId"/>.
        /// The first reason since the clock last resumed is kept; later ones only add to its count.
        /// The same event passed twice (standing OrdersHalt plus the one-shot) counts once, and a
        /// one-shot for the same entity at the same instant (a warp's order after its WarpExited)
        /// names the order on the first reason instead of counting as another.
        /// Returns false, and does not pause, for a faction that may not stop the clock
        /// (see <see cref="Game.FactionCanHaltClock"/>).
        /// </summary>
        public bool PauseTime(int factionId, Event reason, string? orderName = null)
        {
            if (_game != null && !_game.FactionCanHaltClock(factionId))
                return false;
            // The time policy decides whether this faction's halt counts (host-only, majority of human factions).
            if (_game != null && !_game.PolicyAllowsHalt(factionId, reason.EventType))
                return false;

            lock (_pauseReasons)
            {
                if (!_pauseReasons.TryGetValue(factionId, out var first))
                    _pauseReasons[factionId] = new PauseReason(reason, orderName);
                else if (ReferenceEquals(first.Event, reason))
                    first.OrderName ??= orderName;
                else if (orderName != null && first.OrderName == null
                         && first.Event.EntityId != null && first.Event.EntityId == reason.EntityId
                         && first.Event.StarDate == reason.StarDate)
                    first.OrderName = orderName;
                else
                    first.OthersCount++;
            }
            if (HaltHandler?.Invoke(factionId, reason) == true)
                return true;
            PauseTime();
            return true;
        }

        /// <summary>Factions that have a recorded event pause since the clock last resumed.</summary>
        public IReadOnlyList<int> PausedFactionIds()
        {
            lock (_pauseReasons)
                return _pauseReasons.Keys.OrderBy(k => k).ToList();
        }

        public PauseReason? GetPauseReason(int factionId)
        {
            lock (_pauseReasons)
                return _pauseReasons.TryGetValue(factionId, out var reason) ? reason : null;
        }

        private void ClearPauseReasons()
        {
            lock (_pauseReasons)
                _pauseReasons.Clear();
        }

        /// <summary>
        /// Blocks until the current step's task has finished. A faulted step still counts as finished.
        /// </summary>
        /// <summary>Like <see cref="WaitUntilStopped()"/>, but gives up after <paramref name="timeout"/>. True when the step finished.</summary>
        public bool WaitUntilStopped(TimeSpan timeout)
        {
            var task = _timeSimulationTask;
            if (task == null) return true;
            try { return task.Wait(timeout); }
            catch (AggregateException) { return true; }
        }

        public void WaitUntilStopped()
        {
            try
            {
                _timeSimulationTask?.Wait();
            }
            catch (AggregateException)
            {
                // The step ended in a fault. The caller still writes the save.
            }
        }
        /// <summary>
        /// Starts the timeloop
        /// </summary>
        public void StartTime()
        {
            // Check if we already have an active time simulation task
            if (IsRunning || HoldReason != null)
                return;

            // Start the continious time simulation task.
            _timeSimulationCts?.Dispose();
            _timeSimulationCts = new CancellationTokenSource();
            LastFault = null;
            ClearPauseReasons();
            _realtimeMark = RealtimeSource.GetTimestamp();   // the time the clock stood still is not made up
            _timeSimulationTask = Task.Run(() => SimulateTimeAsync(_timeSimulationCts.Token), _timeSimulationCts.Token);
            NotifyWhenStopped(_timeSimulationTask);
        }


        /// <summary>
        /// Takes a single step in time
        /// </summary>
        public void TimeStep()
        {
            TimeStep(GameGlobalDateTime + Ticklength);
        }

        /// <summary>
        /// Takes a single step in time
        /// </summary>
        public void TimeStep(DateTime toDate)
        {
            if (IsRunning || HoldReason != null)
                return;

            _timeSimulationCts?.Dispose();
            _timeSimulationCts = new CancellationTokenSource();
            LastFault = null;
            ClearPauseReasons();
            _timeSimulationTask = Task.Run(() => SimulateTimeUntil(toDate, _timeSimulationCts.Token), _timeSimulationCts.Token);
            NotifyWhenStopped(_timeSimulationTask);

            if (_game.Settings.EnforceSingleThread)
                _timeSimulationTask.Wait();
        }

        #endregion


        /// <summary>
        /// Adds an interupt where systems are interacting (ie an entity jumping between systems)
        /// this forces all systems to synch at this datetime.
        /// </summary>
        /// <param name="datetime"></param>
        /// <param name="action"></param>
        /// <param name="jumpPair"></param>
        internal void AddSystemInteractionInterupt(DateTime datetime, PulseActionEnum action, SystemEntityJumpPair jumpPair)
        {
            if (!EntityDictionary.ContainsKey(datetime))
                EntityDictionary.Add(datetime, new Dictionary<PulseActionEnum, List<SystemEntityJumpPair>>());
            if (!EntityDictionary[datetime].ContainsKey(action))
                EntityDictionary[datetime].Add(action, new List<SystemEntityJumpPair>());
            EntityDictionary[datetime][action].Add(jumpPair);
        }

        /// <summary>
        /// A single, clearable, earliest-wins cap on this pulse. Not stored in
        /// <see cref="EntityDictionary"/>: those jump keys are not always removed
        /// and a leftover one can pin the clock. Times at or behind
        /// <see cref="GameGlobalDateTime"/> are ignored so a just-consumed cap
        /// cannot zero-length-loop after unpause.
        /// </summary>
        [JsonIgnore]
        DateTime? _haltingInterrupt;

        internal void AddHaltingInterupt(DateTime datetime)
        {
            if (datetime <= GameGlobalDateTime)
                return;
            if (_haltingInterrupt is DateTime existing && existing <= datetime)
                return;
            _haltingInterrupt = datetime;
        }

        internal void ClearHaltingInterupt()
        {
            _haltingInterrupt = null;
        }

        /// <summary>The armed cap, if any. For tests and diagnostics.</summary>
        internal DateTime? HaltingInterrupt => _haltingInterrupt;

        /// <summary>
        /// Performs a continious time simulation, where ticks are generated by the _tickSource timer.
        /// 
        /// </summary>
        /// <param name="ct">Cancellation token to stop the simulation.</param>
        /// <returns></returns>
        /// <remarks>
        /// It is recommended to always call this method via <see cref="Task.Run"/> call, due to it being CPU bound.
        /// </remarks>
        private async Task SimulateTimeAsync(CancellationToken ct = default)
        {
            if (_tickSource is null)
            {
                if (!ct.CanBeCanceled)
                {
                    throw new InvalidOperationException("Simulation without a tick source requires a cancellation token.");
                }

                // Run the simulation as fast as possible, with no delay between ticks.
                while (!ct.IsCancellationRequested)
                {
                    SimulateTimeUntil(NextTarget(), ct);
                    if (ReachedRunUntil) break;
                }
            }
            else
            {
                // If a tick source is set, use it to generate ticks.
                // The call to WaitForNextTickAsync will return `true` if the timer fired, or 'false' if the timer was disposed.
                while (await _tickSource.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    SimulateTimeUntil(NextTarget(), ct);
                    if (ReachedRunUntil) break;
                }
            }
        }

        /// <summary>
        /// Runs the simulation until the specified target date time is reached.
        /// </summary>
        /// <param name="targetDateTime"></param>
        /// <param name="ct">Cancellation token to signal asynchronous stop request.</param>
        private void SimulateTimeUntil(DateTime targetDateTime, CancellationToken ct = default)
        {
            _stopwatch.Start(); //start the processor loop stopwatch (performance counter)

            // If a cancellation is signalled, stop the time advance the next time an interrupt happens.
            while (GameGlobalDateTime < targetDateTime && !ct.IsCancellationRequested)
            {
                _subpulseStopwatch.Start();
                var stepStart = GameGlobalDateTime;
                lock (_stepGate)
                {
                    if (!AdvanceOneStep(targetDateTime))
                        break;
                    _game?.Autosaver.OnStepCompleted(stepStart);   // between steps: the rotating autosave (cheap unless one is due)
                }

                LastSubtickTime = _subpulseStopwatch.Elapsed;
                _subpulseStopwatch.Reset();
            }

            LastProcessingTime = _stopwatch.Elapsed; //how long the processing took
            _stopwatch.Reset();
        }

        // One interrupt plus every active system. A throw stops the run here, on the simulation
        // thread, with the processor still named on the system that was in the call.
        private bool AdvanceOneStep(DateTime targetDateTime)
        {
            StarSystem? current = null;
            // The step runs on a pool thread: the static id and event paths on this thread work for this game.
            using var gameScope = _game.EnterScope();
            try
            {
                // From here to ApplyPending, a transfer between systems from any thread is queued.
                _game.Transfers.BeginStep();
                _game.RefreshHaltingInterupts();
                DateTime nextInterupt = ProcessNextInterupt(targetDateTime);
                // Lazy galaxy: systems asked for during the last step (a jump into a stub, a survey of one) are built
                // here, on this thread, in graph-id order, before any system runs or takes ids.
                _game.Galaxy?.RunPendingBuilds();
                var activeSystems = _game.Systems.Where(s => s.ActivityState != SystemActivityState.Stasis).ToList();
                // Id blocks are topped up here, on this thread and in system order, in both modes, so a threaded run
                // hands out the same ids as a single-threaded one.
                foreach (var starSys in activeSystems)
                    starSys.TopUpIdBlocks();

                if (_game.Settings.EnableMultiThreading)
                {
                    Parallel.ForEach(activeSystems, starSys => starSys.ManagerSubpulses.ProcessSystem(nextInterupt));
                }
                else
                {
                    foreach (StarSystem starSys in activeSystems)
                    {
                        current = starSys;
                        starSys.ManagerSubpulses.ProcessSystem(nextInterupt);
                    }
                }

                // Transfers between systems asked for during the step (jumps, fleet moves) are applied here, on this
                // thread, in entity-id order, after every system has run and before the clock moves on.
                _game.Transfers.ApplyPending();

                EntityManager.ThrowIfDuplicateIds(_game);

                // Delayed 1s Hostile stance reactions (runs even if FactionAiEnabled is off).
                Pulsar4X.Factions.StanceReaction.Tick(_game, nextInterupt);

                // Hires from other factions' pools by factions that hire for themselves: on this thread, after every
                // system has run, in faction then colony id order, so they read and write other systems' pools safely.
                Pulsar4X.People.Recruitment.HireAbroad(_game);

                // Eliminate NPC factions that have lost all colonies (keeping them dormant while former colonies remain under occupation).
                Pulsar4X.Factions.FactionElimination.Sweep(_game, nextInterupt);

                // Ground-unit spice harvesting and sandworm checks once per game day.
                if (nextInterupt.Date > GameGlobalDateTime.Date)
                    Pulsar4X.GroundCombat.SpiceHarvesting.TickDay(_game, nextInterupt);

                // The faction brain: on this thread, after every system has run, in faction id order (deterministic in both modes).
                Pulsar4X.Factions.Ai.FactionAi.Tick(_game, nextInterupt);

                _game.CaptainReports.Post(_game);

                GameGlobalDateTime = nextInterupt;
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                NoteFault(ex, current);
                if (Debugger.IsAttached)
                    Debugger.Break();
                _subpulseStopwatch.Reset();
                return false;
            }
            finally
            {
                // A step that faulted (or was cancelled) still applies what it queued: an order that asked for a
                // transfer has already moved on (a jump marks itself running), and the queue is not saved.
                if (_game.Transfers.InStep)
                {
                    try
                    {
                        _game.Transfers.ApplyPending();
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (LastFault == null)
                            NoteFault(ex, system: null);
                    }
                }
            }
        }

        /// <summary>
        /// A message subscriber failed after its first await, off the simulation thread. Keeps the
        /// first fault of the run, the same as an escaped step does.
        /// </summary>
        internal void NoteBackgroundFault(Exception ex)
        {
            if (LastFault == null)
                NoteFault(ex, system: null);
        }

        private void NoteFault(Exception ex, StarSystem? system)
        {
            if (system == null)
            {
                system = _game.Systems.FirstOrDefault(s =>
                    s.ManagerSubpulses.CurrentProcess != "Waiting");
            }

            var sub = system?.ManagerSubpulses;
            string process = sub?.CurrentProcess ?? "Unknown";
            DateTime systemTime = sub?.StarSysDateTime ?? GameGlobalDateTime;
            string systemName = system?.NameDB.DefaultName ?? "";
            LastFault = new SimulationFault(
                ex.ToString(),
                process,
                system?.ID ?? "",
                systemName,
                systemTime,
                GameGlobalDateTime);
            Trace.WriteLine(LastFault.Report);
        }

        private DateTime ProcessNextInterupt(DateTime maxDateTime)
        {
            DateTime cap = maxDateTime;
            if (_haltingInterrupt is DateTime halt)
            {
                if (halt <= GameGlobalDateTime)
                    _haltingInterrupt = null;
                else if (halt < cap)
                    cap = halt;
            }

            DateTime stepEnd;
            if (EntityDictionary.Keys.Count == 0)
            {
                stepEnd = cap;
            }
            else
            {
                DateTime nextInteruptDateTime = EntityDictionary.Keys.Min();
                if (nextInteruptDateTime > cap)
                {
                    stepEnd = cap;
                }
                else
                {
                    foreach (var delegateListPair in EntityDictionary[nextInteruptDateTime])
                    {
                        foreach (var jumpPair in delegateListPair.Value) //foreach entity in the value list
                        {
                            //delegateListPair.Key.DynamicInvoke(_game, jumpPair);
                            PulseActionDictionary.DoAction(delegateListPair.Key, _game, jumpPair);
                        }
                    }

                    // SetJump writes the exit and the entry as two keys. Drop only the one
                    // that just ran so a later entry key stays, and the next step can move past.
                    EntityDictionary.Remove(nextInteruptDateTime);
                    stepEnd = nextInteruptDateTime;
                }
            }

            // Consumed: the step ends at the cap. A later halt is re-armed on the
            // next AdvanceOneStep by RefreshHaltingInterupts.
            if (_haltingInterrupt is DateTime consumed && stepEnd >= consumed)
                _haltingInterrupt = null;
            return stepEnd;
        }

        public bool Equals(MasterTimePulse? other)
        {
            if (other is null) return false;

            bool equality = false;
            if (GameGlobalDateTime.Equals(other.GameGlobalDateTime))
            {
                if (EntityDictionary.Count.Equals(other.EntityDictionary.Count))
                    equality = true;
            }
            return equality;
        }
    }

    /// <summary>A processor threw and the clock stopped. This is the text the player is shown.
    /// It is not a save.</summary>
    public sealed class SimulationFault
    {
        public string ExceptionText { get; }
        public string Process { get; }
        public string SystemId { get; }
        public string SystemName { get; }
        public DateTime SystemTime { get; }
        public DateTime GlobalTime { get; }
        public string Report { get; }

        public SimulationFault(string exceptionText, string process, string systemId, string systemName, DateTime systemTime, DateTime globalTime)
        {
            ExceptionText = exceptionText;
            Process = process;
            SystemId = systemId;
            SystemName = systemName;
            SystemTime = systemTime;
            GlobalTime = globalTime;
            string where = string.IsNullOrEmpty(systemName) ? systemId : systemName;
            if (string.IsNullOrEmpty(where))
                where = "unknown";
            Report = string.Join(Environment.NewLine,
                "The simulation stopped.",
                "Process: " + process,
                "System: " + where,
                "System time: " + systemTime.ToString("u"),
                "Global time: " + globalTime.ToString("u"),
                "",
                exceptionText);
        }
    }

    // public class MasterTimePulseConverter : JsonConverter
    // {
    //     public override bool CanConvert(Type objectType) => objectType == typeof(MasterTimePulse);

    //     public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
    //     {
    //         // Save JObject to set it later in the second step
    //         JToken jsonObject = JToken.Load(reader);
    //         var gameProperty = serializer.Context.Context as Game;

    //         // If the Game property is already set, deserialize properties and initialize
    //         if (gameProperty != null)
    //         {
    //             var timePulse = new MasterTimePulse(gameProperty) {
    //                 GameGlobalDateTime = jsonObject["GameGlobalDateTime"].ToObject<DateTime>(serializer),
    //                 TimeMultiplier = jsonObject["TimeMultiplier"].ToObject<float>(serializer),
    //                 TickFrequency = jsonObject["TickFrequency"].ToObject<TimeSpan>(serializer),
    //                 Ticklength = jsonObject["Ticklength"].ToObject<TimeSpan>(serializer),
    //                 LastProcessingTime = jsonObject["LastProcessingTime"].ToObject<TimeSpan>(serializer),
    //                 LastSubtickTime = jsonObject["LastSubtickTime"].ToObject<TimeSpan>(serializer),
    //                 EntityDictionary = jsonObject["EntityDictionary"].ToObject<SortedDictionary<DateTime, Dictionary<PulseActionEnum, List<SystemEntityJumpPair>>>>(serializer)
    //             };
    //             return timePulse;
    //         }

    //         // If Game is not set, return null for now
    //         return null;
    //     }

    //     public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
    //     {
    //         var pulse = (MasterTimePulse)value;

    //         var entityDictFieldInfo = typeof(MasterTimePulse).GetField("EntityDictionary", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
    //         var entityDictValue = entityDictFieldInfo?.GetValue(pulse);

    //         JObject obj = new JObject
    //         {
    //             { "GameGlobalDateTime", new JValue(pulse.GameGlobalDateTime) },
    //             { "TimeMultiplier", new JValue(pulse.TimeMultiplier) },
    //             { "TickFrequency", new JValue(pulse.TickFrequency) },
    //             { "Ticklength", new JValue(pulse.Ticklength) },
    //             { "LastProcessingTime", new JValue(pulse.LastProcessingTime) },
    //             { "LastSubtickTime", new JValue(pulse.LastSubtickTime) },
    //             { "EntityDictionary", new JObject(entityDictValue) }
    //         };
    //         obj.WriteTo(writer);
    //     }
    // }

}
