using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Storage;

/// <summary>
/// Salvage crates. When cargo is forced out of a ship's hold (the hold was destroyed, or the ship was), part of
/// it survives and is thrown clear as a few neutral crates that ships with a shuttlebay can collect.
///
/// A crate is a small unowned entity with its own <see cref="CargoStorageDB"/> (no transfer rate of its own, so
/// only the collecting ship does the work), an orbit around the same parent as the ship it came from, and a
/// <see cref="CargoCrateDB"/> marker. <see cref="CargoTransferOrder"/> accepts it as the other half of a transfer
/// for any faction, and removes it once its last unit has gone.
/// </summary>
public static class CargoCrates
{
    /// <summary>At most this many crates come out of one loss, however big the freighter.</summary>
    public const int MaxCratesPerLoss = 6;

    /// <summary>Each item survives the blast with a fraction between these two (rolled per item).</summary>
    public const double MinSurvival = 0.3;
    public const double MaxSurvival = 0.7;

    /// <summary>Roughly this much surviving cargo volume (m^3) fills a crate before another is used.</summary>
    const double VolumePerCrate_m3 = 25;

    /// <summary>Crates start this far (m) from where the cargo was, and drift apart at this speed (m/s).</summary>
    const double MinScatterDistance_m = 20, MaxScatterDistance_m = 300;
    const double MinScatterSpeed_mps = 0.05, MaxScatterSpeed_mps = 1.5;

    /// <summary>A crate is never lighter than this, so its orbit and its sensor profile always have a mass to work with.</summary>
    const double MinCrateMass_kg = 1;

    public static bool IsCrate(Entity entity) => entity.IsValid && entity.HasDataBlob<CargoCrateDB>();

    /// <summary>Everything a crate still holds, as the positive amounts a collecting transfer asks for.</summary>
    public static List<(ICargoable item, long amount)> Contents(Entity crate)
    {
        var items = new List<(ICargoable item, long amount)>();
        if (!crate.TryGetDataBlob<CargoStorageDB>(out var store))
            return items;
        foreach (var type in store.TypeStores.Values)
        {
            foreach (var (id, units) in type.CurrentStoreInUnits)
            {
                if (units > 0 && type.Cargoables.ContainsKey(id))
                    items.Add((type.Cargoables[id], units));
            }
        }
        return items;
    }

    /// <summary>
    /// Throws a ship's remaining cargo clear (some survives as crates) and empties its holds. Used when the ship
    /// itself is destroyed with cargo still aboard; holds destroyed earlier have already dumped theirs.
    /// </summary>
    internal static void DropAllCargo(Entity ship)
    {
        if (!ship.IsValid || !ship.TryGetDataBlob<CargoStorageDB>(out var cargo))
            return;
        var lost = new List<(ICargoable item, long units)>();
        foreach (var type in cargo.TypeStores.Values)
        {
            foreach (var id in type.CurrentStoreInUnits.Where(kv => kv.Value > 0).Select(kv => kv.Key).OrderBy(k => k).ToList())
            {
                if (!type.Cargoables.ContainsKey(id))
                    continue;
                var item = type.Cargoables[id];
                long removed = cargo.RemoveCargoByUnit(item, type.CurrentStoreInUnits[id]);
                if (removed > 0)
                    lost.Add((item, removed));
            }
        }
        SpawnFromLoss(ship, lost);
    }

