using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Salvage;

/// <summary>
/// What a ship does with wrecks and lifeboats (docs/plans/wrecks-salvage-spec.md, spec items 3 and 5): strips a wreck with its
/// salvage modules, claims a whole enough hull with a prize crew, and picks up lifeboats. Each check returns null when the
/// action can go ahead, else why not. Cargo and fuel come out through the shuttlebays' transfer
/// (<see cref="CargoTransferOrder.CreateCollectCommands"/>).
/// </summary>
public static class SalvageOps
{
    public const string NotAWreck = "That is not a wreck.";
    public const string NotALifeboat = "Those are not lifeboats.";
    public const string NotAShip = "Only a ship can do that.";
    public const string NoSalvageModule = "The ship has no working salvage module.";
    public const string NoShuttlebay = "The ship has no shuttlebay.";
    public const string OutOfRange = "The ship is not in range: move it alongside first.";
    public const string Organic = "A creature's body cannot be claimed.";
    public const string NothingLeft = "Nothing aboard is left to fly.";
    public const string WreckGone = "The wreck is gone.";

    // ---------------- reach ----------------

    /// <summary>Wreck mass the ship's working salvage modules strip a day, kg, scaled by their health and the crew (<see cref="ShipCrew.WorkRate"/>).</summary>
    public static double RateOf(Entity ship)
    {
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return 0;
        double rate = instances.AllComponents.Values
            .Where(p => p.Design != null && p.IsWorking && p.IsEnabled && p.Design.HasAttribute<SalvageAtb>())
            .Sum(p => p.Design.GetAttribute<SalvageAtb>().Rate_kgPerDay * p.HealthPercent);
        return rate * ShipCrew.WorkRate(ship);
    }

    /// <summary>The salvage modules' reach, a delta-v difference, m/s; 0 without one.</summary>
    public static double SalvageRangeOf(Entity ship)
        => ship.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            ? instances.AllComponents.Values.Where(p => p.Design != null && p.IsWorking && p.Design.HasAttribute<SalvageAtb>())
                .Select(p => p.Design.GetAttribute<SalvageAtb>().Range_mps).DefaultIfEmpty(0).Max()
            : 0;

    /// <summary>The shuttlebays' reach (the transfer range), m/s; 0 without a working shuttlebay (a part with a <see cref="CargoTransferAtb"/>).</summary>
    public static double ShuttleRangeOf(Entity ship)
        => ship.TryGetDataBlob<ComponentInstancesDB>(out var instances)
           && instances.AllComponents.Values.Any(p => p.Design != null && p.IsWorking && p.Design.HasAttribute<CargoTransferAtb>())
           && ship.TryGetDataBlob<CargoStorageDB>(out var cargo) ? cargo.TransferRangeDv_mps : 0;

