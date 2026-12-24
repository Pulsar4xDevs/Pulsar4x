using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Movement;


public class PositionDB : TreeHierarchyDB, IPosition
{
    /// <summary>
    /// Most objects should have a movetype. none should be used in rare occasions eg anomalies/jump points.
    /// A ship that drops out of warp at one of these is parked on it until the next order.
    /// </summary>
    public enum MoveTypes
    {
        None,
        Orbit,
        NewtonSimple,
        NewtonComplex,
        Warp,
    }
    public MoveTypes MoveType { get; internal set; }

    public KeplerElements GetKeplerElements { get; internal set; }

    [JsonIgnore]
    private Vector3 _relativePosition;

    /// <summary>
    /// Position relative to <see cref="TreeHierarchyDB.Parent"/>, in m.
    /// A body on the slow orbit cadence (<see cref="OrbitUpdateSlowDB"/>) is not refreshed every
    /// 5 minutes; its getter solves the orbit for the system's current time instead, so readers
    /// (sensors, map, planners) never see an hour-old cache.
    /// </summary>
    public Vector3 RelativePosition
    {
        get
        {
            var orbit = ExactOrbit;
            if (orbit != null)
                return ExactRelativePosition(orbit);
            return _relativePosition;
        }
        internal set
        {
            var lk = _exactLock;
            if (lk == null)
            {
                _relativePosition = value;
                return;
            }
            lock (lk)
            {
                _relativePosition = value;
                _exactValid = false;
            }
        }
    }

    /// <summary>
    /// Set while the owning body is on the slow orbit cadence. Not saved: the orbit
    /// processor relinks it on its first pass after a load.
    /// </summary>
    [JsonIgnore]
    internal OrbitDB? ExactOrbit { get; private set; }
    [JsonIgnore]
    private DateTime _exactAt;
    [JsonIgnore]
    private bool _exactValid;
    [JsonIgnore]
    private object? _exactLock;

    internal void LinkExactOrbit(OrbitDB orbit)
    {
        _exactLock ??= new object();
        lock (_exactLock)
        {
            ExactOrbit = orbit;
            _exactValid = false;
        }
    }

    internal void UnlinkExactOrbit()
    {
        var lk = _exactLock;
        if (lk == null)
        {
            ExactOrbit = null;
            return;
        }
        lock (lk)
        {
            // Keep the last solved value as the plain cached position.
            ExactOrbit = null;
            _exactValid = false;
        }
    }

    private Vector3 ExactRelativePosition(OrbitDB orbit)
    {
        var owner = _owningEntity_;
        var manager = owner?.Manager;
        // A replaced or removed orbit (OrbitDB.OwningEntity cleared) falls back to the cache.
        if (owner == null || manager == null || orbit.OwningEntity != owner || manager.ManagerSubpulses == null)
            return _relativePosition;
        // The time hotloops and instance processors are working at; StarSysDateTime when idle.
        DateTime at = manager.ManagerSubpulses.NextSafeInterruptTime;
        lock (_exactLock!)
        {
            if (_exactValid && _exactAt == at)
                return _relativePosition;
            // Same maths and fallbacks as the 5-minute pass, flattened to the plane like it.
            if (OrbitProcessor.TryRelativePosition(orbit, at, out var rel, out _))
                _relativePosition = (Vector3)(Vector2)rel;
            _exactAt = at;
            _exactValid = true;
            return _relativePosition;
        }
    }

    [JsonIgnore]
    public Vector2 RelativePosition2
    {
        get { return (Vector2)RelativePosition; }
        set { RelativePosition = (Vector3)value; }
    }
    [JsonIgnore]
    public Vector3 AbsolutePosition
    {
        get
        {
            if ( Parent == null || !Parent.IsValid ) //migth be better than crashing if parent is suddenly not valid. should be handled before this though.
                return RelativePosition;
            else if (Parent == OwningEntity)
                throw new Exception("Infinite loop triggered");
            else
            {
                PositionDB? parentpos = (PositionDB?)ParentDB;
                if(parentpos == this)
                    throw new Exception("Infinite loop triggered");
                return parentpos.AbsolutePosition + RelativePosition;
            }
        }
        internal set
        {
            if (Parent == null)
                RelativePosition = value;
            else
            {
                PositionDB? parentpos = (PositionDB?)ParentDB;
                RelativePosition = value - parentpos.AbsolutePosition;
            }
        }
    }

    [JsonIgnore]
    public Vector2 AbsolutePosition2     {
        get { return (Vector2)AbsolutePosition; }
        set { AbsolutePosition = (Vector3)value; }
    }
    public Vector2 Velocity { get; internal set; }
    public double SGP { get; internal set; }

    [JsonConstructor]
    private PositionDB(): base(null) {}

