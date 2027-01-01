using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using Pulsar4X.Engine.Auth;
using Pulsar4X.Modding;
using Pulsar4X.DataStructures;
using Pulsar4X.Blueprints;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine.Orders;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Runtime.CompilerServices;
using GameEngine.Engine.Orders;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Energy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Sensors;
using Pulsar4X.Messaging;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Api;
[assembly: InternalsVisibleTo("Pulsar4X.Tests")]
[assembly: InternalsVisibleTo("Pulsar4X.Playthrough")]

namespace Pulsar4X.Engine
{
    public class Game
    {
        /// <summary>
        /// Entities like Suns, Planets, Asteroids etc are considered Neutral
        /// and should have their FactionOwnerID set equal to NeutralFactionID
        /// </summary>
        public static readonly int NeutralFactionId = -99;

        [JsonProperty]
        public string Name { get; set; }

        [JsonProperty]
        public string CreatedOnGitHash { get; set; }

        [JsonProperty]
        public string LastSaveGitHash { get; set; }

        [JsonProperty]
        public MasterTimePulse TimePulse { get; internal set; }

        [JsonProperty]
        public SafeDictionary<string, ThemeBlueprint> Themes { get; internal set; }

        [JsonProperty]
        public SafeDictionary<string, GasBlueprint> AtmosphericGases { get; internal set; }

        [JsonProperty]
        public SafeDictionary<string, TechCategoryBlueprint> TechCategories { get; internal set; }

        [JsonProperty]
        public SystemGenSettingsBlueprint SystemGenSettings { get; internal set; }
        /// <summary>
        /// List of StarSystems currently in the game.
        /// </summary>
        [JsonProperty]
        public List<StarSystem> Systems { get; internal set; } = new ();

        [JsonProperty]
        public EntityManager GlobalManager { get; internal set; }

        [JsonProperty]
        internal readonly SafeDictionary<string, EntityManager> GlobalManagerDictionary = new ();

        [JsonIgnore]
        internal ProcessorManager ProcessorManager { get; private set; }

        /// <summary>Resolves hits on ships through the configured damage engine. Not saved; engines are made on first use.</summary>
        [JsonIgnore]
        public Pulsar4X.Damage.DamageService Damage => System.Threading.LazyInitializer.EnsureInitialized(ref _damage, () => new Pulsar4X.Damage.DamageService(this));
        Pulsar4X.Damage.DamageService? _damage;

        /// <summary>Fights the clashes of its ground battles. Not saved; made on first use.</summary>
        [JsonIgnore]
        public Pulsar4X.GroundCombat.GroundCombatService GroundCombat => System.Threading.LazyInitializer.EnsureInitialized(ref _groundCombat, () => new Pulsar4X.GroundCombat.GroundCombatService(this));
        Pulsar4X.GroundCombat.GroundCombatService? _groundCombat;

        [JsonProperty]
        public Player SpaceMaster { get; internal set; } = new Player("Space Master", "");

        [JsonProperty]
        public List<Player> Players { get; internal set; }= new List<Player>();

        [JsonIgnore]
        public IOrderHandler OrderHandler { get; internal set; }

        /// <summary>What each faction's sensor watch can do: how long ghosts last, how many contacts it tracks, what it reports. Not saved.</summary>
        [JsonIgnore]
        public Pulsar4X.Sensors.ISensorWatchProvider SensorWatch { get; internal set; } = new Pulsar4X.Sensors.DefaultSensorWatch();

        [JsonProperty]
        public Entity GameMasterFaction { get; internal set; }

        [JsonProperty]
        public GameSettings Settings { get; internal set; }

        /// <summary>Multi-faction phase 9: clocks, caps and live charters for runtime NPC companies.</summary>
        [JsonProperty]
        public NpcCompanyBook NpcCompanies { get; internal set; } = new();

        [JsonProperty]
        public ModDataStore StartingGameData { get; private set; }

        [JsonProperty]
        public GalaxyFactory GalaxyGen { get; private set; }

        /// <summary>
        /// The lazy galaxy graph and which of its stars are built. Null for a save from before the lazy galaxy (every
        /// system built, jump points already paired) and for games made without one (tests that build systems by hand).
        /// </summary>
        [JsonProperty]
        public LazyGalaxy? Galaxy { get; internal set; }

        /// <summary>
        /// Transfers between systems asked for during a step, applied on the main thread at the end of the step. Not
        /// saved: the queue is empty between steps.
        /// </summary>
        [JsonIgnore]
        internal PendingTransfers Transfers { get; } = new();

        /// <summary>What the player's captains reported during a step, posted on the main thread at the end of it. Not saved.</summary>
        [JsonIgnore]
        internal Pulsar4X.Comms.CaptainReports CaptainReports { get; } = new();

        [JsonProperty]
        public Dictionary<int, Entity> Factions { get; } = new ();

        /// <summary>
        /// Tracks the next available faction mask index (0-31).
        /// Used by FactionFactory when creating new factions.
        /// </summary>
        [JsonProperty]
        internal int NextFactionMaskIndex { get; set; } = 0;

        /// <summary>
        /// Maximum number of factions supported by the mask system (32 bits in an int).
        /// </summary>
        public const int MaxFactions = 32;

        /// <summary>
        /// Faction the local host binds on load. A future server ignores this when a connection names its own faction.
        /// -1 means this save has no human faction.
        /// </summary>
        [JsonProperty]
        public int LocalHumanFactionId { get; set; } = -1;

        /// <summary>
        /// Human factions beyond <see cref="LocalHumanFactionId"/> (multiplayer). Empty in every single-player game.
        /// </summary>
        [JsonProperty]
        public HashSet<int> AdditionalHumanFactionIds { get; set; } = new();

        /// <summary>
        /// Every faction played by a human: the local one, then the others in id order. Never the game master's.
        /// </summary>
        public IEnumerable<int> HumanFactionIds
            => AdditionalHumanFactionIds.OrderBy(id => id).Prepend(LocalHumanFactionId).Where(IsHumanFaction).Distinct();

