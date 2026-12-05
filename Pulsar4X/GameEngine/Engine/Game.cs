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

        [JsonProperty]
        public Player SpaceMaster { get; internal set; } = new Player("Space Master", "");

        [JsonProperty]
        public List<Player> Players { get; internal set; }= new List<Player>();

        [JsonIgnore]
        public IOrderHandler OrderHandler { get; internal set; }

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
        /// Human factions beyond <see cref="LocalHumanFactionId"/> (multiplayer). Empty in every single-player
        /// game and in saves from before multiplayer, so those behave exactly as before.
        /// </summary>
        [JsonProperty]
        public HashSet<int> AdditionalHumanFactionIds { get; set; } = new();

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

        /// <summary>How many connected players must agree before the host may enter Space Master on a hosted game. Saved with
        /// the game like <see cref="TimePolicy"/>; the default (no vote) is the behaviour from before it existed.</summary>
        [JsonProperty]
        public Pulsar4X.Api.SmConsentPolicy SmConsentPolicy { get; set; } = new();

        /// <summary>The SM action log every player sees (kinds, roles and anonymous counts only). Saved, newest
        /// <see cref="MaxSmLogEntries"/> kept.</summary>
        [JsonProperty]
        public List<Pulsar4X.Api.SmLogEntry> SmLog { get; set; } = new();

        public const int MaxSmLogEntries = 500;

        /// <summary>The faction whose player controls the clock, when set by the server host; otherwise the first human
        /// (<see cref="LocalHumanFactionId"/>). Not saved: a server sets it at start.</summary>
        [JsonIgnore]
        public int? HostFactionId { get; set; }

        public int EffectiveHostFactionId => HostFactionId ?? LocalHumanFactionId;

        /// <summary>The existing human factions that vote under the Majority trigger, whether or not anyone is connected.</summary>
        private IEnumerable<int> VotingFactions()
        {
            if (!HasHumanFaction) yield break;
            if (Factions.ContainsKey(LocalHumanFactionId)) yield return LocalHumanFactionId;
            foreach (var id in AdditionalHumanFactionIds.OrderBy(i => i))
                if (id != LocalHumanFactionId && Factions.ContainsKey(id)) yield return id;
        }

        /// <summary>How many human factions have halt on for <paramref name="type"/>, and how many there are.</summary>
        public (int For, int Of) HaltVotes(Pulsar4X.Events.EventType type)
        {
            int of = 0, yes = 0;
            foreach (var id in VotingFactions())
            {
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

        /// <summary>True when the game has at least one human faction (false for headless runs and tests with none).</summary>
        public bool HasHumanFaction => LocalHumanFactionId >= 0;

        /// <summary>
        /// Whether <paramref name="factionId"/> is played by a human: the local human faction or any of
        /// <see cref="AdditionalHumanFactionIds"/>. Rules that treat "the player" differently from NPCs ask this,
        /// so a game can have several players. In a one-human game it is the same test as
        /// <c>factionId == LocalHumanFactionId</c>.
        /// </summary>
        public bool IsHumanFaction(int factionId)
            => HasHumanFaction && (factionId == LocalHumanFactionId || AdditionalHumanFactionIds.Contains(factionId));

        // This is horribly named, it generates the ID's for the ICargoables NOT Entities.
        // Setters restore the statics. Field initializers call GetEntityID while the graph is built,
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
            get => EntityIDGenerator.NextId;
            set
            {
                _restoredNextEntityId = value;
                EntityIDGenerator.NextId = value;
            }
        }

        private int _restoredEntityIdCounter;
        private int _restoredNextEntityId;

        internal static int EntityIDCounter = 0;

        [OnDeserialized]
        private void RestoreIdCounters(StreamingContext context)
        {
            EntityIDCounter = _restoredEntityIdCounter;
            EntityIDGenerator.NextId = _restoredNextEntityId;
            // A save may say "TimePolicy": null, or carry a policy this build cannot run: both fall back to the defaults.
            if (TimePolicy == null || TimePolicy.Validate() != null) TimePolicy = new Pulsar4X.Api.TimePolicy();
            if (SmConsentPolicy == null || SmConsentPolicy.Validate() != null) SmConsentPolicy = new Pulsar4X.Api.SmConsentPolicy();
            SmLog ??= new();
        }

        internal event EventHandler PostLoad;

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
        /// Clears all static/singleton state to prepare for a new game session.
        /// This must be called before creating a new game to prevent state leakage
        /// from a previous game session.
        /// </summary>
        internal static void ClearGlobalState()
        {
            EventManager.Instance.Clear();
            MessagePublisher.Instance.Clear();
        }

        public Game(NewGameSettings settings, ModDataStore modDataStore)
        {
            // A start list that names an id which is not loaded fails here, before a game exists, and
            // lists every such reference at once. Forgetting to call this still fails closed in the
            // factories with the same ModLoadException naming the one reference.
            var missingReferences = ModDataReferences.FindMissing(modDataStore);
            if (missingReferences.Count > 0)
                throw new ModLoadException(missingReferences);

            ClearGlobalState();
            // A game from fresh setup asks players for SM consent (75%); a game read from a save keeps what it stored, or None
            // when it stored nothing (the parameterless constructor above leaves the default). See SmConsentPolicy.NewGameDefault.
            SmConsentPolicy = Pulsar4X.Api.SmConsentPolicy.NewGameDefault();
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
            SystemGenSettings = modDataStore.SystemGenSettings["default-system-gen-settings"];
        }

        [CanBeNull]
        public Player? GetPlayerForToken(AuthenticationToken authToken)
        {
            if (SpaceMaster.IsTokenValid(authToken))
            {
                return SpaceMaster;
            }

            Player? foundPlayer = Players.Find(player => player.ID == authToken?.PlayerID);
            return foundPlayer?.IsTokenValid(authToken) != null ? foundPlayer : null;
        }

        public GasBlueprint GetGasBySymbol(string symbol)
        {
            return AtmosphericGases.Values.Where(g => g.ChemicalSymbol.Equals(symbol)).First();
        }

        static readonly object s_cargoIdLock = new();

        /// <summary>
        /// The next cargoable id. On a system's processing thread it comes from that system's block (see
        /// <see cref="EntityManager.TopUpIdBlocks"/>), elsewhere from the game-wide counter under a lock.
        /// </summary>
        public static int GetEntityID()
        {
            if (EntityManager.Current is { } system && system.TryTakeCargoId(out int id))
                return id;
            lock (s_cargoIdLock)
            {
                if (EntityIDCounter == int.MaxValue)
                    throw new OverflowException("The cargoable id counter overflowed.");
                return EntityIDCounter++;
            }
        }

        /// <summary>Reserves <paramref name="count"/> consecutive cargoable ids and returns the first.</summary>
        internal static int ReserveCargoIdBlock(int count)
        {
            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));
            lock (s_cargoIdLock)
            {
                if (count > 0 && EntityIDCounter > int.MaxValue - count)
                    throw new OverflowException($"The cargoable id counter would overflow (next={EntityIDCounter}, count={count}).");
                int first = EntityIDCounter;
                EntityIDCounter += count;
                return first;
            }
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
            return JsonConvert.SerializeObject(game, SaveSettings());
        }

        /// <summary>
        /// Streams the save into <paramref name="output"/> as compact json, gzip-compressed unless
        /// <paramref name="compress"/> is false, without building the whole json in memory. Leaves the stream open.
        /// </summary>
        public static void Save(Game game, Stream output, bool compress = true)
        {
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

        static Game LoadWith(Func<Game> read, Action<Game>? accept)
        {
            int previousCargoId = EntityIDCounter;
            int previousEntityId = EntityIDGenerator.NextId;

            // Restores the id counters from before this load. Returns false when a
            // debugger is attached so the catch below does not run, and the debugger
            // stops on the line that threw.
            bool RestoreIds(int cargoId, int entityId)
            {
                EntityIDCounter = cargoId;
                EntityIDGenerator.NextId = entityId;
                return !Debugger.IsAttached;
            }

            Game loadedGame;
            try
            {
                loadedGame = read();
                // Manager is null until SetEntities. The host reads FactionInfoDB
                // through Entity.TryGetDataBlob, so entities are attached before
                // accept. Processor setup stays in Rehydrate: those processors
                // subscribe on the event bus, and that bus is cleared only after
                // accept succeeds.
                foreach (var mgr in loadedGame.GlobalManagerDictionary)
                    mgr.Value.SetEntities();

                // Refuses a galaxy made by another generator version, and recomputes the unexplored galaxy from the seed.
                loadedGame.Galaxy?.AfterLoad(loadedGame);

                accept?.Invoke(loadedGame);
            }
            catch (Exception) when (RestoreIds(previousCargoId, previousEntityId))
            {
                throw;
            }

            Rehydrate(loadedGame);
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
            ClearGlobalState();
            loadedGame.TimePulse.Initialize(loadedGame);
            loadedGame.ProcessorManager = new ProcessorManager(loadedGame);
            loadedGame.OrderHandler = new StandAloneOrderHandler(loadedGame);

            foreach (var mgr in loadedGame.GlobalManagerDictionary)
                mgr.Value.Initialize(loadedGame, postLoad: true);

            // Hook up the event logs. MasterTimePulse is not serialized on the log, so re-attach it.
            foreach(var (id, faction) in loadedGame.Factions)
            {
                var info = faction.GetDataBlob<FactionInfoDB>();
                FactionStanceRules.MigrateGrants(info);
                if (info.EventLog is FactionEventLog factionLog)
                    factionLog.AttachTimePulse(loadedGame.TimePulse);
                info.EventLog.Subscribe();
            }
            loadedGame.GameMasterFaction.GetDataBlob<FactionInfoDB>().EventLog.Subscribe();

            foreach (var manager in loadedGame.GlobalManagerDictionary.Values)
                RehydrateActions(loadedGame, manager);

            // Power state saved under older rules (demand, battery limits) is brought up to date.
            Pulsar4X.Energy.EnergyLoadRefresh.AfterLoad(loadedGame);

            // A seat left pointing at a dead or foreign person (from before a commander's death cleared it) is emptied.
            GameEngine.People.IndustrySeat.AfterLoad(loadedGame);
            GameEngine.People.MarketSeat.AfterLoad(loadedGame);

            // A save from before a tech id was renamed: the old ids in its tech trees and research queues become the new ones.
            Pulsar4X.Technology.TechIdMigration.AfterLoad(loadedGame);

            // A tech level researched before the data moved an unlock down to it never fired that unlock: re-apply the
            // current data's unlocks of every researched level (only adds; already unlocked or researched is left alone).
            Pulsar4X.Technology.TechUnlockRecheck.AfterLoad(loadedGame);

            // A save from before the blocs made food and stainless steel: their Sell rows get the data's output.
            Pulsar4X.Logistics.BlocProductionMigration.AfterLoad(loadedGame);

            // A save from before portraits has no seeds: each person gets the one derived from their id.
            Pulsar4X.People.Portraits.AfterLoad(loadedGame);

            // A save from before captains counted as crew boards each seated captain once; a bridgeless ship is automated and carries no crew.
            foreach (var manager in loadedGame.GlobalManagerDictionary.Values)
                foreach (var ship in manager.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipCrewDB>())
                    Pulsar4X.Ships.ShipCrew.AfterLoad(ship);

            foreach (var system in loadedGame.Systems)
                system.UpdateActivityState();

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
                var queue = entity.GetDataBlob<ActionQueueDB>();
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
                    // Future start only. A past ActionOnDate on a current-but-blocked
                    // follower never reaches here; a current one due now is started
                    // in this step, not capped at "now" (that would zero-length-loop).
                    if (action.ActionOnDate > now)
                        TimePulse.AddHaltingInterupt(action.ActionOnDate);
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

        static bool IsDone(EntityAction action)
        {
            if (action.Status == ActionStatus.Succeeded || action.Status == ActionStatus.Failed)
                return true;
            return action.IsFinished();
        }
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