    /// <summary>
    /// Turns cargo that was forced out of <paramref name="source"/>'s hold into crates. Only space entities
    /// (a ship or station that has a position under a parent body) throw crates: a colony's lost cargo just goes.
    /// Each item keeps a random 30% to 70% (rounded at random, so single units are a coin flip) and the rest
    /// is destroyed. The survivors are split over 1 to <see cref="MaxCratesPerLoss"/> crates, a crate per about
    /// 25 m^3, more than one when several kinds of cargo are involved. Uses the system's own RNG.
    /// </summary>
    /// <returns>The crates created. Empty when nothing survived or the source cannot throw crates.</returns>
    internal static List<Entity> SpawnFromLoss(Entity source, IReadOnlyList<(ICargoable item, long units)> lost)
    {
        var crates = new List<Entity>();
        if (lost.Count == 0 || !CanThrowCrates(source, out var parent, out var manager))
            return crates;

        // What survives, per item.
        var survivors = new List<(ICargoable item, long units)>();
        foreach (var (item, units) in lost)
        {
            if (item == null || units <= 0 || item.VolumePerUnit <= 0)
                continue;
            double fraction = MinSurvival + (MaxSurvival - MinSurvival) * manager.RNGNextDouble();
            long keep = (long)Math.Floor(units * fraction + manager.RNGNextDouble());
            keep = Math.Clamp(keep, 0, units);
            if (keep > 0)
                survivors.Add((item, keep));
        }
        if (survivors.Count == 0)
            return crates;

        double volume = survivors.Sum(s => s.units * s.item.VolumePerUnit);
        long totalUnits = survivors.Sum(s => s.units);
        int count = (int)Math.Ceiling(volume / VolumePerCrate_m3);
        if (survivors.Count > 1)
            count = Math.Max(count, 2);
        count = (int)Math.Clamp(Math.Min(count, totalUnits), 1, MaxCratesPerLoss);

        // Split every item across the crates with random weights.
        var perCrate = new List<(ICargoable item, long units)>[count];
        for (int c = 0; c < count; c++)
            perCrate[c] = new List<(ICargoable, long)>();
        foreach (var (item, units) in survivors)
        {
            var weights = new double[count];
            for (int c = 0; c < count; c++)
                weights[c] = 0.5 + manager.RNGNextDouble();
            double sum = weights.Sum();
            var share = new long[count];
            long given = 0;
            for (int c = 0; c < count; c++)
            {
                share[c] = (long)Math.Floor(units * weights[c] / sum);
                given += share[c];
            }
            for (long rest = units - given; rest > 0; rest--)
                share[manager.RNGNext(count)]++;
            for (int c = 0; c < count; c++)
                if (share[c] > 0)
                    perCrate[c].Add((item, share[c]));
        }

        if (!TryGetFrame(source, parent, out var position, out var velocity))
            return crates;

        string sourceName = source.TryGetDataBlob<NameDB>(out var names) ? names.OwnersName : "wreck";
        var now = source.StarSysDateTime;
        for (int c = 0; c < count; c++)
        {
            if (perCrate[c].Count == 0)
                continue;
            var crate = CreateCrate(source, parent, manager, perCrate[c], position, velocity, sourceName, now);
            if (crate != null)
                crates.Add(crate);
        }
        return crates;
    }

    internal static bool CanThrowCrates(Entity source, out Entity parent, out EntityManager manager)
    {
        parent = Entity.InvalidEntity;
        manager = null!;
        if (!source.IsValid || source.Manager == null)
            return false;
        if (source.HasDataBlob<ColonyInfoDB>() || !source.HasDataBlob<PositionDB>())
            return false;
        var soi = source.GetSOIParentEntity();
        if (soi == null || !soi.IsValid || !soi.HasDataBlob<MassVolumeDB>() || soi.Manager != source.Manager)
            return false;
        parent = soi;
        manager = source.Manager;
        return true;
    }