        /// <summary>
        /// Whether <paramref name="factionId"/> is played by a human: <see cref="LocalHumanFactionId"/> or one of
        /// <see cref="AdditionalHumanFactionIds"/>, connected or not. The one check for rules that treat a player differently
        /// from an NPC. Access roles of <see cref="Players"/> do not count: they say who may look, not who plays.
        /// </summary>
        public bool IsHumanFaction(int factionId)
            => factionId >= 0 && factionId != GameMasterFaction?.Id
               && (factionId == LocalHumanFactionId || AdditionalHumanFactionIds.Contains(factionId));

        /// <summary>
        /// True when any faction in this game is human-controlled (<see cref="IsHumanFaction"/>). A headless game or a test
        /// with no human keeps the rules that only make sense against a player (NPC wages, the faction brains) switched off.
        /// </summary>
        public bool HasHumanFaction => LocalHumanFactionId >= 0 || AdditionalHumanFactionIds.Any(IsHumanFaction);

        /// <summary>How the shared clock is run when someone stops it. Saved with the game; the defaults are the
        /// behaviour from before it existed, so old saves and single-player are unchanged.</summary>
        [JsonProperty]
        public Pulsar4X.Api.TimePolicy TimePolicy { get; set; } = new();

        /// <summary>The rotating autosave: on or off, how often (game days) and how many files are kept. Saved with the game.
        /// Default on, daily, 3 files. <see cref="Autosaver"/> does the work.</summary>
        [JsonProperty]
        public Pulsar4X.Api.AutosaveSettings Autosave { get; set; } = new();

        /// <summary>Which game day the last autosave was taken for, and which file comes next. Saved, so a game loaded from
        /// an autosave carries on the rotation (and does not save again straight away). Not part of the simulation.</summary>
        [JsonProperty]
        internal AutosaveProgress AutosaveProgress { get; set; } = new();

        private GameAutosaver? _autosaver;

        /// <summary>The autosave worker for this game (where it saves, the SM suspend hook, the result event). Not saved.</summary>
        [JsonIgnore]
        public GameAutosaver Autosaver => _autosaver ?? System.Threading.Interlocked.CompareExchange(ref _autosaver, new GameAutosaver(this), null) ?? _autosaver!;

        /// <summary>When the next scheduled chunk starts (UTC), if the policy runs chunks. Saved, so a restart can catch up
        /// on chunks missed while the host was down.</summary>
        [JsonProperty]
        public DateTime? NextChunkUtc { get; set; }

        /// <summary>Persistent clock: the game date up to which each human faction was last played, to tell a returning player what they
        /// missed. Kept up to date while they are connected, so a crash loses nothing the save does not.</summary>
        [JsonProperty]
        public System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> LastPlayed { get; set; } = new();

        /// <summary>How many connected players must agree before the host may enter Space Master on a hosted game. Saved with
        /// the game like <see cref="TimePolicy"/>; the default (no vote) is the behaviour from before it existed.</summary>
        [JsonProperty]
        public Pulsar4X.Api.SmConsentPolicy SmConsentPolicy { get; set; } = new();

        /// <summary>The SM action log every player sees (kinds, roles and anonymous counts only). Saved, newest
        /// <see cref="MaxSmLogEntries"/> kept.</summary>
        [JsonProperty]
        public List<Pulsar4X.Api.SmLogEntry> SmLog { get; set; } = new();

        public const int MaxSmLogEntries = 500;

        /// <summary>Host-only and the rules for empires founded by joining players. Saved with the game like <see cref="TimePolicy"/>;
        /// the default is the behaviour from before it existed (the host plays, nobody founds an empire).</summary>
        [JsonProperty]
        public Pulsar4X.Api.NewEmpirePolicy NewEmpires { get; set; } = new();

        /// <summary>The starts set aside for new empires (<see cref="Pulsar4X.Api.NewEmpireSpawn.Premades"/>) not yet taken: each a star
        /// system's id and the id of its homeworld. Saved.</summary>
        [JsonProperty]
        public List<Pulsar4X.Factions.PremadeStart> PremadeStarts { get; set; } = new();

        /// <summary>The pre-made starts were set aside once (<see cref="Pulsar4X.Factions.NewcomerSpawner.ReservePremades"/>): a restart
        /// does not set aside more when they are all taken. Saved.</summary>
        [JsonProperty]
        public bool PremadesSetAside { get; set; }

        /// <summary>The faction whose player controls the clock, when set by the server host; otherwise the first human
        /// (<see cref="LocalHumanFactionId"/>). Not saved: a server sets it at start.</summary>
        [JsonIgnore]
        public int? HostFactionId { get; set; }

        /// <summary>The host's faction; -1 in a host-only game (<see cref="Pulsar4X.Api.NewEmpirePolicy.HostOnly"/>), where no faction is.</summary>
        public int EffectiveHostFactionId => NewEmpires.HostOnly ? -1 : HostFactionId ?? LocalHumanFactionId;

        /// <summary>How many human factions have halt on for <paramref name="type"/>, and how many there are.</summary>
        public (int For, int Of) HaltVotes(Pulsar4X.Events.EventType type)
        {
            int of = 0, yes = 0;
            foreach (var id in HumanFactionIds)
            {
                if (!Factions.ContainsKey(id)) continue;
                of++;
                if (Factions[id].TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info)
                    && info.EventLog != null && info.EventLog.HaltsOn(type))
                    yes++;
            }
            return (yes, of);
        }

        /// <summary>
        /// Whether the time policy lets <paramref name="factionId"/>'s halt on <paramref name="type"/> stop the shared
        /// clock. Read live, so a host's change applies to the very next halt. With one human it is always true.
        /// </summary>
        internal bool PolicyAllowsHalt(int factionId, Pulsar4X.Events.EventType type)
        {
            if (TimePulse.RealtimeRate > 0) return false;   // the persistent clock stops for nobody's events
            switch (TimePolicy.Trigger)
            {
                case Pulsar4X.Api.HaltTrigger.Host:
                    return !HasHumanFaction || factionId == EffectiveHostFactionId;
                case Pulsar4X.Api.HaltTrigger.Majority:
                    var (yes, of) = HaltVotes(type);
                    // With no human factions there is nobody to vote: treated as Any (the halt stops the clock).
                    return of == 0 || yes * 2 > of;
                default:
                    return true;
            }
        }