    /// <summary>
    /// Initialized
    /// .
    /// </summary>
    /// <param name="x">X value.</param>
    /// <param name="y">Y value.</param>
    /// <param name="z">Z value.</param>
    public PositionDB(double x, double y, double z, Entity? parent = null) : base(parent)
    {
        AbsolutePosition = new Vector3(x, y, z);
        SetParent(parent);
        //SystemGuid = systemGuid;
    }

    /// <summary>
    ///
    /// </summary>
    /// <param name="relativePos_m"></param>
    /// <param name="systemGuid"></param>
    /// <param name="parent"></param>
    public PositionDB(Vector3 relativePos, Entity? parent = null) : base(parent)
    {
        SetParent(parent);
        RelativePosition = relativePos;

    }

    public PositionDB(Entity? parent = null) : base(parent)
    {
        Vector3? parentPos = (ParentDB as PositionDB)?.AbsolutePosition;
        AbsolutePosition = parentPos ?? Vector3.Zero;
    }

    public PositionDB(PositionDB positionDB)
        : base(positionDB.Parent)
    {
        RelativePosition = positionDB.RelativePosition;

    }

    public override object Clone()
    {
        return new PositionDB(this);
    }

    //[UsedImplicitly]

    /// <summary>
    /// changes the positions relative to
    /// Can be null.
    /// </summary>
    /// <param name="newParent"></param>
    internal override void SetParent(Entity? newParent)
    {
        if (newParent != null && !newParent.HasDataBlob<PositionDB>())
            throw new Exception("newParent must have a PositionDB");
        var oldParent = ParentDB;


        Vector3 currentAbsolute = this.AbsolutePosition;
        Vector3 newRelative;
        if (newParent == null)
        {
            newRelative = currentAbsolute;
            SGP = double.PositiveInfinity;
        }
        else
        {
            // A parent without mass (a jump point) is still a position frame: the position stays relative to it.
            // Only its SGP is unknown. Storing the absolute position here left ships parented to a jump point one
            // jump-point distance further out.
            if (!newParent.TryGetDataBlob<PositionDB>(out var newParentPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            newRelative = currentAbsolute - newParentPositionDB.AbsolutePosition;
            if (!newParent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB))
            {
                SGP = double.PositiveInfinity;
            }
            else
            {
                var mass = massVolumeDB.MassTotal;
                if(OwningEntity != null)
                {
                    if (!_owningEntity_.TryGetDataBlob<MassVolumeDB>(out var owningEntity_MassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                    mass += owningEntity_MassVolumeDB.MassTotal;
                }
                SGP = GeneralMath.StandardGravitationalParameter(mass);
            }
        }
        base.SetParent(newParent);
        RelativePosition = newRelative;

    }
}

public class MoveStateProcessor : IInstanceProcessor
{
    public void Init(Game game)
    {

    }

    static bool IsUsableRelative(Vector3 r)
    {
        if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Z))
            return false;
        double len = r.Length();
        return len >= 1 && len <= 1e14;
    }

    public static void ProcessForType(List<OrbitDB> orbits, DateTime atDateTime)
    {
        foreach (var orbitDB in orbits)
        {
            if(orbitDB.OwningEntity is not null)
                ProcessForType(orbitDB, atDateTime);
        }
    }

    public static void ProcessForType(List<OrbitDB> orbits, DateTime atDateTime, double[] preCalculatedTrueAnomalies)
    {
        for (int i = 0; i < orbits.Count; i++)
        {
            if(orbits[i].OwningEntity is not null)
                ProcessForType(orbits[i], atDateTime, preCalculatedTrueAnomalies[i]);
        }
    }

    public static void ProcessForType(OrbitDB orbitDB, DateTime atDateTime)
    {
        if(orbitDB.OwningEntity is null)
            return;
        if(!orbitDB.OwningEntity.TryGetDataBlob(out PositionDB? stateDB))
        {
            stateDB = new PositionDB(orbitDB.Parent);
            orbitDB.OwningEntity.SetDataBlob(stateDB);
        }

        stateDB.MoveType = PositionDB.MoveTypes.Orbit;
        // Only update parent if it has changed to avoid expensive SetParent operation
        if (stateDB.Parent != orbitDB.Parent)
            stateDB.SetParent(orbitDB.Parent);
        stateDB.SGP = orbitDB.GravitationalParameter_m3S2;
        stateDB.GetKeplerElements = orbitDB.GetElements();
        stateDB.RelativePosition2 = orbitDB._position; 
        stateDB.Velocity = (Vector2)orbitDB.InstantaneousOrbitalVelocityVector_m(atDateTime);
    }

    public static void ProcessForType(OrbitDB orbitDB, DateTime atDateTime, double preCalculatedTrueAnomaly)
    {
        if(orbitDB.OwningEntity is null)
            return;
        if(!orbitDB.OwningEntity.TryGetDataBlob(out PositionDB? stateDB))
        {
            stateDB = new PositionDB(orbitDB.Parent);
            orbitDB.OwningEntity.SetDataBlob(stateDB);
        }

        stateDB.MoveType = PositionDB.MoveTypes.Orbit;
        // Only update parent if it has changed to avoid expensive SetParent operation
        if (stateDB.Parent != orbitDB.Parent)
            stateDB.SetParent(orbitDB.Parent);
        stateDB.SGP = orbitDB.GravitationalParameter_m3S2;
        stateDB.GetKeplerElements = orbitDB.GetElements(preCalculatedTrueAnomaly);
        stateDB.RelativePosition2 = orbitDB._position; //(Vector2)orbitDB.OwningEntity.GetDataBlob<PositionDB>().RelativePosition;
        if (!orbitDB.OwningEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        positionDB.RelativePosition = (Vector3)orbitDB._position;
        stateDB.Velocity = (Vector2)orbitDB.InstantaneousOrbitalVelocityVector_m(atDateTime, preCalculatedTrueAnomaly);
    }

    public static void ProcessForType(List<OrbitUpdateOftenDB> orbits, DateTime atDateTime)
    {
        foreach (var orbitDB in orbits)
        {
            if(orbitDB.OwningEntity is not null)
                ProcessForType(orbitDB, atDateTime);
        }
    }

    public static void ProcessForType(OrbitUpdateOftenDB orbitDB, DateTime atDateTime)
    {
        if(orbitDB.OwningEntity is null)
            return;
        if(!orbitDB.OwningEntity.TryGetDataBlob(out PositionDB? stateDB))
        {
            stateDB = new PositionDB(orbitDB.Parent);
            orbitDB.OwningEntity.SetDataBlob(stateDB);
        }

        stateDB.MoveType = PositionDB.MoveTypes.Orbit;
        // Only update parent if it has changed to avoid expensive SetParent operation
        if (stateDB.Parent != orbitDB.Parent)
            stateDB.SetParent(orbitDB.Parent);
        stateDB.SGP = orbitDB.GravitationalParameter_m3S2;
        stateDB.GetKeplerElements = orbitDB.GetElements();
        stateDB.RelativePosition2 = orbitDB._position;
        if (!orbitDB.OwningEntity.TryGetDataBlob<PositionDB>(out var owningEntityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        owningEntityPositionDB.RelativePosition = (Vector3)orbitDB._position;
        stateDB.Velocity = (Vector2)orbitDB.InstantaneousOrbitalVelocityVector_m(atDateTime);
    }

    public static void ProcessForType(List<NewtonSimpleMoveDB> moves, DateTime atDateTime)
    {
        foreach (var movedb in moves)
        {
            ProcessForType(movedb, atDateTime);
        }
    }
    public static void ProcessForType(NewtonSimpleMoveDB movedb, DateTime atDateTime)
    {
        if (movedb.OwningEntity is null)
            return;
        if(!movedb.OwningEntity.TryGetDataBlob(out PositionDB? stateDB))
        {
            stateDB = new PositionDB(movedb.SOIParent);
            movedb.OwningEntity.SetDataBlob(stateDB);
        }

        stateDB.MoveType = PositionDB.MoveTypes.NewtonSimple;
        // Only update parent if it has changed to avoid expensive SetParent operation
        if (stateDB.Parent != movedb.SOIParent)
            stateDB.SetParent(movedb.SOIParent);
        if (!movedb.OwningEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var myMass = massVolumeDB.MassTotal;
        var pMass = movedb.ParentMass;
        stateDB.SGP = GeneralMath.StandardGravitationalParameter(myMass + pMass);
        var state = OrbitMath.GetStateVectors(movedb.CurrentTrajectory, atDateTime);
        if (!IsUsableRelative(state.position) && movedb.ActionOnDateTime != atDateTime)
            state = OrbitMath.GetStateVectors(movedb.CurrentTrajectory, movedb.ActionOnDateTime);
        if (!IsUsableRelative(state.position))
            return;
        stateDB.RelativePosition = state.position;
        stateDB.Velocity = state.velocity;
        // Live Kepler for debug/clients that read PositionDB. Do not SetDataBlob(OrbitDB):
        // OrbitDB.OnSetToEntity strips NewtonSimpleMoveDB and aborts the burn.
        stateDB.GetKeplerElements = movedb.CurrentTrajectory;
    }

    public static void ProcessForType(List<NewtonMoveDB> moves, DateTime atDateTime)
    {
        foreach (var movedb in moves)
        {
            if(movedb.OwningEntity is not null)
                ProcessForType(movedb, atDateTime);
        }
    }

    public static void ProcessForType(NewtonMoveDB movedb, DateTime atDateTime)
    {
        if(movedb.OwningEntity is null)
            return;
        if(!movedb.OwningEntity.TryGetDataBlob(out PositionDB? stateDB))
        {
            stateDB = new PositionDB(movedb.SOIParent);
            movedb.OwningEntity.SetDataBlob(stateDB);
        }

        stateDB.MoveType = PositionDB.MoveTypes.NewtonComplex;
        // Only update parent if it has changed to avoid expensive SetParent operation
        if (stateDB.Parent != movedb.SOIParent)
            stateDB.SetParent(movedb.SOIParent);
        stateDB.GetKeplerElements = movedb.GetElements();
        stateDB.SGP = stateDB.GetKeplerElements.StandardGravParameter;
        //newtonmove processor still updates positon in the processor.
        //stateDB.RelativePosition = (Vector2)movedb.OwningEntity.GetDataBlob<PositionDB>().RelativePosition;
        stateDB.Velocity = (Vector2)movedb.CurrentVector_ms;
    }

    public static void ProcessForType(List<WarpMovingDB> warps, DateTime atDateTime)
    {
        foreach (var warpdb in warps)
        {

            if(warpdb.OwningEntity is not null)
                ProcessForType(warpdb, atDateTime);
        }
    }

    public static void ProcessForType(WarpMovingDB warpdb, DateTime atDateTime)
    {
        if(warpdb.OwningEntity is null)
            return;
        if(!warpdb.OwningEntity.TryGetDataBlob(out PositionDB? stateDB))
        {
            stateDB = new PositionDB(warpdb._parentEnitity);
            warpdb.OwningEntity.SetDataBlob(stateDB);
        }

        stateDB.MoveType = PositionDB.MoveTypes.Warp;

        // Only update parent if it has changed to avoid expensive SetParent operation
        if (stateDB.Parent != warpdb._parentEnitity)
            stateDB.SetParent(warpdb._parentEnitity);
        stateDB.GetKeplerElements = warpdb.EndpointTargetOrbit;
        stateDB.SGP = stateDB.GetKeplerElements.StandardGravParameter;
        stateDB.RelativePosition2 = warpdb._position;
        stateDB.Velocity = (Vector2)warpdb.CurrentNonNewtonionVectorMS;
        if (!stateDB.OwningEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        positionDB.RelativePosition = (Vector3)warpdb._position;
    }

    public Type GetParameterType => typeof(PositionDB);
    internal override void ProcessEntity(Entity entity, DateTime atDateTime)
    {

        if(entity.TryGetDataBlob(out OrbitDB? odb))
            ProcessForType(odb, atDateTime);
        else if(entity.TryGetDataBlob(out OrbitUpdateOftenDB? oudb))
            ProcessForType(oudb, atDateTime);
        else if(entity.TryGetDataBlob(out NewtonMoveDB? mdb))
            ProcessForType(mdb, atDateTime);
        else if(entity.TryGetDataBlob(out NewtonSimpleMoveDB? nmdb))
            ProcessForType(nmdb, atDateTime);
        else if(entity.TryGetDataBlob(out WarpMovingDB? warpdb))
            ProcessForType(warpdb, atDateTime);
    }

    /// <summary>
    /// This allows easy single entity move processing regardless of move type.
    /// this should only be used in rare cases where you need to update a position ouside of the normal move tick.
    /// this WILL update the position, to get the position without updating, use GetFuturePosition() instead.
    /// </summary>
    /// <param name="entity"></param>
    /// <param name="toDateTime"></param>
    /// <exception cref="ArgumentOutOfRangeException"></exception>
    internal static void ProcessEntityMove(Entity entity, DateTime toDateTime)
    {
        if (!entity.TryGetDataBlob<PositionDB>(out var movestate)) throw new KeyNotFoundException(nameof(PositionDB));
        switch (movestate.MoveType)
        {
            case PositionDB.MoveTypes.None:
            {
                break;
            }
            case PositionDB.MoveTypes.Orbit:
            {
                OrbitProcessor.ProcessEntity(entity, toDateTime);
                break;
            }
            case PositionDB.MoveTypes.NewtonSimple:
            {
                NewtonSimpleProcessor.ProcessEntity(entity, toDateTime);
                break;
            }
            case PositionDB.MoveTypes.NewtonComplex:
            {
                NewtonionMovementProcessor.ProcessEntity(entity, toDateTime);
                break;
            }
            case PositionDB.MoveTypes.Warp:
            {
                WarpMoveProcessor.ProcessToDate(entity, toDateTime);
                break;
            }
            default:
                throw new ArgumentOutOfRangeException();
        }
    }
}