using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Names;

namespace Pulsar4X.Engine;

[DebuggerDisplay("{DebuggerDisplay}")]
public class Entity : IDataBlobContainer, IEquatable<Entity>
{
    // An entity made outside any game's scope has no id yet (see Create).
    const int NoId = int.MinValue;
    int _id;

    public int Id
    {
        get
        {
            // Read before it was added: take one from the game current on this thread now.
            if (_id == NoId)
                _id = EntityIDGenerator.GenerateUniqueID();
            return _id;
        }
        private set => _id = value;
    }

    [JsonIgnore]
    public EntityManager? Manager { get; internal set; }

    [JsonConstructor]
    private Entity(int id)
    {
        Id = id;
    }

    /// <summary>
    /// A new entity. On a system's processing thread, or inside a game's scope (<see cref="Game.EnterScope"/>, a step,
    /// a command, a load), it takes its id now, as it always did. Anywhere else (setup code, tests) it takes its id when
    /// it is added to a manager, from that manager's game, so it can never take an id from another game made on this thread.
    /// </summary>
    public static Entity Create()
    {
        if (!Game.HasScope)
            return new Entity(NoId);
        int entityId = EntityIDGenerator.GenerateUniqueID();
        return new Entity(entityId);
    }

    /// <summary>Gives an entity made outside any scope its id, from <paramref name="game"/>. Called by <see cref="EntityManager.AddEntity"/>.</summary>
    internal void TakeIdFrom(Game game)
    {
        if (_id != NoId)
            return;
        using (game.EnterScope())
            _id = EntityIDGenerator.GenerateUniqueID();
    }

    public static Entity Create(int factionId)
    {
        var entity = Create();
        entity.FactionOwnerID = factionId;
        return entity;
    }

    public static readonly Entity InvalidEntity = new Entity(-1);

    [JsonProperty]
    public bool IsValid { get; internal set; }
    /* Maybe we should do the below, but I'm unsure if IsValid is being checked elswhere for a tag if it's set for removal
    public bool IsValid
    {
        get
        {
            if (Manager == null)
                return false;
            else
                return Manager.IsValidEntity(this);
        }
    }*/

    [Obsolete("Use TryGetDataBlob<T>() instead.")]
    public T GetDataBlob<T>() where T : BaseDataBlob
    {
        return Manager.GetDataBlob<T>(Id);
    }

    [Obsolete("Use TryGetDataBlob<T>() instead.")]
    public BaseDataBlob GetDataBlob(Type type)
    {
        return Manager.GetDataBlob(Id, type);
    }

    public bool HasDataBlob<T>() where T : BaseDataBlob
    {
        return Manager.HasDataBlob<T>(Id);
    }

    public bool HasDataBlob(Type type)
    {
        return Manager.HasDataBlob(Id, type);
    }

    public bool TryGetDataBlob(Type type, [NotNullWhen(true)]out object? value)
    {
        if(Manager.TryGetDataBlob(Id, type, out value))
        {
            return value != null;
        }

        value = null;
        return false;
    }

    public bool TryGetDataBlob<T>([NotNullWhen(true)] out T? value) where T : BaseDataBlob
    {
        if (Manager.TryGetDataBlob<T>(Id, out value))
        {
            return value != null;
        }

        value = null;
        return false;
    }

    public List<BaseDataBlob> GetAllDataBlobs()
    {
        return Manager.GetAllDataBlobsForEntity(Id);
    }

    public void SetDataBlob<T>(T dataBlob) where T : BaseDataBlob
    {
        Manager.SetDataBlob(Id, dataBlob);
    }

    public void RemoveDataBlob<T>() where T : BaseDataBlob
    {
        Manager.RemoveDatablob<T>(Id);
    }

    [JsonIgnore]
    public DateTime StarSysDateTime
    {
        get { return Manager.StarSysDateTime; }
    }

    public int FactionOwnerID { get; set; }

    [JsonIgnore]
    public Entity GetFactionOwner => Manager.Game.Factions[FactionOwnerID];

    public void AddComponent(ComponentInstance componentInstance)
    {
        componentInstance.ParentEntity = this;
        if (!TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        instancesDB.AddComponentInstance(componentInstance);

        foreach (var atbkvp in componentInstance.Design.AttributesByType)
        {
            atbkvp.Value.OnComponentInstallation(this, componentInstance);
        }

        ReCalcProcessor.ReCalcAbilities(this);
    }

    public void AddComponent(ComponentDesign componentDesign, int count = 1)
    {
        for(int i = 0; i < count; i++)
        {
            AddComponent(new ComponentInstance(componentDesign));
        }
    }

    public void AddComponent(List<ComponentInstance> instances)
    {
        foreach(var instance in instances)
        {
            AddComponent(instance);
        }
    }

    public void AddComponent(List<ComponentDesign> designs)
    {
        foreach(var design in designs)
        {
            AddComponent(design);
        }
    }

    public void RemoveComponent(ComponentInstance instance)
    {
        instance.ParentEntity = this;
        if (!TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));

        foreach (var atbkvp in instance.Design.AttributesByType)
        {
            atbkvp.Value.OnComponentUninstallation(this, instance);
        }

        instancesDB.RemoveComponentInstance(instance);

        // Re-sum what depends on the installations (infrastructure, the power grid, max population).
        ReCalcProcessor.ReCalcAbilities(this);
    }

    public void Destroy()
    {
        Manager.TagEntityForRemoval(this);
        //manager does this:
        //Manager = null;
        //FactionOwnerID = -1;
    }

    public bool Equals(Entity? other)
    {
        return other != null
            && this.Id == other.Id
            && this.FactionOwnerID == other.FactionOwnerID
            && this.Manager.ManagerID.Equals(other.Manager.ManagerID);
    }

    [JsonIgnore]
    public string DebuggerDisplay
    {
        get
        {
            var v = $"({Id})";
            if (HasDataBlob<NameDB>())
            {
                if (!TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
                v += " " + nameDB.OwnersName;
            }
            return v;
        }
    }
}