        /// <summary>This game's own event bus. Not saved: subscribers attach again after a load.</summary>
        [JsonIgnore]
        public EventManager Events { get; } = new();

        /// <summary>This game's own message bus. Not saved.</summary>
        [JsonIgnore]
        public MessagePublisher Messages { get; } = new();

        /// <summary>This game's entity and cargoable id counters. Saved as <see cref="NextEntityID"/> and <see cref="EntityIDCounter"/>.</summary>
        [JsonIgnore]
        internal IdCounters Ids { get; } = new();

        // This is horribly named, it is the next id for the ICargoables NOT Entities. The save name stays.
        // Field initializers call GetEntityID while the graph is built (and draw from this game, see OnDeserializing),
        // so OnDeserialized writes the saved values again after that walk.
        [JsonProperty]
        private int EntityIDCounterValue
        {
            get => EntityIDCounter;
            set
            {
                _restoredEntityIdCounter = value;
                EntityIDCounter = value;
            }
        }

        [JsonProperty]
        internal int NextEntityID
        {
            get => Ids.NextEntity;
            set
            {
                _restoredNextEntityId = value;
                Ids.NextEntity = value;
            }
        }

        private int _restoredEntityIdCounter;
        private int _restoredNextEntityId;

        /// <summary>The next cargoable id of this game.</summary>
        internal int EntityIDCounter
        {
            get => Ids.NextCargo;
            set => Ids.NextCargo = value;
        }

        [OnDeserializing]
        private void ScopeIdsWhileLoading(StreamingContext context)
        {
            // Game.Load opened a load on this thread: what the save's constructors draw comes from this game, never from
            // another game current on this thread. The draws are thrown away by RestoreIdCounters.
            if (t_loading)
                t_scope = this;
        }

        [OnDeserialized]
        private void RestoreIdCounters(StreamingContext context)
        {
            EntityIDCounter = _restoredEntityIdCounter;
            Ids.NextEntity = _restoredNextEntityId;
            // A save may say "TimePolicy": null, or carry a policy this build cannot run: both fall back to the defaults.
            if (TimePolicy == null || TimePolicy.Validate() != null) TimePolicy = new Pulsar4X.Api.TimePolicy();
            if (SmConsentPolicy == null || SmConsentPolicy.Validate() != null) SmConsentPolicy = new Pulsar4X.Api.SmConsentPolicy();
            if (NewEmpires == null || NewEmpires.Validate() != null) NewEmpires = new Pulsar4X.Api.NewEmpirePolicy();
            PremadeStarts ??= new();
            SmLog ??= new();
        }

        #region Current game on this thread

        [ThreadStatic] static Game? t_scope;
        [ThreadStatic] static bool t_loading;
        [ThreadStatic] static WeakReference<Game>? t_lastMade;

        /// <summary>
        /// The game code on this thread works for, for the static paths that have no game in reach (entity and cargoable
        /// ids, <see cref="EventManager.Instance"/>): the system being processed on this thread
        /// (<see cref="EntityManager.Current"/>), else the game whose <see cref="EnterScope"/> is open, else the last game
        /// made or loaded on this thread (held weakly). Null when there is none. Never a process-wide game.
        /// </summary>
        internal static Game? Current
        {
            get
            {
                if (EntityManager.Current?.Game is { } processing)
                    return processing;
                if (t_scope != null)
                    return t_scope;
                if (t_lastMade != null && t_lastMade.TryGetTarget(out var last))
                    return last;
                return null;
            }
        }

        /// <summary>True on a system's processing thread or inside an open <see cref="EnterScope"/> (not the last-made fallback).</summary>
        internal static bool HasScope => EntityManager.Current?.Game != null || t_scope != null;

        internal static Game RequireCurrent(string what)
            => Current ?? throw new InvalidOperationException(
                $"No game is current on this thread to take {what} from. Make or load the game on this thread, or open game.EnterScope().");

        /// <summary>Makes this game <see cref="Current"/> on this thread until the returned scope is disposed.</summary>
        public Scope EnterScope() => new(this);

        /// <summary>
        /// Makes this game the last one made on this thread (the <see cref="Current"/> fallback), as if it had been made or
        /// loaded here. For a game built on a worker thread and then handed to the UI thread.
        /// </summary>
        public void AdoptOnThisThread() => t_lastMade = new WeakReference<Game>(this);

        public readonly struct Scope : IDisposable
        {
            readonly Game? _previous;
            internal Scope(Game game)
            {
                _previous = t_scope;
                t_scope = game;
            }
            public void Dispose() => t_scope = _previous;
        }

        #endregion

        /// <summary>
        /// The game-wide stream, except on a system's processing thread, where it is that system's own stream. A
        /// processor that rolls through game.RNG (ship names, commander names, ages) then never shares a stream with
        /// a system on another thread, and a threaded run rolls the same as a single-threaded one.
        /// </summary>
        internal Random RNG => EntityManager.Current?.RNG ?? GlobalManager.RNG;

        /// <summary>The next portrait seed, from the running system's counter on a processing thread, else the global manager's.</summary>
        internal int NextPortraitSeed() => (EntityManager.Current ?? GlobalManager).NextPortraitSeed();

        public Game() { }

        /// <summary>
        /// A new game, with its own event and message buses and id counters: another game in this process is not
        /// touched. Becomes <see cref="Current"/> for this thread (see <see cref="Current"/>).
        /// </summary>
        public Game(NewGameSettings settings, ModDataStore modDataStore)
        {
            // A start list that names an id which is not loaded fails here, before a game exists, and
            // lists every such reference at once. Forgetting to call this still fails closed in the
            // factories with the same ModLoadException naming the one reference.
            var missingReferences = ModDataReferences.FindMissing(modDataStore);
            if (missingReferences.Count > 0)
                throw new ModLoadException(missingReferences);

            // The store's minerals and materials took cargoable ids while it loaded; this game's count after them.
            EntityIDCounter = modDataStore.Ids.NextCargo;
            // A game from fresh setup asks players for SM consent (75%); a game read from a save keeps what it stored, or None
            // when it stored nothing (the parameterless constructor above leaves the default). See SmConsentPolicy.NewGameDefault.
            SmConsentPolicy = Pulsar4X.Api.SmConsentPolicy.NewGameDefault();

            using (EnterScope())
            {
                ApplyModData(modDataStore);
                ApplySettings(settings);

                if(SystemGenSettings == null) throw new ArgumentNullException("SystemGenSettings cannot be null");
                if(Settings == null) throw new ArgumentNullException("Settings cannot be null");

                TimePulse = new (this);
                TimePulse.Initialize(this);
                ProcessorManager = new ProcessorManager(this);
                OrderHandler = new StandAloneOrderHandler(this);
                GlobalManager = new EntityManager();
                GlobalManager.Initialize(this, settings.MasterSeed);
                GameMasterFaction = FactionFactory.CreateSpaceMasterFaction(this, SpaceMaster, "SpaceMaster Faction");
                GalaxyGen = new GalaxyFactory(SystemGenSettings);
            }
            t_lastMade = new WeakReference<Game>(this);
        }