    /// <summary>True when the two are in one system, round one body, within <paramref name="range_mps"/> of delta-v of each other.</summary>
    public static bool InRange(Entity a, Entity b, double range_mps)
    {
        if (range_mps <= 0 || a.Manager == null || a.Manager != b.Manager)
            return false;
        try
        {
            return CargoTransferProcessor.CalcDVDifference_m(a, b) <= range_mps;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---------------- crew from wrecks and lifeboats ----------------

    /// <summary>
    /// <paramref name="count"/> people of <paramref name="crewFaction"/> come aboard <paramref name="ship"/>. Its own faction's crew are
    /// rescued: they fill its free crew bunks, and the rest are held aboard as passengers (counted on the faction,
    /// <see cref="SalvageFactionDB.RescuedCrew"/>). Anyone else's are taken prisoner (<see cref="SalvageFactionDB.Prisoners"/>).
    /// Returns (rescued, prisoners).
    /// </summary>
    public static (int Rescued, int Prisoners) TakeAboard(Entity ship, int count, int crewFaction)
    {
        if (count <= 0)
            return (0, 0);
        var faction = ship.Manager.Game.Factions[ship.FactionOwnerID];
        var record = SalvageFactionDB.Of(faction);
        if (crewFaction != ship.FactionOwnerID)
        {
            record.Prisoners[crewFaction] = record.Prisoners.GetValueOrDefault(crewFaction) + count;
            return (0, count);
        }
        int bunked = 0;
        if (ship.TryGetDataBlob<ShipCrewDB>(out var db))
        {
            bunked = Math.Clamp(ShipCrew.SplitOf(ship).Capacity - ShipCrew.CrewAboard(ship), 0, count);
            if (bunked > 0)
                db.Aboard += bunked;
        }
        record.RescuedCrew += count - bunked;
        return (count, 0);
    }

    static void Report(Entity ship, string text, int? entityId = null)
        => ship.Manager.Game.Events.Publish(Event.Create(EventType.SalvageReport, ship.StarSysDateTime, text, ship.FactionOwnerID, ship.Manager.ManagerID, entityId ?? ship.Id));

    static string CrewText(int rescued, int prisoners)
        => rescued > 0 ? $"{rescued} crew rescued" : prisoners > 0 ? $"{prisoners} prisoners taken" : "";

    /// <summary>Crew still aboard the wreck come off with the salvor (spec item 3).</summary>
    static void TakeWreckCrew(Entity ship, Entity wreckEntity)
    {
        if (!wreckEntity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        if (wreck.CrewAboard <= 0)
            return;
        var (rescued, prisoners) = TakeAboard(ship, wreck.CrewAboard, wreck.CrewFactionId);
        wreck.CrewAboard = 0;
        wreck.Active = false;
        Report(ship, $"{ship.GetDefaultName()} boarded the wreck of {wreck.FormerShipName}: {CrewText(rescued, prisoners)}.", wreckEntity.Id);
    }

    // ---------------- lifeboats ----------------

    public static string? RescueRefusal(Entity ship, Entity boat)
    {
        if (!Wrecks.IsLifeboat(boat))
            return NotALifeboat;
        if (!ship.HasDataBlob<ShipInfoDB>())
            return NotAShip;
        double range = ShuttleRangeOf(ship);
        if (range <= 0)
            return NoShuttlebay;
        return InRange(ship, boat, range) ? null : OutOfRange;
    }

    /// <summary>A shuttlebay ship picks up the lifeboats: own crew rescued, others taken prisoner. Returns the people taken aboard.</summary>
    public static int Rescue(Entity ship, Entity boat)
    {
        if (RescueRefusal(ship, boat) != null)
            return 0;
        if (!boat.TryGetDataBlob<LifeboatDB>(out var db)) throw new KeyNotFoundException(nameof(LifeboatDB));
        var (rescued, prisoners) = TakeAboard(ship, db.Crew, db.FactionId);
        Report(ship, $"{ship.GetDefaultName()} picked up the lifeboats of {db.ShipName}: {CrewText(rescued, prisoners)}.");
        boat.Destroy();
        return rescued + prisoners;
    }

    // ---------------- stripping a wreck ----------------

    public static string? SalvageRefusal(Entity ship, Entity wreck)
    {
        if (!Wrecks.IsWreck(wreck))
            return NotAWreck;
        if (!ship.HasDataBlob<ShipInfoDB>())
            return NotAShip;
        double range = SalvageRangeOf(ship);
        if (range <= 0)
            return NoSalvageModule;
        return InRange(ship, wreck, range) ? null : OutOfRange;
    }

    /// <summary>Gives the ship a salvage job on the wreck; the daily pass does the work (<see cref="Work"/>). Null when started.</summary>
    public static string? StartSalvage(Entity ship, Entity wreck)
    {
        if (SalvageRefusal(ship, wreck) is { } refusal)
            return refusal;
        ship.SetDataBlob(new SalvageJobDB { WreckId = wreck.Id });
        return null;
    }

    public static void StopSalvage(Entity ship)
    {
        if (ship.HasDataBlob<SalvageJobDB>())
            ship.RemoveDataBlob<SalvageJobDB>();
    }

    /// <summary>
    /// <paramref name="days"/> of the ship's salvage job: within range, its modules strip the wreck at their rate in the spec's order
    /// (<see cref="Wrecks.Take"/>, <see cref="WreckTakeOrder.Salvage"/>) into its holds; crew still aboard come off first. A full hold or
    /// the wreck out of range pauses the job with a reason; a stripped wreck is removed and the job ends. Returns what was taken.
    /// </summary>
    public static WreckTake? Work(Entity ship, double days)
    {
        if (!ship.TryGetDataBlob<SalvageJobDB>(out var job))
            return null;
        if (job.Artefact)
        {
            Artefacts.Work(ship, job, days);
            return null;
        }
        if (ship.Manager == null || !ship.Manager.TryGetEntityById(job.WreckId, out var wreck) || !Wrecks.IsWreck(wreck))
        {
            StopSalvage(ship);
            return null;
        }
        if (SalvageRefusal(ship, wreck) is { } refusal)
        {
            job.WaitReason = refusal;
            return null;
        }
        double rate = RateOf(ship);
        if (rate <= 0)
        {
            job.WaitReason = NoSalvageModule;
            return null;
        }
        TakeWreckCrew(ship, wreck);
        var take = Wrecks.Take(wreck, job.CarryKg + rate * days, WreckTakeOrder.Salvage, ship);
        if (!wreck.TryGetDataBlob<WreckDB>(out var db)) throw new KeyNotFoundException(nameof(WreckDB));
        // Cutting towards a part heavier than a day's work carries over; never more than the heaviest part left.
        double heaviest = db.Parts.Select(p => p.MassKg).DefaultIfEmpty(0).Max();
        job.CarryKg = Math.Min(take.LeftKg, Math.Max(heaviest, rate));
        job.WaitReason = take.Stopped ?? "";
        if (ship.TryGetDataBlob<MassVolumeDB>(out var mass) && ship.HasDataBlob<CargoStorageDB>())
            mass.UpdateMassTotal();
        if (take.Parts.Count > 0 || take.Resources.Count > 0)
        {
            var parts = take.Parts.Count > 0 ? $"{take.Parts.Count} parts" : "";
            var raw = take.Resources.Count > 0 ? $"{take.Resources.Values.Sum():N0} units of materials" : "";
            Report(ship, $"{ship.GetDefaultName()} salvaged {string.Join(" and ", new[] { parts, raw }.Where(t => t != ""))} from the wreck of {db.FormerShipName}.", wreck.Id);
        }
        if (Wrecks.RemoveIfSpent(wreck))
        {
            Report(ship, $"{ship.GetDefaultName()} has stripped the wreck of {db.FormerShipName} bare.");
            StopSalvage(ship);
        }
        return take;
    }

    // ---------------- claiming a hull ----------------

    /// <summary>Prize crew claiming this wreck needs: <see cref="WreckRules.PrizeCrew"/> of its design's crew.</summary>
    public static int PrizeCrewFor(WreckDB wreck) => WreckRules.PrizeCrew(wreck.Design.CrewReq);

    public static string? ClaimRefusal(Entity ship, Entity wreckEntity)
    {
        if (!Wrecks.IsWreck(wreckEntity))
            return NotAWreck;
        if (!ship.HasDataBlob<ShipInfoDB>())
            return NotAShip;
        if (!wreckEntity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        if (wreck.Organic)
            return Organic;
        if (wreck.HullIntegrity < WreckRules.ClaimHullIntegrity)
            return $"The hull is too broken to claim: {wreck.HullIntegrity:P0} intact, {WreckRules.ClaimHullIntegrity:P0} needed.";
        if (!wreck.Parts.Any(p => p.Health > 0))
            return NothingLeft;
        double range = Math.Max(SalvageRangeOf(ship), ShuttleRangeOf(ship));
        if (range <= 0)
            return NoShuttlebay;
        if (!InRange(ship, wreckEntity, range))
            return OutOfRange;
        int prize = PrizeCrewFor(wreck);
        if (ShipCrew.CrewAboard(ship) < prize)
            return $"No prize crew: {prize} crew needed, {ShipCrew.CrewAboard(ship)} aboard.";
        return null;
    }

    /// <summary>
    /// Claims the hull (spec item 5): a ship of the claimer's faction is made from the wreck's design on its orbit, with only the
    /// parts the wreck still has, at their health, its damaged plates and its cargo. The prize crew moves across from the claimer
    /// (<see cref="PrizeCrewFor"/>); crew still aboard of the claimer's faction join it, others are taken prisoner. The foreign
    /// design stays off the claimer's design lists; a refit at a shipyard is the repair (plates restored,
    /// <see cref="Pulsar4X.Industry.LocalConstructionProcessor"/>). The wreck is removed. Returns the new ship, or null when refused.
    /// </summary>
    public static Entity? Claim(Entity ship, Entity wreckEntity)
    {
        if (ClaimRefusal(ship, wreckEntity) != null)
            return null;
        // A wreck in tow is let go first: the prize takes over its orbit.
        Pulsar4X.Towing.Tow.Release(wreckEntity, ship.StarSysDateTime);
        var game = ship.Manager.Game;
        if (!wreckEntity.TryGetDataBlob<WreckDB>(out var wreck)) throw new KeyNotFoundException(nameof(WreckDB));
        var faction = game.Factions[ship.FactionOwnerID];
        if (!wreckEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var parent = positionDB.Parent!;
        if (!wreckEntity.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var orbit = (OrbitDB)orbitDB.Clone();
        string name = "Prize " + wreck.FormerShipName;
        var prize = ShipFactory.CreateShip(wreck.Design, faction, orbit, parent, name);

        // Only the parts the wreck still has, at their health.
        var keep = wreck.Parts.Where(p => p.Health > 0).ToDictionary(p => p.SlotId, p => p.Health, StringComparer.Ordinal);
        if (!prize.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        foreach (var part in instances.AllComponents.Values.ToList())
        {
            if (part.SlotId != null && keep.TryGetValue(part.SlotId, out var health))
                part.HealthPercent = health;
            else
                prize.RemoveComponent(part);
        }
        foreach (var (slot, health) in wreck.PlateHealth)
            ShipArmor.SetArmorPlateHealth(prize, slot, health);
        ReCalcProcessor.ReCalcAbilities(prize);

        // Its cargo and fuel come with it, as far as the surviving holds take them; the rest is thrown clear.
        if (wreckEntity.TryGetDataBlob<CargoStorageDB>(out var from) && prize.TryGetDataBlob<CargoStorageDB>(out var to))
            foreach (var type in from.TypeStores.Values.ToList())
                foreach (var (id, units) in type.CurrentStoreInUnits.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).ToList())
                    if (type.Cargoables.TryGetValue(id, out var item))
                        from.RemoveCargoByUnit(item, to.AddCargoByUnit(item, units));

        // The prize crew, and the crew found aboard.
        int prizeCrew = PrizeCrewFor(wreck);
        if (!ship.TryGetDataBlob<ShipCrewDB>(out var claimerCrew)) throw new KeyNotFoundException(nameof(ShipCrewDB));
        claimerCrew.Aboard -= prizeCrew;
        int aboard = prizeCrew;
        int prisoners = 0;
        if (wreck.CrewAboard > 0)
        {
            if (wreck.CrewFactionId == ship.FactionOwnerID)
                aboard += wreck.CrewAboard;
            else
                prisoners = TakeAboard(ship, wreck.CrewAboard, wreck.CrewFactionId).Prisoners;
            wreck.CrewAboard = 0;
        }
        if (prize.TryGetDataBlob<ShipCrewDB>(out var prizeDb))
            prizeDb.Aboard = aboard;
        if (prize.TryGetDataBlob<MassVolumeDB>(out var mass))
            mass.UpdateMassTotal();

        Report(ship, $"{ship.GetDefaultName()} claimed the wreck of {wreck.FormerShipName} with a prize crew of {prizeCrew}: it is now {name}"
                     + (prisoners > 0 ? $"; {prisoners} prisoners taken." : ".") + " Refit it at a shipyard to repair it.", prize.Id);
        if (Wrecks.CargoMassKg(wreckEntity) > 0)
            CargoCrates.DropAllCargo(wreckEntity);
        wreckEntity.Destroy();
        return prize;
    }
}
