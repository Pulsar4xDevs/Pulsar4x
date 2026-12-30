using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine.Auth;
using Pulsar4X.Engine.Sensors;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using System.Reflection;
using Pulsar4X.Messaging;
using Pulsar4X.Galaxy;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using System.Diagnostics.CodeAnalysis;

namespace Pulsar4X.Engine
{
    public class EntityManager
    {
        [JsonProperty]
        public string ManagerID { get; internal set; }

        [JsonIgnore]
        public Game Game { get;  internal set; }

        /// <summary>
        /// The Entities Dictionary holds all the entities this manager has. The Key
        /// is the Entities Id.
        /// </summary>
        [JsonProperty("Entities")]
        private SafeDictionary<int, Entity> _entities = new ();

        [JsonIgnore]
        public int EntityCount => _entities.Count;

        /// <summary>
        /// The DataBlobStores hold all the datablobs for the entities this manager has.
        /// The Type key and subsequent Dictionary are lazily instantiated as DataBlobs
        /// are added to the manager. This helps keep the managers as light and as fast
        /// as possible. To lookup a DataBlob for an Entity you need the Type of DataBlob
        /// you want and the Entities Id.
        /// </summary>
        [JsonProperty("DatablobStores")]
        private SafeDictionary<Type, SafeDictionary<int, BaseDataBlob>> _datablobStores = new ();

        /// <summary>
        /// A copy of <see cref="_datablobStores"/> that is never changed once made, so a lookup reads it without a lock.
        /// Stores are only ever added; a new one drops the copy. A lookup that misses looks again at the latest copy.
        /// </summary>
        [JsonIgnore]
        private volatile System.Collections.Frozen.FrozenDictionary<Type, SafeDictionary<int, BaseDataBlob>>? _storeLookup;

        private bool TryGetStore(Type type, [NotNullWhen(true)] out SafeDictionary<int, BaseDataBlob>? store)
        {
            var lookup = _storeLookup;
            if (lookup == null)
            {
                lock (_datablobStores)
                    lookup = _storeLookup ??= System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(_datablobStores);
            }
            if (lookup.TryGetValue(type, out store))
                return true;
            // The copy may have been taken before another thread added this type's store: look again at the latest copy.
            var latest = _storeLookup;
            if (latest == null)
            {
                lock (_datablobStores)
                    latest = _storeLookup ??= System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(_datablobStores);
            }
            if (ReferenceEquals(latest, lookup))
                return false;
            return latest.TryGetValue(type, out store);
        }

        [JsonIgnore]
        public DateTime StarSysDateTime => ManagerSubpulses.StarSysDateTime;

        private object _lockObj = new object();

        /// <summary>
        /// <see cref="GetAllEntitiesWithDataBlob{T}()"/>'s answers, per datablob type, in the order the full scan gives
        /// (the entity dictionary's order). A type's entry is dropped when a datablob of that type is set or removed, and
        /// every entry when an entity is added or removed; the stamps keep a scan that raced a change from being stored.
        /// </summary>
        [JsonIgnore] private Dictionary<Type, Entity[]>? _withBlobIndex;
        [JsonIgnore] private Dictionary<Type, long>? _withBlobStamps;
        [JsonIgnore] private long _entitiesStamp;
        private readonly object _withBlobLock = new object();

        void ForgetEntitiesWithBlob(Type type)
        {
            lock (_withBlobLock)
            {
                _withBlobIndex?.Remove(type);
                _withBlobStamps ??= new();
                _withBlobStamps[type] = _withBlobStamps.GetValueOrDefault(type) + 1;
            }
        }

        void ForgetAllEntitiesWithBlob()
        {
            lock (_withBlobLock)
            {
                _withBlobIndex?.Clear();
                _entitiesStamp++;
            }
        }

        internal List<Entity> _entitiesTaggedForRemoval = new List<Entity>();

        [JsonProperty]
        public ManagerSubPulse ManagerSubpulses { get; internal set; }

        [JsonProperty("FactionSensorContacts")]
        private Dictionary<int, SystemSensorContacts> _factionSensorContacts = new ();

        /// <summary>
        /// List of neutral entities per faction that the given
        /// faction knows about.
        /// </summary>
        [JsonProperty]
        private Dictionary<int, List<int>> _factionNeutralContacts = new ();

        /// <summary>
        /// Static reference to an invalid manager.
        /// </summary>
        [NotNull]
        [PublicAPI]
        public static readonly EntityManager InvalidManager = new EntityManager();

        /// <summary>
        /// Used to filter the entities that we should consider valid targets
        /// </summary>
        /// <param name="entity"></param>
        /// <returns></returns>
        public delegate bool FilterEntities(Entity entity);

        #region PsudoRNG

        /// <summary>
        /// This manager's node in the game's seed tree (<see cref="SeedTree"/>): the global manager hangs off the game root,
        /// a system off the root keyed by its system seed. Saved, so a load rebuilds the same sub-streams.
        /// </summary>
        [JsonProperty] private ulong _seed;

        /// <summary>
        /// The pre-seed-tree integer seed. Kept only so old saves still deserialize; a load maps it to <see cref="_seed"/>
        /// and starts a fresh runtime stream. New saves still write it, but it is not used at run time.
        /// </summary>
        [JsonProperty] private int _rngSeed = -1;

        /// <summary>A 32-bit view of <see cref="_seed"/> for code that keys an int seed off the manager (portraits, mineral layers).</summary>
        internal int RngSeed => SeedTree.ToInt(_seed);

        /// <summary>This manager's node in the seed tree.</summary>
        internal ulong SeedNode => _seed;

        /// <summary>
        /// The manager's gameplay stream. A <see cref="Pcg32Random"/> whose state is saved (<see cref="RngStateForSave"/>), so
        /// a loaded game makes the same rolls the unsaved game would have made.
        /// </summary>
        [JsonIgnore]
        public Random RNG = null!;

        [JsonProperty]
        private ulong[] RngStateForSave
        {
            get => RNG is Pcg32Random pcg ? new[] { pcg.State, pcg.Increment } : Array.Empty<ulong>();
            set => _restoredRngState = value;
        }

        private ulong[]? _restoredRngState;

