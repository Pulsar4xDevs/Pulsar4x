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

        [JsonProperty] private int _rngSeed = -1;

        /// <summary>This manager's saved RNG seed: the game seed for the global manager, a draw from the global RNG for a system.</summary>
        internal int RngSeed => _rngSeed;

        public Random RNG;

        // Portrait seeds come from their own counter-based stream (see Portraits), so drawing one never moves RNG.
        [JsonProperty] private int _portraitDraws;

        /// <summary>The next person's portrait seed: a hash of this manager's master seed and a saved counter. Never 0.</summary>
        internal int NextPortraitSeed() => Pulsar4X.People.Portraits.Derive(_rngSeed, System.Threading.Interlocked.Increment(ref _portraitDraws));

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

        #region Constructors
        internal EntityManager() { }

        internal void Initialize(Game game, int seed = -1, bool postLoad = false)
        {
            //init PRNG
            if (!postLoad)
            {
                // A system made without a seed takes one from the game-wide stream. The global manager itself has no stream
                // to draw from yet, so a master seed of -1 is used as it is.
                if (seed == -1 && !ReferenceEquals(this, game.GlobalManager))
                    _rngSeed = game.GlobalManager.RNGNext();
                else
                    _rngSeed = seed;

                // Seeded from _rngSeed, the same value a load uses. This used to be seeded from the argument, so a system made
                // with seed -1 ran on Random(-1) here (the same stream for all of them) and on its drawn seed after a load.
                RNG = new Random(_rngSeed);
            }
            else
                RNG = new Random(_rngSeed);

            SelfInitialize(game, postLoad);

            SetEntities();
            InitializeManagerSubPulse(game, postLoad);


            SetEntities();
        }

        /// <summary>A GUID-format id that is a pure function of the two seeds and a salt (first 16 bytes of a SHA-256).</summary>
        internal static string DerivedManagerId(int masterSeed, int managerSeed, int salt = 0)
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
                    ManagerID = DerivedManagerId(masterSeed, _rngSeed, salt);
                    // Two systems made with the same explicit seed must still get different ids.
                    while (game.GlobalManagerDictionary.ContainsKey(ManagerID))
                        ManagerID = DerivedManagerId(masterSeed, _rngSeed, ++salt);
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
            Task task = MessagePublisher.Instance.Publish(message);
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
            if (_entities.ContainsKey(entity.Id))
                throw new ArgumentException($"Entity with ID {entity.Id} already exists");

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
                dataBlobs = entity.Manager.GetAllDataBlobsForEntity(entity.Id);
                entity.Manager.TagEntityForRemoval(entity);
            }

            AddEntity(entity, dataBlobs);
        }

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
                    value.RemoveContact(entity.Id);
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
            if (_datablobStores.TryGetValue(blobType, out var blobStore))
            {
                // Convert the SafeDictionary values to a list of the desired type
                return blobStore.Values.Cast<T>().ToList();
            }

            return new List<T>();  // Return an empty list if no datablobs of the specified type exist
        }

        [Obsolete("Use TryGetDataBlob<T>() instead.")]
        internal T GetDataBlob<T>(int entityID) where T : BaseDataBlob
        {
            Type blobType = typeof(T);
            if(TryGetDataBlob<T>(entityID, out var dataBlob))
            {
                return dataBlob;
            }

            throw new KeyNotFoundException($"BlobType {blobType} not found in Manager: {ManagerID}");
        }

        [Obsolete("Use TryGetDataBlob<T>() instead.")]
        internal BaseDataBlob GetDataBlob(int entityID, Type type)
        {
            if(TryGetDataBlob(entityID, type, out var dataBlob))
            {
                return (BaseDataBlob)dataBlob;
            }

            throw new KeyNotFoundException($"BlobType {type} not found in Manager: {ManagerID}");
        }

        internal bool HasDataBlob<T>(int entityID) where T: BaseDataBlob
        {
            Type blobType = typeof(T);
            if (_datablobStores.TryGetValue(blobType, out var dataStore))
            {
                return dataStore.ContainsKey(entityID);
            }

            return false;
        }

        internal bool HasDataBlob(int entityID, Type type)
        {
            if(_datablobStores.TryGetValue(type, out var dataStore))
            {
                return dataStore.ContainsKey(entityID);
            }

            return false;
        }

        internal bool TryGetDataBlob(int entityID, Type blobType, [NotNullWhen(true)] out object? value)
        {
            if(_datablobStores.TryGetValue(blobType, out var dataStore))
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
                _datablobStores[type] = dataStore;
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
            if(!_datablobStores.TryGetValue(type, out var blobStore))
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

        public SystemSensorContacts GetSensorContacts(int factionId)
        {
            if (!_factionSensorContacts.ContainsKey(factionId))
            {
                _factionSensorContacts.Add(factionId, new SystemSensorContacts(Game.Factions[factionId]));
            }

            return _factionSensorContacts[factionId];
        }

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
                && (EvaluateSensorContact(entity, factionId) || GrantedByOwner(entity, factionId)))
                return true;
            return false;
        }

        /// <summary>The owner has opened this ship or colony to the viewer. One direction is enough.</summary>
        private bool GrantedByOwner(Entity entity, int viewerFactionId)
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
            return _factionSensorContacts.ContainsKey(factionId) && _factionSensorContacts[factionId].SensorContactExists(entity.Id);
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