        public void ApplySettings(NewGameSettings settings)
        {
            Settings = settings;
        }

        public void ApplyModData(ModDataStore modDataStore)
        {
            StartingGameData = modDataStore;
            Themes = new SafeDictionary<string, ThemeBlueprint>(modDataStore.Themes);
            AtmosphericGases = new SafeDictionary<string, GasBlueprint>(modDataStore.AtmosphericGas);
            TechCategories = new SafeDictionary<string, TechCategoryBlueprint>(modDataStore.TechCategories);
            // A mod may rename or replace the settings entry: take the default one, else the only (or first) one.
            SystemGenSettings = ModDataReferences.PreferredOrFirst(modDataStore.SystemGenSettings, CoreIds.DefaultSystemGenSettings);
        }

        [CanBeNull]
        public Player? GetPlayerForToken(AuthenticationToken authToken)
        {
            if (SpaceMaster.IsTokenValid(authToken))
            {
                return SpaceMaster;
            }

            Player? foundPlayer = Players.Find(player => player.ID == authToken?.PlayerID);
            return foundPlayer?.IsTokenValid(authToken) == true ? foundPlayer : null;
        }

        public GasBlueprint GetGasBySymbol(string symbol)
        {
            return AtmosphericGases.Values.Where(g => g.ChemicalSymbol.Equals(symbol)).First();
        }

        /// <summary>
        /// The next cargoable id. While a mod store loads on this thread it comes from the store's counter. On a
        /// system's processing thread it comes from that system's block (see <see cref="EntityManager.TopUpIdBlocks"/>),
        /// elsewhere from the counter of the game current on this thread (<see cref="Current"/>), under a lock.
        /// </summary>
        public static int GetEntityID()
        {
            if (EntityIDGenerator.ModStoreIds is { } store)
                return store.TakeCargoId();
            if (EntityManager.Current is { } system && system.TryTakeCargoId(out int id))
                return id;
            return RequireCurrent("a cargoable id").Ids.TakeCargoId();
        }

        /// <summary>
        /// Allocates and returns the next available faction mask index.
        /// </summary>
        /// <returns>A unique index (0-31) for use in faction bit masks.</returns>
        /// <exception cref="InvalidOperationException">Thrown if all 32 faction slots are used.</exception>
        internal int AllocateFactionMaskIndex()
        {
            if (NextFactionMaskIndex >= MaxFactions)
                throw new InvalidOperationException($"Cannot create more than {MaxFactions} factions.");
            return NextFactionMaskIndex++;
        }

        /// <summary>One resolver for every save and load, so its contract cache is built once.</summary>
        static readonly NonPublicResolver SaveResolver = new();

        static JsonSerializerSettings SaveSettings() => new JsonSerializerSettings()
        {
            Formatting = Formatting.None,
            PreserveReferencesHandling = PreserveReferencesHandling.Objects,
            TypeNameHandling = TypeNameHandling.Objects,
            ContractResolver = SaveResolver,
        };

        /// <summary>The save as plain (not indented, not compressed) json. Files are written by <see cref="SaveToFile"/>.</summary>
        public static string Save(Game game)
        {
            DropTransferredGhosts(game);
            return JsonConvert.SerializeObject(game, SaveSettings());
        }