    /// <summary>Where the source is and how it moves, relative to its parent. False when that cannot be read as numbers.</summary>
    internal static bool TryGetFrame(Entity source, Entity parent, out Vector3 position, out Vector3 velocity)
    {
        // A hull in tow is on its tug's path.
        source = Pulsar4X.Towing.Tow.TugOf(source) ?? source;
        if (!source.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        position = positionDB.RelativePosition;
        velocity = Vector3.Zero;
        if (!IsFinite(position) || position.Length() <= 0)
            return false;
        try
        {
            velocity = MoveMath.GetRelativeState(source).Velocity;
        }
        catch (Exception)
        {
            velocity = Vector3.Zero;
        }
        if (!IsFinite(velocity))
            velocity = Vector3.Zero;
        return true;
    }

    static bool IsFinite(Vector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    static Entity? CreateCrate(Entity source, Entity parent, EntityManager manager,
        List<(ICargoable item, long units)> contents, Vector3 position, Vector3 velocity, string sourceName, DateTime now)
    {
        // Storage first, exactly as big as what it holds, one store per kind of cargo.
        var store = new CargoStorageDB { TransferRate = 0, TransferRangeDv_mps = 0 };
        double mass = 0, volume = 0;
        foreach (var (item, units) in contents)
        {
            double vol = item.VolumePerUnit * units;
            if (!store.TypeStores.ContainsKey(item.CargoTypeID))
                store.TypeStores.Add(item.CargoTypeID, new TypeStore(vol));
            else
            {
                var type = store.TypeStores[item.CargoTypeID];
                type.MaxVolume += vol;
                type.FreeVolume += vol;
            }
            mass += item.MassPerUnit * units;
            volume += vol;
        }
        foreach (var (item, units) in contents)
            store.AddCargoByUnitUnbounded(item, units);
        mass = Math.Max(mass, MinCrateMass_kg);
        volume = Math.Max(volume, 1e-6);

        // A little scatter so crates do not sit on top of each other or on the wreck.
        double angle = manager.RNGNextDouble() * 2 * Math.PI;
        double distance = MinScatterDistance_m + (MaxScatterDistance_m - MinScatterDistance_m) * manager.RNGNextDouble();
        double driftAngle = manager.RNGNextDouble() * 2 * Math.PI;
        double drift = MinScatterSpeed_mps + (MaxScatterSpeed_mps - MinScatterSpeed_mps) * manager.RNGNextDouble();
        var crateOffset = new Vector3(Math.Cos(angle) * distance, Math.Sin(angle) * distance, 0);
        var crateDrift = new Vector3(Math.Cos(driftAngle) * drift, Math.Sin(driftAngle) * drift, 0);
        var cratePos = position + crateOffset;
        var crateVel = velocity + crateDrift;

        var mvdb = MassVolumeDB.NewFromMassAndVolume(mass, volume);
        var orbit = MakeOrbit(parent, mass, cratePos, crateVel, now);
        if (orbit == null)
            return null;

        var crateInfo = new CargoCrateDB
        {
            SourceName = sourceName,
            FormerOwnerId = source.FactionOwnerID,
            CreatedAt = now
        };
        var blobs = new List<BaseDataBlob>
        {
            crateInfo,
            store,
            mvdb,
            new PositionDB(cratePos, parent),
            new NameDB("Cargo crate (" + Summary(contents) + ", from " + sourceName + ")"),
            new ActionQueueDB(),
            new SensorProfileDB(),
        };
        var crate = Entity.Create();
        crate.FactionOwnerID = Game.NeutralFactionId;
        manager.AddEntity(crate, blobs);
        crate.SetDataBlob(orbit);
        RevealTo(manager, source, crate);
        return crate;
    }

    static string Summary(List<(ICargoable item, long units)> contents)
    {
        var first = contents[0];
        string text = first.units + " " + first.item.Name;
        return contents.Count > 1 ? text + " and " + (contents.Count - 1) + " more" : text;
    }

    /// <summary>
    /// A circular-or-elliptical orbit that continues the source's motion. A source that is warping, outside the parent's sphere of
    /// influence, or on an escape path has no closed orbit to continue, so the crate takes a circular orbit at its radius.
    /// </summary>
    internal static OrbitDB? MakeOrbit(Entity parent, double mass, Vector3 position, Vector3 velocity, DateTime now)
    {
        if (!parent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double parentMass = massVolumeDB.MassDry;
        try
        {
            if (velocity.Length() > 0 && IsFinite(velocity))
            {
                var orbit = OrbitDB.FromVector(parent, mass, parentMass, position, velocity, now);
                if (double.IsFinite(orbit.SemiMajorAxis) && orbit.SemiMajorAxis > 0
                    && double.IsFinite(orbit.Eccentricity) && orbit.Eccentricity >= 0 && orbit.Eccentricity < 0.99
                    && double.IsFinite(orbit.MeanAnomalyAtEpoch))
                    return orbit;
            }
        }
        catch (Exception)
        {
            // fall through to the circular orbit
        }
        try
        {
            return OrbitDB.FromPosition(parent, position, mass, now);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The faction that lost the cargo, and every faction with a ship in the system, can see the crate at once.</summary>
    static void RevealTo(EntityManager manager, Entity source, Entity crate)
    {
        var game = manager.Game;
        var factions = new HashSet<int> { source.FactionOwnerID };
        foreach (var ship in manager.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            factions.Add(ship.FactionOwnerID);
        foreach (int id in factions)
        {
            if (id != Game.NeutralFactionId && game.Factions.ContainsKey(id))
                manager.ShowNeutralEntityToFaction(id, crate.Id);
        }
    }

    /// <summary>
    /// Removes a crate that holds nothing and has no transfer under way. Called when a transfer half finishes, so
    /// a crate does not outlive its last unit.
    /// </summary>
    /// <returns>True if the crate was destroyed.</returns>
    internal static bool DestroyIfEmpty(Entity entity)
    {
        if (!IsCrate(entity) || entity.HasDataBlob<CargoTransferDB>())
            return false;
        if (entity.TryGetDataBlob<CargoStorageDB>(out var store))
        {
            if (store.EscroItems.Count > 0)
                return false;
            foreach (var type in store.TypeStores.Values)
                if (type.CurrentStoreInUnits.Values.Any(units => units > 0))
                    return false;
        }
        entity.Destroy();
        return true;
    }
}