        /// <summary>
        /// Switches <see cref="RNG"/> from the generation stream to the runtime stream (both children of this manager's
        /// node), so what generation drew never shifts what the running game rolls. Called once a system is generated.
        /// </summary>
        internal void BeginRuntimeStream() => RNG = new Pcg32Random(SeedTree.Derive(_seed, "runtime", 0));

        /// <summary>
        /// A fresh stream that is a pure function of this manager's node, <paramref name="domain"/> and <paramref name="key"/>.
        /// Nothing about it is saved: the same key always gives the same rolls, whatever happened before.
        /// </summary>
        internal Pcg32Random StreamFor(string domain, long key) => new(SeedTree.Derive(_seed, domain, key));

        // Portrait seeds come from their own counter-based stream (see Portraits), so drawing one never moves RNG.
        [JsonProperty] private int _portraitDraws;

        /// <summary>The next person's portrait seed: a hash of this manager's seed and a saved counter. Never 0.</summary>
        internal int NextPortraitSeed() => Pulsar4X.People.Portraits.Derive(RngSeed, System.Threading.Interlocked.Increment(ref _portraitDraws));

        internal int RNGNext()
        {
            return RNG.Next();
        }
        internal int RNGNext(int maxValue)
        {
            return RNG.Next(maxValue);
        }

        internal int RNGNext(int min, int max)
        {
            var next = RNG.Next(min, max);
            return next;
        }

        internal double RNGNextDouble()
        {
            var next = RNG.NextDouble();
            return next;
        }
        internal bool RNGNextBool(float chance)
        {
            return RNG.NextDouble() < chance;
        }
        internal bool RNGNextBool(double chance)
        {
            return RNG.NextDouble() < chance;
        }
        #endregion

        #region Processing context and id blocks

        [ThreadStatic] private static EntityManager? t_current;

        /// <summary>
        /// The system whose processors are running on this thread, or null on the main thread. While it is set,
        /// <see cref="Game.RNG"/> and the id generators use this system's own stream and id blocks, so a threaded run
        /// never shares a stream or a counter between systems, and makes the same draws as a single-threaded one.
        /// </summary>
        internal static EntityManager? Current => t_current;

        /// <summary>Makes this manager <see cref="Current"/> until the returned scope is disposed.</summary>
        internal ProcessingScope EnterProcessing() => new(this);

        internal readonly struct ProcessingScope : IDisposable
        {
            readonly EntityManager? _previous;
            public ProcessingScope(EntityManager manager)
            {
                _previous = t_current;
                t_current = manager;
            }
            public void Dispose() => t_current = _previous;
        }

        /// <summary>A system takes a fresh block when fewer than this many ids are left in its current one.</summary>
        internal const int IdBlockLowWater = 1024;
        /// <summary>Ids per block.</summary>
        internal const int IdBlockSize = 8192;

        // Entity ids (EntityIDGenerator) and cargoable ids (Game.GetEntityID) handed to this system while it runs.
        // Blocks are reserved from the game-wide counters on the main thread, in system order, before each step.
        [JsonProperty] private int _entityIdNext, _entityIdEnd, _cargoIdNext, _cargoIdEnd;

        // Ranges reserved this session (not saved). A load still has the current block in the four fields above.
        readonly List<(int Start, int End)> _reservedEntityIdBlocks = new();

        /// <summary>Entity-id blocks reserved for this system this session, plus the current block if it came from a save.</summary>
        internal IEnumerable<(int Start, int End)> ReservedEntityIdBlocks
        {
            get
            {
                if (_entityIdEnd > 0)
                    yield return (_entityIdEnd - IdBlockSize, _entityIdEnd);
                foreach (var block in _reservedEntityIdBlocks)
                    yield return block;
            }
        }