        /// <summary>
        /// Streams the save into <paramref name="output"/> as compact json, gzip-compressed unless
        /// <paramref name="compress"/> is false, without building the whole json in memory. Leaves the stream open.
        /// </summary>
        public static void Save(Game game, Stream output, bool compress = true)
        {
            DropTransferredGhosts(game);
            using var target = compress ? new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true) : (Stream?)null;
            using var writer = new StreamWriter(target ?? output, new UTF8Encoding(false), 1 << 16, leaveOpen: true);
            using (var json = new JsonTextWriter(writer) { Formatting = Formatting.None, CloseOutput = false })
                JsonSerializer.CreateDefault(SaveSettings()).Serialize(json, game);
            writer.Flush();
        }

        /// <summary>
        /// Writes the save to <paramref name="path"/> (gzip-compressed json; the extension is the caller's), through a
        /// temporary file beside it so a failed save does not leave half a file in its place.
        /// </summary>
        /// <param name="setAutosaveBase">True (a player's Save or Save As) makes <paramref name="path"/> the game's save file: the
        /// autosave files go beside it from now on (<see cref="GameAutosaver"/>). A server's backup copy passes false.</param>
        public static void SaveToFile(Game game, string path, bool compress = true, bool setAutosaveBase = true)
        {
            string temp = path + ".tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                Save(game, file, compress);
            File.Move(temp, path, overwrite: true);
            if (setAutosaveBase) game.Autosaver.SaveFilePath = path;
        }

        /// <summary>True when <paramref name="start"/> begins with the gzip magic bytes 1F 8B.</summary>
        public static bool IsGzip(ReadOnlySpan<byte> start) => start.Length >= 2 && start[0] == 0x1F && start[1] == 0x8B;

        /// <summary>
        /// Before a save is written: every system drops the entities it handed to another system and still holds until
        /// its next removal pass. The clock often pauses when a jump ends, so a save made then would otherwise hold
        /// those entities in both systems, and the tagged list that marks them is not saved.
        /// </summary>
        static void DropTransferredGhosts(Game game)
        {
            foreach (var mgr in game.GlobalManagerDictionary.Values.Distinct())
                mgr.DropTransferredGhosts();
        }

        /// <summary>
        /// Test only: writes a save the way saves were written before transferred ghosts were dropped on save, so the
        /// load repair can be tested against a save that still holds them.
        /// </summary>
        internal static void SaveToFileKeepingTransferredGhosts(Game game, string path)
        {
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            using var target = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
            using var writer = new StreamWriter(target, new UTF8Encoding(false), 1 << 16, leaveOpen: true);
            using var json = new JsonTextWriter(writer) { Formatting = Formatting.None, CloseOutput = false };
            JsonSerializer.CreateDefault(SaveSettings()).Serialize(json, game);
            writer.Flush();
        }

        /// <summary>
        /// Load repair for saves written before <see cref="DropTransferredGhosts"/>: an entity held by more than one
        /// manager is a transferred entity plus the copies left behind in the systems it left. It stays in the manager
        /// it moved to, found from where its position parent is (a fleet, which has no position, from its flagship),
        /// and the other managers drop it. Runs before entities are attached to their managers.
        /// </summary>
        static void RepairTransferredGhosts(Game game)
        {
            var managers = game.GlobalManagerDictionary.Values.Distinct().ToList();
            var holders = new Dictionary<int, List<EntityManager>>();
            foreach (var mgr in managers)
                foreach (int id in mgr.HeldEntityIds())
                {
                    if (!holders.TryGetValue(id, out var list))
                        holders[id] = list = new List<EntityManager>();
                    list.Add(mgr);
                }
            if (!holders.Values.Any(l => l.Count > 1))
                return;

            foreach (var mgr in managers)
                mgr.Game ??= game;

            EntityManager? HomeOf(int id, int depth)
            {
                if (!holders.TryGetValue(id, out var held) || held.Count == 0 || depth > 8)
                    return null;
                if (held.Count == 1)
                    return held[0];
                var any = held[0];
                if (any.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(id, out var position) && position.Parent != null
                    && position.Parent != Entity.InvalidEntity
                    && holders.TryGetValue(position.Parent.Id, out var parentHeld))
                {
                    var match = held.Where(parentHeld.Contains).ToList();
                    if (match.Count == 1)
                        return match[0];
                }
                if (any.TryGetDataBlob<Pulsar4X.Fleets.FleetDB>(id, out var fleet))
                {
                    if (fleet.FlagShipID >= 0 && fleet.FlagShipID != id)
                    {
                        var flagHome = HomeOf(fleet.FlagShipID, depth + 1);
                        if (flagHome != null && held.Contains(flagHome))
                            return flagHome;
                    }
                    else if (held.Contains(game.GlobalManager))
                    {
                        // A fleet with no flagship waits on the global manager.
                        return game.GlobalManager;
                    }
                }
                return null;
            }

            foreach (var (id, held) in holders)
            {
                if (held.Count < 2) continue;
                var home = HomeOf(id, 0);
                if (home == null || !home.TryGetEntityById(id, out var entity))
                    continue;
                foreach (var mgr in held)
                    if (!ReferenceEquals(mgr, home))
                        mgr.DropLoadedGhost(entity);
            }
        }

        /// <summary>
        /// Loads a save from a seekable stream (a file or memory): gzip-compressed (magic 1F 8B) or plain json, told apart
        /// by the first bytes, so saves from before compression still load.
        /// </summary>
        public static Game Load(Stream input, Action<Game>? accept = null)
        {
            if (!input.CanSeek)
                throw new NotSupportedException("Game.Load needs a seekable stream (a file or a MemoryStream).");
            Span<byte> head = stackalloc byte[2];
            long start = input.Position;
            int read = input.ReadAtLeast(head, 2, throwOnEndOfStream: false);
            input.Position = start;
            bool gzip = IsGzip(head[..read]);
            var buffered = input;
            return LoadWith(() =>
            {
                using var source = gzip ? new GZipStream(buffered, CompressionMode.Decompress, leaveOpen: true) : (Stream?)null;
                using var reader = new StreamReader(source ?? buffered, Encoding.UTF8, true, 1 << 16, leaveOpen: true);
                using var json = new JsonTextReader(reader) { CloseInput = false };
                return JsonSerializer.CreateDefault(SaveSettings()).Deserialize<Game>(json)
                    ?? throw new InvalidOperationException("Could not read that save.");
            }, accept);
        }

        /// <summary><see cref="Load(Stream, Action{Game}?)"/> from a file: a gzip save or an older plain-json one.</summary>
        public static Game LoadFromFile(string path, Action<Game>? accept = null)
        {
            Game game;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                game = Load(file, accept);
            game.Autosaver.SaveFilePath = path;   // autosaves go beside the file the game was loaded from
            return game;
        }

        public static Game Load(string json, Action<Game>? accept = null) => LoadWith(() => ReadGame(json), accept);

        /// <summary>
        /// Reads a save into a new game with its own buses and counters (restored from the save). Another game in this
        /// process, current on this thread or not, is not touched, and a load that fails leaves nothing behind. The
        /// loaded game becomes <see cref="Current"/> for this thread.
        /// </summary>
        static Game LoadWith(Func<Game> read, Action<Game>? accept)
        {
            var previousScope = t_scope;
            bool previousLoading = t_loading;
            Game loadedGame;
            try
            {
                // The game being read makes itself current as soon as it exists (ScopeIdsWhileLoading).
                t_loading = true;
                LoadGameSteps.Report(LoadGameSteps.ReadingSave);
                loadedGame = read();
                t_loading = previousLoading;
                t_scope = loadedGame;

                // Manager is null until SetEntities. The host reads FactionInfoDB
                // through Entity.TryGetDataBlob, so entities are attached before
                // accept. Processor setup stays in Rehydrate, after accept succeeds.
                LoadGameSteps.Report(LoadGameSteps.RestoringEntities);
                RepairTransferredGhosts(loadedGame);

                foreach (var mgr in loadedGame.GlobalManagerDictionary)
                    mgr.Value.SetEntities();

                // Refuses a galaxy made by another generator version, and recomputes the unexplored galaxy from the seed.
                LoadGameSteps.Report(LoadGameSteps.RebuildingGalaxy);
                loadedGame.Galaxy?.AfterLoad(loadedGame);

                accept?.Invoke(loadedGame);

                LoadGameSteps.Report(LoadGameSteps.FinishingLoad);
                Rehydrate(loadedGame);
            }
            finally
            {
                t_loading = previousLoading;
                t_scope = previousScope;
            }
            t_lastMade = new WeakReference<Game>(loadedGame);
            return loadedGame;
        }

        static Game ReadGame(string json)
        {
            var loadedGame = JsonConvert.DeserializeObject<Game>(json, SaveSettings());
            if (loadedGame == null)
                throw new InvalidOperationException("Could not read that save.");
            return loadedGame;
        }

        static void Rehydrate(Game loadedGame)
        {
            // Only this game's own buses: whatever subscribed while the save was read starts over, as before.
            loadedGame.Events.Clear();
            loadedGame.Messages.Clear();
            loadedGame.TimePulse.Initialize(loadedGame);
            loadedGame.ProcessorManager = new ProcessorManager(loadedGame);
            loadedGame.OrderHandler = new StandAloneOrderHandler(loadedGame);

            foreach (var mgr in loadedGame.GlobalManagerDictionary)
                mgr.Value.Initialize(loadedGame, postLoad: true);

            // Colony sites saved outside the latitude band come into it (docs/plans/colony-impact.md §2.1).
            Pulsar4X.Colonies.ColonySites.ClampToBand(loadedGame);

            // Hook up the event logs. MasterTimePulse and the retention limits are not serialized on the log, so re-attach them.
            // A save from before the retention settings loads the defaults.
            loadedGame.Settings.Retention ??= new DataRetentionSettings();
            foreach(var (id, faction) in loadedGame.Factions)
            {
                if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                FactionStanceRules.MigrateGrants(info);
                if (info.EventLog is FactionEventLog factionLog)
                {
                    factionLog.AttachTimePulse(loadedGame.TimePulse);
                    // Saves from before these halt defaults were added have no setting for them: take the default (pause), as a new game does.
                    foreach (var defaultPauseEvent in new[] { EventType.JumpExited, EventType.ContactGained, EventType.BeingPainted, EventType.TrackedContactAlert, EventType.GroundBattle, EventType.ColonyAssault, EventType.ShipBoarding, EventType.Planetfall })
                    {
                        if (!factionLog.HaltSettings.ContainsKey(defaultPauseEvent))
                        {
                            bool halt = !loadedGame.Settings.DefaultHaltOnEvents.TryGetValue(defaultPauseEvent, out var saved) || saved;
                            factionLog.SetHaltsOn(defaultPauseEvent, halt);
                        }
                    }
                }
                info.EventLog.Retention = loadedGame.Settings.Retention.EventLog;
                info.EventLog.Subscribe(loadedGame.Events);
            }
            // The space master faction is also in Factions (CreatePlayerFaction adds it), so the loop above already
            // subscribed its log. Subscribing again would log every event twice.
            if (!loadedGame.Factions.ContainsKey(loadedGame.GameMasterFaction.Id))
            {
                if (!loadedGame.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                var masterLog = factionInfoDB.EventLog;
                masterLog.Retention = loadedGame.Settings.Retention.EventLog;
                masterLog.Subscribe(loadedGame.Events);
            }

            foreach (var manager in loadedGame.GlobalManagerDictionary.Values)
                RehydrateActions(loadedGame, manager);

            // Power state saved under older rules (demand, battery limits) is brought up to date.
            Pulsar4X.Energy.EnergyLoadRefresh.AfterLoad(loadedGame);

            // A seat left pointing at a dead or foreign person (from before a commander's death cleared it) is emptied.
            GameEngine.People.IndustrySeat.AfterLoad(loadedGame);
            GameEngine.People.MarketSeat.AfterLoad(loadedGame);

            // A save from before component designs had a DesignVersion: a design still locked (research not done) is a
            // prototype again (0), every other one loaded at 1. Before the unlock re-check, which may unlock some.
            Pulsar4X.Components.ComponentDesignVersions.AfterLoad(loadedGame);

            // A save from before a tech id was renamed: the old ids in its tech trees and research queues become the new ones.
            Pulsar4X.Technology.TechIdMigration.AfterLoad(loadedGame);

            // A save from before a gas id was renamed (the "hyrdogen-" and "kyrpton" typos): its gas lists and atmospheres use the new ids.
            Pulsar4X.Galaxy.GasIdMigration.AfterLoad(loadedGame);

            // A save from before moons took their sun distance from their planet's orbit: their base temperature is recomputed.
            Pulsar4X.Galaxy.MoonTemperatureFix.AfterLoad(loadedGame);

            // A tech level researched before the data moved an unlock down to it never fired that unlock: re-apply the
            // current data's unlocks of every researched level (only adds; already unlocked or researched is left alone).
            Pulsar4X.Technology.TechUnlockRecheck.AfterLoad(loadedGame, out var currentMods);

            // A save from before ground weapons or vehicle engines could be designed gets the templates for them.
            Pulsar4X.GroundCombat.GroundKitDesigner.AfterLoad(loadedGame, currentMods);

            // A design the data no longer ships (the Regolith Mine) is marked obsolete: built copies keep working, none are built anew.
            Pulsar4X.Industry.ObsoleteDesigns.AfterLoad(loadedGame);

            // Each Thrumbrood creature's body design is on no design list, so the faction's own link-up above misses it.
            foreach (var faction in loadedGame.Factions.Values)
                if (faction.TryGetDataBlob<Pulsar4X.Thrumbrood.ThrumbroodFactionDB>(out var brood))
                    brood.LinkBodies();

            // A save from before the jump drive was its own component: warp ships keep jumping, warp builders can build one.
            Pulsar4X.JumpPoints.JumpDriveMigration.AfterLoad(loadedGame);

            // A save from before jump points were named after their destination: each faction sees the names of those it found.
            Pulsar4X.JumpPoints.JumpPointNames.AfterLoad(loadedGame);

            // A save from before the blocs made food and stainless steel: their Sell rows get the data's output.
            Pulsar4X.Logistics.BlocProductionMigration.AfterLoad(loadedGame);

            // Market price history past the daily tier rolls up (a save from before the tiers kept 730 daily buckets per good).
            Pulsar4X.Logistics.MarketHistory.AfterLoad(loadedGame);

            // Each faction forgets contacts on entities destroyed long ago (a save from before kept every one it ever saw).
            Pulsar4X.Sensors.SensorContactRetention.AfterLoad(loadedGame);

            // Ship, fleet and colony log books are held to their limits (a save from before kept every line).
            GameEngine.Engine.Orders.ShipLogBook.AfterLoad(loadedGame);

            // A save from before portraits has no seeds: each person gets the one derived from their id.
            Pulsar4X.People.Portraits.AfterLoad(loadedGame);

            // The Thrumbrood expedition save: captain skills, a seated Flag Officer and a free officer of the opposite Caution.
            Pulsar4X.People.ThrumbroodExpeditionOfficers.AfterLoad(loadedGame);

            // A save from before captains counted as crew boards each seated captain once; a bridgeless ship is automated and carries no crew.
            foreach (var manager in loadedGame.GlobalManagerDictionary.Values)
                foreach (var ship in manager.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipCrewDB>())
                    Pulsar4X.Ships.ShipCrew.AfterLoad(ship);

            // A station extended in place has a design of its own that no faction lists.
            foreach (var manager in loadedGame.GlobalManagerDictionary.Values)
                foreach (var station in manager.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.SurfaceLinkDB>())
                    if (station.TryGetDataBlob<Pulsar4X.Ships.ShipInfoDB>(out var shipInfo) && station.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var owner))
                        shipInfo.Design.LayoutFaction ??= owner;

            foreach (var system in loadedGame.Systems)
                system.UpdateActivityState();

            // A save from before mixed groups could assault a colony may have an army that stands idle before one: it goes in.
            Pulsar4X.GroundCombat.GroundArmies.AfterLoad(loadedGame);

            // The passenger ledgers are refreshed from the loaded colonies, wages and temperatures (a save from before the
            // ledger, or saved between daily passes, shows who wants to move at once). No daily voluntary batch is added.
            foreach (var system in loadedGame.Systems)
                Pulsar4X.Logistics.MigrationBook.Refresh(system, accrueVoluntary: false);

            // settings.Context = new StreamingContext(StreamingContextStates.All, loadedGame);
            // loadedGame.TimePulse = JsonConvert.DeserializeObject<MasterTimePulse>(JObject.Parse(json)["GameInfo"]["TimePulse"].ToString(), settings);
            // loadedGame.ProcessorManager = new ProcessorManager(loadedGame);
            // //loadedGame.ProcessorManager = JsonConvert.DeserializeObject<ProcessorManager>(JObject.Parse(json)["GameInfo"]["ProcessManager"].ToString(), settings);
            // loadedGame.GlobalManager = JsonConvert.DeserializeObject<EntityManager>(JObject.Parse(json)["GameInfo"]["GlobalManager"].ToString(), settings);
            // loadedGame.GlobalManager.Initialize(loadedGame);
            // loadedGame.GameMasterFaction = JsonConvert.DeserializeObject<Entity>(JObject.Parse(json)["GameInfo"]["GameMasterFaction"].ToString(), settings);
            // StandAloneOrderHandler currently doesn't need to be serialized
            // loadedGame.OrderHandler = JsonConvert.DeserializeObject<StandAloneOrderHandler>(JObject.Parse(json)["OrderHandler"].ToString(), settings);
        }

        static void RehydrateActions(Game game, EntityManager manager)
        {
            foreach (var entity in manager.GetAllEntitiesWithDataBlob<ActionQueueDB>())
            {
                if (!entity.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
                foreach (var action in queue.ActionList)
                    action.Rehydrate(game);
            }
        }

        public void PostNewGameInitialization()
        {
            // There are few DB's that need to run the processor when the game begins
            foreach(var system in Systems)
            {
                var entitiesWithEnergyGen = system.GetAllEntitiesWithDataBlob<EnergyGenAbilityDB>();
                foreach (var entity in entitiesWithEnergyGen)
                {
                    ProcessorManager.GetInstanceProcessor(nameof(EnergyGenProcessor)).ProcessEntity(entity, TimePulse.GameGlobalDateTime);
                }

                var entitiesWithSensors = system.GetAllEntitiesWithDataBlob<SensorAbilityDB>();
                foreach (var entity in entitiesWithSensors)
                {
                    ProcessorManager.GetInstanceProcessor(nameof(SensorScan)).ProcessEntity(entity, TimePulse.GameGlobalDateTime);
                }

                // Systems with faction entities start as Background, others stay Stasis (default)
                system.UpdateActivityState();
            }

            // New games start with a month of seeded market history (flavor only). Not run on load or mid-game founding.
            foreach (var system in Systems)
            {
                foreach (var office in system.GetAllEntitiesWithDataBlob<LogiBaseDB>())
                    MarketHistory.SeedPriorDays(office);
            }
        }

        /// <summary>
        /// Re-arm the pulse's earliest-wins halt cap from live game state: in-flight
        /// warps the faction will pause on (standing WarpExited or a one-shot on that
        /// warp order), and current not-started one-shot orders with a future start.
        /// A follower behind a blocking order is not current, even if its ActionOnDate
        /// is already past — arming that would re-halt during the earlier warp.
        /// </summary>
        internal void RefreshHaltingInterupts()
        {
            TimePulse.ClearHaltingInterupt();
            DateTime now = TimePulse.GameGlobalDateTime;
            foreach (var system in Systems)
                ArmHaltingInterupts(system, now);
            if (GlobalManager != null)
                ArmHaltingInterupts(GlobalManager, now);
        }

        void ArmHaltingInterupts(EntityManager manager, DateTime now)
        {
            foreach (var entity in manager.GetAllEntitiesWithDataBlob<WarpMovingDB>())
            {
                if (!entity.TryGetDataBlob<WarpMovingDB>(out var warp))
                    continue;
                if (!warp.HasStarted || warp.IsAtTarget || warp.PredictedExitTime <= now)
                    continue;
                bool wantHalt = FactionHaltsOn(entity, EventType.WarpExited);
                if (!wantHalt && entity.TryGetDataBlob<ActionQueueDB>(out var warpQueue))
                {
                    foreach (var action in warpQueue.ActionList)
                    {
                        if (action is WarpMoveAction && action.PauseOnAction && !IsDone(action)
                            && FactionCanHaltClock(action.RequestingFactionGuid))
                        {
                            wantHalt = true;
                            break;
                        }
                    }
                }
                if (wantHalt)
                    TimePulse.AddHaltingInterupt(warp.PredictedExitTime);
            }

            foreach (var entity in manager.GetAllEntitiesWithDataBlob<ActionQueueDB>())
            {
                if (!entity.TryGetDataBlob<ActionQueueDB>(out var queue))
                    continue;
                int mask = 0;
                foreach (var action in queue.ActionList)
                {
                    if (IsDone(action))
                    {
                        // Goal-tagged finished work still holds the lane, same as ActionQueueProcessor.
                        if (!string.IsNullOrEmpty(action.ParentGoalId) && action.IsBlocking)
                            mask |= (int)action.ActionLanes;
                        continue;
                    }
                    bool current = (mask & (int)action.ActionLanes) == 0;
                    if (action.IsBlocking)
                        mask |= (int)action.ActionLanes;
                    if (!current || !action.PauseOnAction || action.IsRunning
                        || !FactionCanHaltClock(action.RequestingFactionGuid))
                        continue;
                    // The box pauses when the order ends. That time is not known ahead, but an
                    // order that ends as it starts ends at its start, so the step stops there.
                    // Future start only. A past ActionOnDate on a current-but-blocked
                    // follower never reaches here; a current one due now is started
                    // in this step, not capped at "now" (that would zero-length-loop).
                    if (action.ActionOnDate > now)
                        TimePulse.AddHaltingInterupt(action.ActionOnDate);
                }
            }

            // A doom asteroid's impact pauses the clock when a human player halts on it (DoomAsteroidImpact halt, set by the
            // client). The step ends an hour after the predicted date, by when the hourly DoomAsteroidProcessor has hit, so
            // the pause lands there and not at the end of a long tick.
            if (Factions.Any(f => IsHumanFaction(f.Key) && f.Value.TryGetDataBlob<FactionInfoDB>(out var playerInfo)
                && playerInfo.EventLog != null && playerInfo.EventLog.HaltsOn(EventType.DoomAsteroidImpact)))
            {
                foreach (var doom in manager.GetAllDataBlobsOfType<Pulsar4X.DoomAsteroid.DoomsdayAsteroidDB>())
                {
                    var hit = doom.PredictedImpactDate + TimeSpan.FromHours(1);
                    if (doom.IsThreat && hit > now)
                        TimePulse.AddHaltingInterupt(hit);
                }
            }
        }

        /// <summary>
        /// Whether pauses for <paramref name="factionId"/> may stop the shared clock. Every faction,
        /// NPCs included, gets the default halt settings and its own event log, but only the local
        /// human faction should stop time: an NPC survey ship's WarpExited used to pause the game
        /// with the reason filed under the NPC, so the player saw a plain "Paused". A game with no
        /// human faction recorded (headless, tests) lets any faction pause, as before.
        /// </summary>
        internal bool FactionCanHaltClock(int factionId)
            => !HasHumanFaction || IsHumanFaction(factionId);

        bool FactionHaltsOn(Entity entity, EventType eventType)
        {
            if (!FactionCanHaltClock(entity.FactionOwnerID))
                return false;
            if (!Factions.TryGetValue(entity.FactionOwnerID, out var faction))
                return false;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || info.EventLog == null)
                return false;
            return info.EventLog.HaltsOn(eventType);
        }

        // Status only: planning the halts must not run an action's progress check (a finished cargo
        // transfer detaches itself there), nor end it before the ActionQueueProcessor reports it.
        static bool IsDone(EntityAction action) => action.IsFinished;
    }

    // public class GameConverter : JsonConverter
    // {
    //     public override bool CanConvert(Type objectType)
    //     {
    //         return objectType == typeof(Game);
    //     }

    //     public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
    //     {
    //         var jsonObject = JToken.Load(reader);

    //         List<ModManifest> modManifests = jsonObject["ModInfo"].ToObject<List<ModManifest>>(serializer);

    //         ModLoader modLoader = new ModLoader();
    //         ModDataStore modDataStore = new ModDataStore();

    //         foreach(var manifest in modManifests)
    //         {
    //             var modInfoFilePath = Path.Combine(manifest.ModDirectory, "modInfo.json");

    //             modLoader.LoadModManifest(modInfoFilePath, modDataStore);
    //         }

    //         var settings = jsonObject["Settings"].ToObject<NewGameSettings>(serializer);
    //         //var settings = new NewGameSettings();

    //         var game = jsonObject["GameInfo"].ToObject<Game>(serializer);
    //         game.ApplySettings(settings);
    //         game.ApplyModData(modDataStore);
    //         game.Initialize();

    //         return game;
    //     }

    //     public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
    //     {
    //         var game = (Game)value;
    //         var jsonObject = new JObject();

    //         var modInfo = JToken.FromObject(game.StartingGameData.ModManifests, serializer);
    //         var settings = JToken.FromObject(game.Settings, serializer);
    //         var gameInfo = new JObject();

    //         // For each property in the Game class, serialize it using the serializer.
    //         gameInfo["TimePulse"] = JToken.FromObject(game.TimePulse, serializer);

    //         // ProcessManager currently doesn't need to be serialized
    //         //gameInfo["ProcessManager"] = JToken.FromObject(game.ProcessorManager, serializer);

    //         // StandAloneOrderHandler currently doesn't need to be serialized
    //         // gameInfo["OrderHandler"] = JToken.FromObject(game.OrderHandler, serializer);

    //         gameInfo["GlobalManager"] = JToken.FromObject(game.GlobalManager, serializer);
    //         gameInfo["GameMasterFaction"] = JToken.FromObject(game.GameMasterFaction, serializer);
    //         gameInfo["Systems"] = JToken.FromObject(game.Systems, serializer);
    //         // TODO: Serialize the other properties.

    //         jsonObject["ModInfo"] = modInfo;
    //         jsonObject["Settings"] = settings;
    //         jsonObject["GameInfo"] = gameInfo;

    //         jsonObject.WriteTo(writer);
    //     }
    // }
}