        internal bool EntityIdIsInAReservedBlock(int id)
        {
            foreach (var (start, end) in ReservedEntityIdBlocks)
            {
                if (id >= start && id < end)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Tops up both id blocks from this system's game's counters (<see cref="Game.Ids"/>). Called on the main thread
        /// for every active system, in system order, before a step runs, in threaded and single-threaded mode alike, so
        /// both modes hand out the same ids.
        /// </summary>
        internal void TopUpIdBlocks()
        {
            if (_entityIdEnd - _entityIdNext < IdBlockLowWater)
            {
                int start = Game.Ids.ReserveEntityBlock(IdBlockSize);
                _entityIdNext = start;
                _entityIdEnd = start + IdBlockSize;
                _reservedEntityIdBlocks.Add((start, _entityIdEnd));
            }
            if (_cargoIdEnd - _cargoIdNext < IdBlockLowWater)
            {
                _cargoIdNext = Game.Ids.ReserveCargoBlock(IdBlockSize);
                _cargoIdEnd = _cargoIdNext + IdBlockSize;
            }
        }

        /// <summary>The next entity id from this system's block, or false when the block is used up.</summary>
        internal bool TryTakeEntityId(out int id)
        {
            if (_entityIdNext < _entityIdEnd)
            {
                id = _entityIdNext++;
                return true;
            }
            id = 0;
            return false;
        }

        /// <summary>The next cargoable id from this system's block, or false when the block is used up.</summary>
        internal bool TryTakeCargoId(out int id)
        {
            if (_cargoIdNext < _cargoIdEnd)
            {
                id = _cargoIdNext++;
                return true;
            }
            id = 0;
            return false;
        }

        /// <summary>
        /// Walks every manager on the main thread and throws if two entities share an id. The per-add guard is skipped
        /// on a system thread (other systems' stores are changing), so this is the catch for a duplicate created during
        /// a step. Cheap enough to run after every step.
        /// </summary>
        internal static void ThrowIfDuplicateIds(Game game)
        {
            var seen = new Dictionary<int, Entity>();
            void Check(EntityManager manager)
            {
                foreach (var entity in manager.GetAllEntites())
                {
                    if (seen.TryGetValue(entity.Id, out var other) && !ReferenceEquals(other, entity))
                        throw new InvalidOperationException(
                            $"Duplicate entity id {entity.Id} in {manager.ManagerID} and {other.Manager?.ManagerID}.");
                    seen[entity.Id] = entity;
                }
            }
            if (game.GlobalManager != null)
                Check(game.GlobalManager);
            foreach (var system in game.Systems)
                Check(system);
        }

        #endregion

        #region Constructors
        internal EntityManager() { }

        /// <param name="seed">
        /// The system seed: the key of this system's node under the game root. -1 means none was given, and the node is
        /// keyed by the manager's creation ordinal instead. Ignored for the global manager, which hangs off the root itself.
        /// </param>
        internal void Initialize(Game game, int seed = -1, bool postLoad = false)
        {
            if (!postLoad)
            {
                ulong root = SeedTree.Root(game.Settings?.MasterSeed ?? 0);
                if (ReferenceEquals(this, game.GlobalManager))
                    _seed = SeedTree.Derive(root, "global", 0);
                else if (seed != -1)
                    _seed = SeedTree.Derive(root, "system", seed);
                else
                    _seed = SeedTree.Derive(root, "system-ordinal", game.GlobalManagerDictionary.Count);

                RNG = new Pcg32Random(SeedTree.Derive(_seed, "generation", 0));
            }
            else
            {
                if (_restoredRngState is { Length: 2 })
                    RNG = Pcg32Random.FromState(_restoredRngState[0], _restoredRngState[1]);
                else if (_seed == 0)
                {
                    // Old save: no seed-tree node and no PCG state. Replay is not guaranteed until the game is saved again.
                    // A manager can appear twice in GlobalManagerDictionary (two keys, same instance); the second
                    // Initialize must not treat the already-migrated node as a broken new-format save.
                    ulong root = SeedTree.Root(game.Settings?.MasterSeed ?? 0);
                    if (ReferenceEquals(this, game.GlobalManager))
                        _seed = SeedTree.Derive(root, "global", 0);
                    else if (_rngSeed != -1)
                        _seed = SeedTree.Derive(root, "system", _rngSeed);
                    else
                    {
                        int ordinal = 0;
                        foreach (var other in game.GlobalManagerDictionary.Values)
                        {
                            if (!ReferenceEquals(other, game.GlobalManager) && other._seed != 0)
                                ordinal++;
                        }
                        _seed = SeedTree.Derive(root, "system-ordinal", ordinal);
                    }
                    RNG = new Pcg32Random(SeedTree.Derive(_seed, "runtime", 0));
                }
                else if (RNG is Pcg32Random)
                {
                    // Already migrated earlier in this load (same manager, second dictionary key).
                }
                else
                    throw new UnsupportedSaveException(
                        "This save is missing the random-number state for a system and cannot be loaded.");
            }

            SelfInitialize(game, postLoad);

            SetEntities();
            InitializeManagerSubPulse(game, postLoad);


            SetEntities();
        }

        /// <summary>A GUID-format id that is a pure function of the game seed, the manager's seed node and a salt (first 16 bytes of a SHA-256).</summary>
        internal static string DerivedManagerId(int masterSeed, ulong managerSeed, int salt = 0)
        {
            var hash = System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes($"pulsar4x-manager:{masterSeed}:{managerSeed}:{salt}"));
            return new Guid(hash.AsSpan(0, 16)).ToString();
        }

        private void InitializeManagerSubPulse(Game game, bool postLoad = false)
        {
            if (postLoad)
            {
                ManagerSubpulses.PostLoadInit(this);
                return;
            }
            ManagerSubpulses ??= new ManagerSubPulse();
            ManagerSubpulses.Initialize(this, game.ProcessorManager);
        }

        internal void SetEntities()
        {
            // Make sure all the entities have the manager set
            foreach (var (id, entity) in _entities)
            {
                entity.Manager = this;
            }

            // Make sure the owning entity is set on all datablobs
            foreach (var (type, blobDict) in _datablobStores)
            {
                foreach (var (id, blob) in blobDict)
                {
                    blob.OwningEntity = _entities[id];
                }
            }
        }

        private void SelfInitialize(Game game, bool postLoad)
        {
            Game = game;

            if (ManagerID.IsNullOrEmpty())
            {
                // A new manager's id comes from the game seed and its own seed, so the same game seed gives the same
                // system ids (code that orders systems by id then gives the same order). A load keeps its saved ids.
                if (postLoad)
                {
                    ManagerID = Guid.NewGuid().ToString();
                }
                else
                {
                    int masterSeed = game.Settings?.MasterSeed ?? 0;
                    int salt = 0;
                    ManagerID = DerivedManagerId(masterSeed, _seed, salt);
                    // Two systems made with the same explicit seed must still get different ids.
                    while (game.GlobalManagerDictionary.ContainsKey(ManagerID))
                        ManagerID = DerivedManagerId(masterSeed, _seed, ++salt);
                }
            }

            if (!game.GlobalManagerDictionary.ContainsKey(ManagerID))
            {
                game.GlobalManagerDictionary.Add(ManagerID, this);
            }
        }

        #endregion

        #region Entity Management Functions

        /// <summary>
        /// Raises a message to the subscribers without waiting for them. These callers used to be
        /// <c>async void</c>, which hands any exception to the thread pool and ends the process, and
        /// also moved a throw from the entity code itself off the calling thread, so the sim step's
        /// fault catch never saw it. A handler that fails before its first await rethrows here, on
        /// the caller. One that fails later is recorded as the engine's last fault.
        /// </summary>
        private void PublishObserved(Message message)
        {
            // A manager not yet initialized into a game has nobody listening.
            if (Game == null)
                return;
            Task task = Game.Messages.Publish(message);
            if (task.IsCompletedSuccessfully)
                return;
            if (task.IsFaulted)
                ExceptionDispatchInfo.Capture(task.Exception!.GetBaseException()).Throw();

            var game = Game;
            task.ContinueWith(
                t => game.TimePulse.NoteBackgroundFault(t.Exception!.GetBaseException()),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        public void AddEntity(Entity entity, IEnumerable<BaseDataBlob>? dataBlobs = null)
        {
            // An entity made outside any scope takes its id from this manager's game.
            if (Game != null)
                entity.TakeIdFrom(Game);
            if (_entities.ContainsKey(entity.Id))
                throw new ArgumentException($"Entity with ID {entity.Id} already exists");
            // An id used by another entity anywhere in this game is a duplicate too (two id counters out of step). The
            // scan of the other systems runs only on the main thread: while systems run in parallel their stores change.
            if (Game != null && Current == null && Game.GlobalManager != null
                && Game.GlobalManager.TryGetGlobalEntityById(entity.Id, out var holder) && !ReferenceEquals(holder, entity))
                throw new ArgumentException($"Entity with ID {entity.Id} already exists in {holder.Manager?.ManagerID}");

            entity.Manager = this;

            // Add the entity
            _entities[entity.Id] = entity;
            ForgetAllEntitiesWithBlob();

            // Add any specified datablobs
            if (dataBlobs != null)
            {
                foreach (var blob in dataBlobs)
                {
                    SetDataBlob(entity.Id, blob);
                }
            }

            if (!entity.AreAllDependenciesPresent())
                throw new InvalidOperationException("This entity does not have all of the required DataBlob dependencies.");

            entity.IsValid = true;

            // Invoke the OnEntityAdded event for derived classes to handle
            OnEntityAdded(entity);

            // Update listeners
            PublishObserved(
                Message.Create(
                    MessageTypes.EntityAdded,
                    entity.Id,
                    ManagerID
                ));
        }

        public Entity CreateAndAddEntity(ProtoEntity protoEntity)
        {
            var entity = Entity.Create();
            AddEntity(entity, protoEntity.DataBlobs);

            return entity;
        }

        public void Transfer(Entity entity)
        {
            // Don't allow an entity to transer to the manager it's already in
            if(entity.Manager == this) return;

            var dataBlobs = new List<BaseDataBlob>();
            if(entity.Manager != null)
            {
                // Before its blobs are read: what it tows, or is towed by, stays behind.
                Pulsar4X.Towing.Tow.Release(entity, entity.StarSysDateTime);
                dataBlobs = entity.Manager.GetAllDataBlobsForEntity(entity.Id);
                entity.Manager.TagEntityForRemoval(entity);
            }

            // Coming back to a system that still holds this entity as a transferred ghost (it left, and that system's
            // removal pass has not run since, for example because the clock paused on the jump exit): drop the ghost
            // first, or the id is refused as already there.
            if (_entities.TryGetValue(entity.Id, out var ghost) && ReferenceEquals(ghost, entity)
                && _entitiesTaggedForRemoval.Contains(entity))
            {
                RemoveTransferredGhost(entity);
                _entitiesTaggedForRemoval.Remove(entity);
            }

            AddEntity(entity, dataBlobs);
        }

        /// <summary>
        /// Drops every entity this manager has handed to another manager and still holds until its next removal pass.
        /// The tagged list is not saved, so a save written before that pass would otherwise hold the entity in both
        /// systems, and loading it fails in <see cref="SetEntities"/>. Entities tagged because they were destroyed stay
        /// tagged: their removal has side effects that belong to the next pulse.
        /// </summary>
        internal void DropTransferredGhosts()
        {
            if (_entitiesTaggedForRemoval.Count == 0) return;
            foreach (var entity in _entitiesTaggedForRemoval.ToList())
            {
                if (entity.Manager != null && entity.Manager != this && _entities.ContainsKey(entity.Id))
                {
                    RemoveTransferredGhost(entity);
                    _entitiesTaggedForRemoval.Remove(entity);
                }
            }
        }

        /// <summary>
        /// Takes a transferred entity out of this manager's stores, as the removal pass does for it: the blob objects are
        /// the ones the new manager uses, so they are not told they were removed.
        /// </summary>
        void RemoveTransferredGhost(Entity entity)
        {
            foreach (var dataStore in _datablobStores.Values)
                dataStore.Remove(entity.Id);

            if (Game != null)
            {
                foreach (var value in _factionSensorContacts.Values)
                    value.EntityGone(this, entity, true);
            }

            if (entity.FactionOwnerID == Game.NeutralFactionId)
            {
                foreach (var factionContactList in _factionNeutralContacts.Values)
                    factionContactList.Remove(entity.Id);
            }

            ForgetAllEntitiesWithBlob();
            _entities.Remove(entity.Id);
        }

        /// <summary>The ids this manager's stores hold, including transferred ghosts not yet swept.</summary>
        internal List<int> HeldEntityIds() => _entities.Keys.ToList();

        /// <summary>
        /// Load repair for saves written before transferred ghosts were dropped on save: the same entity is held by more
        /// than one manager. Keeps it in the manager it moved to and drops the ghosts, so <see cref="SetEntities"/> does
        /// not walk a blob whose parent is in a system not yet attached.
        /// </summary>
        internal void DropLoadedGhost(Entity entity) => RemoveTransferredGhost(entity);

        /// <summary>
        /// Invoked when an entity is added.
        /// </summary>
        /// <remarks>Override in a derived class to handle the entity-added event.</remarks>
        /// <param name="entity">The entity that was added.</param>
        protected virtual void OnEntityAdded(Entity entity)
        {}

        /// <summary>
        /// Invoked after all entities tagged for removal have been removed.
        /// </summary>
        /// <remarks>Override to add custom behavior when the removal pass runs.</remarks>
        /// <param name="removedEntities">The number of entities that were removed.</param>
        protected virtual void OnAfterEntityRemovalPass(int removedEntities)
        {}

        /// <summary>
        /// Verifies that the supplied entity is valid in this manager.
        /// </summary>
        /// <returns>True is the entity is considered valid.</returns>
        internal bool IsValidEntity([CanBeNull] Entity entity)
        {
            return entity != null && _entities.ContainsKey(entity.Id);
        }

        private bool IsValidID(int entityID)
        {
            return _entities.ContainsKey(entityID);
        }

        internal void TagEntityForRemoval(Entity entity)
        {
            //check we've not already tagged this.
            if (!_entitiesTaggedForRemoval.Contains(entity))
            {
                //do we really need to check this?
                //if so, do we really need to throw an exception?
                if (!IsValidEntity(entity))
                {
                    throw new ArgumentException("Provided Entity is not valid in this manager.");
                }
                // While it can still say where it is: a hull in tow is left on its tug's path.
                Pulsar4X.Towing.Tow.Release(entity, entity.StarSysDateTime);
                entity.IsValid = false;
                ManagerSubpulses.RemoveEntity(entity);
                _entitiesTaggedForRemoval.Add(entity);
                PublishObserved(
                    Message.Create(
                        MessageTypes.EntityRemoved,
                        entity.Id,
                        ManagerID
                    ));
            }
        }

        /// <summary>
        /// This should happen at the beginning of a managers time pulse,
        /// eg entites get removed at the start of the next pulse.
        /// </summary>
        internal void RemoveTaggedEntitys()
        {
            foreach (var entity in _entitiesTaggedForRemoval)
            {
                // If the entity was transferred to another manager via Transfer(),
                // its Manager now points to the new manager. The datablob objects in
                // our stores are the SAME objects now used by the new manager, so we
                // must NOT call OnRemovedFromEntity() on them (that would destroy
                // their tree hierarchy - PositionDB parent, FleetDB children, etc.).
                bool wasTransferred = entity.Manager != null && entity.Manager != this;

                foreach (var dataStore in _datablobStores.Values)
                {
                    if(!wasTransferred && dataStore.TryGetValue(entity.Id, out var value))
                    {
                        value.OnRemovedFromEntity();
                    }

                    dataStore.Remove(entity.Id);
                }

                foreach (var value in _factionSensorContacts.Values)
                {
                    value.EntityGone(this, entity, wasTransferred);
                }

                if(entity.FactionOwnerID == Game.NeutralFactionId)
                {
                    foreach(var factionContactList in _factionNeutralContacts.Values)
                    {
                        factionContactList.Remove(entity.Id);
                    }
                }

                //actualy remove it from the manager here.
                ForgetAllEntitiesWithBlob();
                if (!_entities.Remove(entity.Id))
                {
                    throw new KeyNotFoundException($"Entity with ID {entity.Id} not found in manager.");
                }

            }
            int removedEntities = _entitiesTaggedForRemoval.Count;
            _entitiesTaggedForRemoval.Clear();

            OnAfterEntityRemovalPass(removedEntities);
        }

        public bool HasFactionEntities()
        {
            foreach (var (id, entity) in _entities)
            {
                if (entity.FactionOwnerID != Game.NeutralFactionId && entity.FactionOwnerID != 0)
                    return true;
            }
            return false;
        }

        public List<BaseDataBlob> GetAllDataBlobsForEntity(int entityID)
        {
            var dataBlobs = new List<BaseDataBlob>();
            foreach(var storeEntry in _datablobStores)
            {
                if(storeEntry.Value.TryGetValue(entityID, out var value))
                {
                    dataBlobs.Add(value);
                }
            }

            return dataBlobs;
        }

        public List<Type> GetAllDataBlobTypesForEntity(int entityId)
        {
            var list = new List<Type>();
            foreach(var storeEntry in _datablobStores)
            {
                if(storeEntry.Value.ContainsKey(entityId))
                {
                    list.Add(storeEntry.Key);
                }
            }

            return list;
        }

        public List<T> GetAllDataBlobsOfType<T>() where T : BaseDataBlob
        {
            Type blobType = typeof(T);

            // Check if there are datablobs of the specified type
            if (TryGetStore(blobType, out var blobStore))
            {
                // Convert the SafeDictionary values to a list of the desired type
                return blobStore.Values.Cast<T>().ToList();
            }

            return new List<T>();  // Return an empty list if no datablobs of the specified type exist
        }

        internal bool HasDataBlob<T>(int entityID) where T: BaseDataBlob
        {
            Type blobType = typeof(T);
            if (TryGetStore(blobType, out var dataStore))
            {
                return dataStore.ContainsKey(entityID);
            }

            return false;
        }

        internal bool HasDataBlob(int entityID, Type type)
        {
            if(TryGetStore(type, out var dataStore))
            {
                return dataStore.ContainsKey(entityID);
            }

            return false;
        }

        internal bool TryGetDataBlob(int entityID, Type blobType, [NotNullWhen(true)] out object? value)
        {
            if(TryGetStore(blobType, out var dataStore))
            {
                if(dataStore.TryGetValue(entityID, out var dataBlob))
                {
                    value = dataBlob;
                    return true;
                }
                value = null;
                return false;
            }

            value = null;
            return false;
        }

        internal bool TryGetDataBlob<T>(int entityID, [NotNullWhen(true)] out T? value) where T : BaseDataBlob
        {
            Type blobType = typeof(T);
            if (TryGetDataBlob(entityID, blobType, out object? objValue))
            {
                value = objValue as T;
                return value != null;
            }
            value = null;
            return false;
        }

        internal void SetDataBlob<T>(int entityId, T dataBlob, bool updateListeners = true) where T : BaseDataBlob
        {
            ArgumentNullException.ThrowIfNull(dataBlob);

            if(!_entities.TryGetValue(entityId, out Entity? entity))
                throw new ArgumentException("Entity ID does not exist");

            Type type = dataBlob.GetType();
            if(!_datablobStores.TryGetValue(type, out var dataStore))
            {
                dataStore = new SafeDictionary<int, BaseDataBlob>();
                lock (_datablobStores)
                {
                    // Another thread may have added this type's store meanwhile: use that one.
                    if (_datablobStores.TryGetValue(type, out var existing))
                        dataStore = existing;
                    else
                    {
                        _datablobStores[type] = dataStore;
                        _storeLookup = null;
                    }
                }
            }

            dataStore[entityId] = dataBlob;
            ForgetEntitiesWithBlob(type);
            dataBlob.OwningEntity = entity;
            dataBlob.OnSetToEntity();
            ManagerSubpulses.AddSystemInterupt(dataBlob);

            if(updateListeners)
            {
                var message = Message.Create(
                        MessageTypes.DBAdded,
                        entityId,
                        ManagerID,
                        null,
                        dataBlob);

                PublishObserved(message);
            }
        }

        public void RemoveDatablob<T>(int entityId) where T : BaseDataBlob
        {
            var type = typeof(T);
            if(_datablobStores.TryGetValue(type, out var dataStore))
            {
                var blob = dataStore[entityId];
                blob.OnRemovedFromEntity();
                blob.OwningEntity = null;
                _datablobStores[type].Remove(entityId);
                ForgetEntitiesWithBlob(type);

                var message = Message.Create(
                        MessageTypes.DBRemoved,
                        entityId,
                        ManagerID,
                        null,
                        blob);

                PublishObserved(message);
            }
        }

        #endregion

        #region Public API Functions

        /// <summary>
        /// Don't assume entites are not null
        /// </summary>
        /// <returns></returns>
        public List<Entity> GetAllEntites()
        {
            return new List<Entity>(_entities.Values);
        }

        /// <summary>
        /// Returns a list of entities that have datablob type T.
        /// <para></para>
        /// Returns a blank list if no entities have that datablob.
        /// <para></para>
        /// DO NOT ASSUME THE ORDER OF THE RETURNED LIST!
        /// </summary>
        /// <exception cref="KeyNotFoundException">Thrown when T is not derived from BaseDataBlob.</exception>
        [NotNull]
        public List<Entity> GetAllEntitiesWithDataBlob<T>(AuthenticationToken authToken) where T : BaseDataBlob
        {
            List<Entity> allEntities = GetAllEntitiesWithDataBlob<T>();
            var authorizedEntities = new List<Entity>();

            foreach (Entity entity in allEntities)
            {
                if (AccessControl.IsAuthorized(Game, authToken, entity))
                {
                    authorizedEntities.Add(entity);
                }
            }

            return authorizedEntities;
        }

        /// <summary>
        /// Returns a list of entities that have datablob type T.
        /// <para></para>
        /// Returns a blank list if no entities have that datablob.
        /// <para></para>
        /// DO NOT ASSUME THE ORDER OF THE RETURNED LIST!
        /// </summary>
        [NotNull]
        public List<Entity> GetAllEntitiesWithDataBlob<T>() where T : BaseDataBlob
        {
            var type = typeof(T);
            if(!TryGetStore(type, out var blobStore))
                return new List<Entity>();

            long entitiesStamp, typeStamp;
            lock (_withBlobLock)
            {
                if (_withBlobIndex != null && _withBlobIndex.TryGetValue(type, out var known))
                    return new List<Entity>(known);
                entitiesStamp = _entitiesStamp;
                typeStamp = _withBlobStamps?.GetValueOrDefault(type) ?? 0;
            }

            // The full scan, once per change: the entity dictionary's order, filtered by the type's store (its key
            // collection answers without taking the store's lock per entity).
            var keys = blobStore.Keys;
            var found = _entities.Values.Where(e => keys.Contains(e.Id)).ToArray();

            lock (_withBlobLock)
            {
                if (entitiesStamp == _entitiesStamp && typeStamp == (_withBlobStamps?.GetValueOrDefault(type) ?? 0))
                    (_withBlobIndex ??= new())[type] = found;
            }
            return new List<Entity>(found);
        }

        /// <summary>The full scan <see cref="GetAllEntitiesWithDataBlob{T}()"/> did before its index (tests compare the two).</summary>
        internal List<Entity> ScanEntitiesWithDataBlob<T>() where T : BaseDataBlob
        {
            if(_datablobStores.TryGetValue(typeof(T), out var blobStore))
                return _entities.Values.Where(e => blobStore.ContainsKey(e.Id)).ToList();
            return new List<Entity>();
        }

        /// <summary>
        /// Returns a list of entities that contain all dataBlobs defined by the dataBlobMask.
        /// <para></para>
        /// Returns a blank list if no entities have all needed DataBlobs
        /// <para></para>
        /// DO NOT ASSUME THE ORDER OF THE RETURNED LIST!
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when dataBlobMask is null.</exception>
        /// <exception cref="ArgumentException">Thrown when passed a malformed (incorrect length) dataBlobMask.</exception>
        [NotNull]
        public List<Entity> GetAllEntitiesWithDataBlobs(AuthenticationToken authToken, [NotNull] IEnumerable<Type> datablobTypes)
        {
            List<Entity> allEntities = GetAllEntitiesWithDataBlobs(datablobTypes);
            var authorizedEntities = new List<Entity>();

            foreach (Entity entity in allEntities)
            {
                if (AccessControl.IsAuthorized(Game, authToken, entity))
                {
                    authorizedEntities.Add(entity);
                }
            }

            return authorizedEntities;
        }

        public List<Entity> GetAllEntitiesWithDataBlobs(IEnumerable<Type> datablobTypes)
        {
            var matchingEntities = new List<Entity>();

            foreach (var entity in _entities.Values)
            {
                bool hasAllBlobs = true;

                foreach (var blobType in datablobTypes)
                {
                    if (!_datablobStores.TryGetValue(blobType, out var blobStore) || !blobStore.ContainsKey(entity.Id))
                    {
                        hasAllBlobs = false;
                        break;
                    }
                }

                if (hasAllBlobs)
                {
                    matchingEntities.Add(entity);
                }
            }

            return matchingEntities;
        }

        /// <summary>
        /// Gets the associated entity of the specified ID. Checks only this EntityManager.
        /// <para></para>
        /// Does not throw exceptions.
        /// </summary>
        /// <returns>True if entityID exists in this manager.</returns>
        [PublicAPI]
        public bool TryGetEntityById(int entityId, out Entity entity)
        {
            if(_entities.TryGetValue(entityId, out entity))
            {
                return true;
            }
            entity = Entity.InvalidEntity;
            return false;
        }

        public Entity GetFirstEntityWithDataBlob<T>() where T : BaseDataBlob
        {
            var type = typeof(T);
            return _entities[_datablobStores[type].Keys.First()];
        }

        /// <summary>True when <paramref name="factionId"/> has a sensor contact on <paramref name="entityId"/> here. Unlike <see cref="GetSensorContacts"/>, adds nothing.</summary>
        internal bool HasSensorContact(int factionId, int entityId)
            => _factionSensorContacts.TryGetValue(factionId, out var contacts) && contacts.SensorContactExists(entityId);

        public SystemSensorContacts GetSensorContacts(int factionId)
        {
            if (!_factionSensorContacts.ContainsKey(factionId))
            {
                _factionSensorContacts.Add(factionId, new SystemSensorContacts(Game.Factions[factionId]));
            }

            return _factionSensorContacts[factionId];
        }

        /// <summary><paramref name="factionId"/>'s contacts here, or null when it has none. Unlike <see cref="GetSensorContacts"/>, adds nothing.</summary>
        internal SystemSensorContacts? FindSensorContacts(int factionId) => _factionSensorContacts.GetValueOrDefault(factionId);

        internal List<SystemSensorContacts> AllSensorContacts() => _factionSensorContacts.Values.ToList();

        /// <summary>
        /// The live contact on <paramref name="entityId"/> that another faction shares with <paramref name="factionId"/>
        /// (<see cref="FactionGrants.Sensors"/>), the most recently detected, or null. It shows the entity and no more:
        /// <see cref="HasSensorContact"/>, which targeting asks, stays false.
        /// </summary>
        internal SensorContact? FindSharedContact(int factionId, int entityId)
        {
            SensorContact? best = null;
            foreach (var (holder, contacts) in _factionSensorContacts)
            {
                if (holder == factionId || !contacts.TryGetSensorContact(entityId, out var contact) || contact?.SensorInfo == null
                    || !FactionStanceRules.Granted(Game, holder, factionId, FactionGrants.Sensors))
                    continue;
                if (best == null || contact.SensorInfo.LastDetection > best.SensorInfo.LastDetection)
                    best = contact;
            }
            return best;
        }

        /// <summary>The most recently seen ghost of <paramref name="entityId"/> here, <paramref name="factionId"/>'s own or shared with it, or null.</summary>
        internal GhostContact? FindGhost(int factionId, int entityId)
            => GhostsShownTo(factionId).Find(ghost => ghost.EntityId == entityId);

        /// <summary>The ghosts here <paramref name="factionId"/> holds or is shown by a <see cref="FactionGrants.Sensors"/> grant: one each ship, the most recently seen. Not its own ships'.</summary>
        internal List<GhostContact> GhostsShownTo(int factionId)
        {
            var newest = new Dictionary<int, GhostContact>();
            foreach (var (holder, contacts) in _factionSensorContacts)
            {
                if (holder != factionId && !FactionStanceRules.Granted(Game, holder, factionId, FactionGrants.Sensors))
                    continue;
                foreach (var ghost in contacts.GetGhosts())
                    if (ghost.OwnerFactionId != factionId && (!newest.TryGetValue(ghost.EntityId, out var other) || ghost.LastDetection > other.LastDetection))
                        newest[ghost.EntityId] = ghost;
            }
            return newest.Values.ToList();
        }

        /// <summary>The faction's map has something to draw for <paramref name="entityId"/>: the entity itself, or a ghost of it.</summary>
        internal bool IsShownTo(int factionId, int entityId)
            => (TryGetEntityById(entityId, out var entity) && entity.IsValid && IsEntityVisibleToFaction(entity, factionId))
               || FindGhost(factionId, entityId) != null;

        public void HideNeutralEntityFromFaction(int factionId, int entityId)
        {
            SetupDefaultNeutralEntitiesForFaction(factionId);

            _factionNeutralContacts[factionId].Remove(entityId);

            PublishObserved(
                Message.Create(
                    MessageTypes.EntityHidden,
                    entityId,
                    ManagerID,
                    factionId));
        }

        public void ShowNeutralEntityToFaction(int factionId, int entityId)
        {
            SetupDefaultNeutralEntitiesForFaction(factionId);

            _factionNeutralContacts[factionId].Add(entityId);

            PublishObserved(
                Message.Create(
                    MessageTypes.EntityRevealed,
                    entityId,
                    ManagerID,
                    factionId));
        }

        public void SetupDefaultNeutralEntitiesForFaction(int factionId)
        {
            if(!_factionNeutralContacts.ContainsKey(factionId))
            {
                _factionNeutralContacts[factionId] = new List<int>();
                var defaultVisible = GetAllEntitiesWithDataBlob<VisibleByDefaultDB>();
                foreach(var entity in defaultVisible)
                {
                    _factionNeutralContacts[factionId].Add(entity.Id);
                }
            }
        }

        /// <summary>
        /// Gets the Entity with the specified Id from any EntityManager
        /// in the game. This can be much slower than looking up the
        /// Entity directly from the EntityManger that contains the Entity.
        /// </summary>
        /// <param name="entityId">The Id of the Entity to retrieve.</param>
        /// <returns>The Entity if one exists, InvalidEntity if it doesn't exist.</returns>
        public Entity GetGlobalEntityById(int entityId)
        {
            Entity entity = Entity.InvalidEntity;

            if(Game.GlobalManager.TryGetEntityById(entityId, out entity))
            {
                return entity;
            }

            foreach(var manager in Game.Systems)
            {
                if(manager.TryGetEntityById(entityId, out entity))
                {
                    return entity;
                }
            }

            return Entity.InvalidEntity;
        }

        public bool TryGetGlobalEntityById(int entityId, out Entity entity)
        {
            if(Game.GlobalManager.TryGetEntityById(entityId, out entity))
            {
                return true;
            }

            foreach(var manager in Game.Systems)
            {
                if(manager.TryGetEntityById(entityId, out entity))
                {
                    return true;
                }
            }

            entity = Entity.InvalidEntity;
            return false;
        }

        public List<Entity> GetFilteredEntities(EntityFilter entityFilter, int factionId)
        {
            return GetFilteredEntities(entityFilter, factionId, null, FilterLogic.And);
        }

        public List<Entity> GetFilteredEntities(EntityFilter entityFilter, int factionId, FilterEntities filter)
        {
            return GetFilteredEntities(entityFilter, factionId, null, FilterLogic.And, filter);
        }

        public List<Entity> GetFilteredEntities(EntityFilter entityFilter, int factionId, Type? datablobFilter = null)
        {
            return GetFilteredEntities(entityFilter, factionId, datablobFilter == null ? null : new List<Type>() { datablobFilter });
        }

        public List<Entity> GetFilteredEntities(EntityFilter entityFilter, int factionId, List<Type>? datablobFilter = null, FilterLogic filterLogic = FilterLogic.And, FilterEntities? filter = null)
        {
            if(factionId == Game.GameMasterFaction.Id) return _entities.Values.ToList();

            return _entities.Values.Where(entity =>
                PassesRelationFilter(entity, entityFilter, factionId) &&
                (datablobFilter == null || datablobFilter.Count == 0 || EvaluateDataBlobs(entity, datablobFilter, filterLogic)) &&
                (filter == null || filter(entity)))
                .ToList();
        }

        /// <summary>Whether the faction can see this entity, under the same rules as
        /// <see cref="GetFilteredEntities(EntityFilter, int)"/> with all filters set.</summary>
        public bool IsEntityVisibleToFaction(Entity entity, int factionId)
        {
            if (factionId == Game.GameMasterFaction.Id) return true;

            const EntityFilter all = EntityFilter.Friendly | EntityFilter.Neutral | EntityFilter.Hostile;
            return PassesRelationFilter(entity, all, factionId);
        }

        /// <summary>
        /// Owned entities match Friendly. Unowned neutrals match Neutral. Every other owner matches
        /// Hostile when a sensor contact exists, or when that owner has granted this viewer ship
        /// positions or colony trade. The grant does not rename Friendly.
        /// </summary>
        private bool PassesRelationFilter(Entity entity, EntityFilter entityFilter, int factionId)
        {
            if (entityFilter.HasFlag(EntityFilter.Friendly) && entity.FactionOwnerID == factionId)
                return true;
            if (entityFilter.HasFlag(EntityFilter.Neutral)
                && entity.FactionOwnerID == Game.NeutralFactionId
                && EvaluateNeutralEntity(entity, factionId))
                return true;
            if (entityFilter.HasFlag(EntityFilter.Hostile)
                && entity.FactionOwnerID != factionId
                && entity.FactionOwnerID != Game.NeutralFactionId
                && (EvaluateSensorContact(entity, factionId) || GrantedByOwner(entity, factionId) || ShotVisible(entity, factionId)))
                return true;
            return false;
        }

        /// <summary>
        /// Kinetic salvos and beams have no sensor profile, so they never become sensor contacts. A faction sees one
        /// when it is aimed at one of the faction's own entities, or when the faction sees whoever fired it (its own,
        /// a sensor contact, or granted positions). Missiles are not covered: a faction sees a missile only through
        /// a sensor contact on it (<see cref="Pulsar4X.Sensors.MissileContacts"/>), like any other entity.
        /// </summary>
        public bool ShotVisible(Entity entity, int factionId)
        {
            int firedBy, targetId;
            if (entity.TryGetDataBlob<Pulsar4X.Weapons.KineticSalvoDB>(out var salvo))
            {
                firedBy = salvo.FiredBy;
                targetId = salvo.TargetEntity?.Id ?? -1;
            }
            else if (entity.TryGetDataBlob<Pulsar4X.Weapons.BeamInfoDB>(out var beam))
            {
                firedBy = beam.FiredBy;
                targetId = beam.TargetEntity?.Id ?? -1;
            }
            else
                return false;

            if (targetId >= 0 && TryGetEntityById(targetId, out var target) && target.FactionOwnerID == factionId)
                return true;
            if (firedBy < 0 || !TryGetEntityById(firedBy, out var firer) || !firer.IsValid)
                return false;
            if (firer.FactionOwnerID == factionId)
                return true;
            return firer.FactionOwnerID != Game.NeutralFactionId
                && (EvaluateSensorContact(firer, factionId) || GrantedByOwner(firer, factionId));
        }

        /// <summary>
        /// Tells <paramref name="factionId"/>'s clients that it gained (<see cref="MessageTypes.EntityRevealed"/>) or lost
        /// (<see cref="MessageTypes.EntityHidden"/>) its contact on <paramref name="entityId"/>, so the map adds or drops it
        /// at once. The factions it shares its contacts with are told as well.
        /// </summary>
        internal void PublishContactChange(int factionId, int entityId, bool gained)
        {
            PublishObserved(Message.Create(gained ? MessageTypes.EntityRevealed : MessageTypes.EntityHidden, entityId, ManagerID, factionId));
            if (!Game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return;
            foreach (var (receiver, grants) in info.Grants)
                if (grants.HasFlag(FactionGrants.Sensors))
                    PublishObserved(Message.Create(IsShownTo(receiver, entityId) ? MessageTypes.EntityRevealed : MessageTypes.EntityHidden,
                        entityId, ManagerID, receiver));
        }

        /// <summary>The owner has opened this ship or colony to the viewer. One direction is enough.</summary>
        internal bool GrantedByOwner(Entity entity, int viewerFactionId)
        {
            if (Game == null)
                return false;
            int owner = entity.FactionOwnerID;
            if (entity.HasDataBlob<ShipInfoDB>()
                && FactionStanceRules.Granted(Game, owner, viewerFactionId, FactionGrants.Positions))
                return true;
            if (entity.HasDataBlob<ColonyInfoDB>()
                && FactionStanceRules.Granted(Game, owner, viewerFactionId, FactionGrants.Trade))
                return true;
            return false;
        }

        private bool EvaluateNeutralEntity(Entity entity, int factionId)
        {
            return (_factionNeutralContacts.ContainsKey(factionId) && _factionNeutralContacts[factionId].Contains(entity.Id)) ||
                EvaluateSensorContact(entity, factionId);
        }

        private bool EvaluateDataBlobs(Entity entity, List<Type> dataTypes, FilterLogic logic)
        {
            var results = dataTypes.Select(type => entity.HasDataBlob(type)).ToList();

            return logic == FilterLogic.And ? results.All(x => x) : results.Any(x => x);
        }

        private bool EvaluateSensorContact(Entity entity, int factionId)
        {
            return HasSensorContact(factionId, entity.Id) || FindSharedContact(factionId, entity.Id) != null;
        }

        private bool AreAllDataBlobDependenciesPresent(Type type, int entityId, HashSet<Type> visitedTypes, int depth)
        {
            // We don't want to check this on the intial type that is passed in
            if(depth > 0)
            {
                if(visitedTypes.Contains(type))
                    return true;

                if(!_datablobStores.ContainsKey(type) || !_datablobStores[type].ContainsKey(entityId))
                    return false;

                visitedTypes.Add(type);
            }

            // Get the dependencies for the current type.
            var method = type.GetMethod("GetDependencies", BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (method == null)
                return true;
                //throw new InvalidOperationException($"{type.Name} does not implement the GetDependencies method.");

            var dependencies = method.Invoke(null, null) as List<Type>;

            if (dependencies == null)
                return true; // No dependencies.

            // Check each dependency.
            foreach (var dependency in dependencies)
            {
                // Recursively ensure dependencies of the dependency.
                if (!AreAllDataBlobDependenciesPresent(dependency, entityId, visitedTypes, depth + 1))
                    return false;
            }

            return true;
        }

        #endregion
    }
}