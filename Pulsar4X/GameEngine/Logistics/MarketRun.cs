using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>One good a ship could buy at one market and sell at another.</summary>
sealed record MarketPair(Entity Source, Entity Dest, string CargoId, ICargoable Good)
{
    public PlannedRoute Route => new() { CargoId = CargoId, SourceEntityId = Source.Id, DestEntityId = Dest.Id };
}

/// <summary>
/// Markets in the ship's system and in systems the faction knows, and the current buy or sell leg.
/// Trade and Freighter each score their own pairs. Neither carries colonists (<see cref="PassengerPlan"/> does).
/// </summary>
static class MarketRun
{
    public static bool HasRoute(Goal goal)
        => !string.IsNullOrEmpty(goal.CargoId) && goal.SourceEntityId >= 0 && goal.DestEntityId >= 0;

    /// <summary>The best pair the ship can fly, as a job for a captain to weigh. False when it can fly none of the first few.</summary>
    public static bool TryOffer(Entity ship, GoalType type, List<MarketPair> pairs, DateTime at, out GoalOffer offer)
    {
        foreach (var pair in pairs.Take(OwnWork.MaxCandidates))
        {
            var goal = new Goal(type) { CargoId = pair.CargoId, SourceEntityId = pair.Source.Id, DestEntityId = pair.Dest.Id };
            if (OwnWork.TryPrice(ship, goal, at, out offer))
                return true;
        }
        offer = default;
        return false;
    }

    public static bool TryMarket(Entity ship, int id, out Entity market)
        => ship.Manager.TryGetGlobalEntityById(id, out market) && market.HasDataBlob<LogiBaseDB>();

    public static List<Entity> Markets(Entity ship)
    {
        var seen = new HashSet<int>();
        var list = new List<Entity>();

        void AddFrom(EntityManager? manager)
        {
            if (manager == null)
                return;
            foreach (var market in manager.GetAllEntitiesWithDataBlob<LogiBaseDB>())
            {
                if (market.Id == ship.Id || !seen.Add(market.Id))
                    continue;
                list.Add(market);
            }
        }

        AddFrom(ship.Manager);
        if (ship.Manager.Game.Factions.TryGetValue(ship.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<FactionInfoDB>(out var info))
        {
            foreach (var systemId in info.KnownSystems)
            {
                foreach (var system in ship.Manager.Game.Systems)
                {
                    if (system.ID == systemId && system != ship.Manager)
                        AddFrom(system);
                }
            }
        }

        list.Sort((a, b) => a.Id.CompareTo(b.Id));
        return list;
    }

    public static bool TryShipGood(Entity ship, string cargoId, out ICargoable good)
    {
        good = null!;
        var library = ship.GetFactionCargoDefinitions();
        if (library == null)
            return false;
        // A carrier faction hauling another faction's migrants learns the species on first sight.
        if (!library.Contains(cargoId) && !SpeciesCargo.EnsureKnown(ship.Manager?.Game, ship.FactionOwnerID, cargoId))
            return false;
        var found = library.GetAny(cargoId);
        if (found == null || !ship.TryGetDataBlob<CargoStorageDB>(out var store))
            return false;
        if (!store.TypeStores.ContainsKey(found.CargoTypeID))
            return false;
        // People boarded at another faction's colony sit in the hold under that faction's instance.
        good = SpeciesCargo.AsStoredIn(store, found);
        return true;
    }

    /// <summary>Copied onto a fleet child's goal while its one load is aboard, so the next wake can complete.</summary>
    public const string ShareInFlight = "share in flight";

    /// <summary>The one load landed. The memory reads this to call the route good; a share that closed unloaded does not say it.</summary>
    public const string ShareDelivered = "share delivered";

    public static PlanResult ListingGone() => PlanResult.Fail("listing gone", FailCause.RouteClosed);

    /// <summary>
    /// One load for a fleet-handed child, or for a trip the captain chose. A goal with no parent keeps the leaf fail messages.
    /// </summary>
    public static PlanResult HandedLeg(Entity ship, Goal goal, Entity source, Entity dest, string cargoId, ICargoable good, bool capBuyAtRequest)
    {
        bool handed = !string.IsNullOrEmpty(goal.ParentGoalId);
        long share = goal.UnitShare;
        bool oneTrip = (handed && share > 0) || goal.SelfChosen;
        long held = 0;
        if (ship.TryGetDataBlob<CargoStorageDB>(out var store))
            held = HeldUnits(store, good);

        if (oneTrip && held == 0 && goal.Message == ShareInFlight)
            return PlanResult.Done(ShareDelivered);

        if (!MarketBook.TryGet(source, cargoId, out var sell) || !MarketBook.TryGet(dest, cargoId, out var buy))
            return handed ? PlanResult.Done("share closed") : ListingGone();

        if ((handed || goal.SelfChosen) && held == 0 && (sell.SellQuantity <= 0 || buy.BuyQuantity <= 0))
            return handed ? PlanResult.Done("share closed") : ListingGone();
        if (handed && held > 0 && buy.BuyQuantity <= 0)
            return PlanResult.Done("share closed");

        var leg = NextLeg(ship, source, dest, cargoId, good, capBuyAtRequest, handed ? share : 0, goal);
        if (oneTrip && held > 0 && leg.Status == GoalStatus.Active)
            return leg.WithMessage(ShareInFlight);
        return leg;
    }

    /// <summary>Cargo drop pods 1219: units of <paramref name="good"/> aboard, open or packed in drop pods.</summary>
    static long HeldUnits(CargoStorageDB store, ICargoable good)
    {
        long held = store.GetUnitsStored(good, includeEscro: false);
        return held + PackedUnits(store, good);
    }

    /// <summary>Units of <paramref name="good"/> aboard packed in drop pods, whatever their shells.</summary>
    internal static long PackedUnits(CargoStorageDB store, ICargoable good)
    {
        long units = 0;
        foreach (var packed in PackedCargo.All(store, good.ID))
            units += store.GetUnitsStored(packed, includeEscro: false) * packed.UnitsPerPack;
        return units;
    }

    /// <summary>
    /// Cargo drop pods 1219: the captain packs the goods in drop pods for this trip when unpacked cargo cannot go down onto the
    /// destination from this ship (no Spaceport, the shuttles do not reach), whoever's colony it is: a sale to another faction's
    /// market unpacks there as that faction's goods. Decided at each load, so a Spaceport built later is used from the next trip on.
    /// </summary>
    static bool PacksForTrip(Entity ship, Entity dest, ICargoable good)
        => PackedCargo.CanPack(good) && DropPods.PacksFor(ship, dest);

    public static PlanResult NextLeg(Entity ship, Entity source, Entity dest, string cargoId, ICargoable good, bool capBuyAtRequest = false, long unitShare = 0, Goal? goal = null)
    {
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        // Cargo drop pods 1219: goods aboard packed in drop pods go down first; they unpack at the destination, Spaceport or not.
        if (PackedUnits(store, good) is > 0 and var packedUnits)
        {
            if (!MarketBook.TryGet(dest, cargoId, out var buyPacked))
                return ListingGone();
            return ExchangeOrMove(ship, dest, cargoId, MarketSide.SellToMarket,
                Math.Min(packedUnits, buyPacked.BuyQuantity), goal, packedInDropPods: true);
        }

        long held = store.GetUnitsStored(good, includeEscro: false);
        if (held > 0)
        {
            if (!MarketBook.TryGet(dest, cargoId, out var buyHeld))
                return ListingGone();
            return ExchangeOrMove(ship, dest, cargoId, MarketSide.SellToMarket, Math.Min(held, buyHeld.BuyQuantity), goal);
        }

        if (!MarketBook.TryGet(source, cargoId, out var sell) || !MarketBook.TryGet(dest, cargoId, out var buy))
            return ListingGone();

        bool pack = PacksForTrip(ship, dest, good);
        double shellShare = DropPods.ShellShare(ship, dest);
        long free = store.GetFreeUnitSpace(good);
        if (pack)
        {
            var packing = PackedCargo.For(store, good, shellShare);
            free = store.GetFreeUnitSpace(packing) * packing.UnitsPerPack;
        }
        long buyUnits = Math.Min(sell.SellQuantity, Math.Max(0, free));
        if (capBuyAtRequest)
            buyUnits = Math.Min(buyUnits, Math.Max(0, buy.BuyQuantity));
        if (unitShare > 0)
            buyUnits = Math.Min(buyUnits, unitShare);
        return ExchangeOrMove(ship, source, cargoId, MarketSide.BuyFromMarket, buyUnits, goal, pack, shellShare);
    }

    /// <summary>
    /// <paramref name="packedInDropPods"/>: buying, the goods go aboard packed in drop pods; selling, the packed goods aboard go down
    /// (dropped from low orbit onto a colony with no Spaceport) and unpack. <paramref name="shellShare"/>: the shell they are packed in.
    /// </summary>
    public static PlanResult ExchangeOrMove(Entity ship, Entity market, string cargoId, MarketSide side, long units, Goal? goal = null,
        bool packedInDropPods = false, double shellShare = Pulsar4X.Api.DropPodPacking.ShellShare)
    {
        if (market.Manager != ship.Manager)
            return JumpRoute.LegToward(ship, market, goal);

        if (MarketExchangeAction.InRange(ship, market)
            || (packedInDropPods && side == MarketSide.SellToMarket && DropPods.CanDrop(ship, market)))
            return PlanResult.Continue(MarketExchangeAction.Create(ship, market.Id, cargoId, side, units, packedInDropPods, shellShare));

        // Drop pods need a low orbit over the colony: the same approach as Move goods, which parks there.
        if (packedInDropPods && side == MarketSide.SellToMarket)
        {
            if (!MoveGoodsPlan.TryMoveIntoRange(ship, market, out var moves, out var why, goal))
                return PlanResult.Fail(DropPods.WhyNot(ship, market, ship.FactionOwnerID) ?? (string.IsNullOrEmpty(why) ? "Out of range" : why));
            return PlanResult.Continue(moves);
        }

        if (MoveRefuelStop.TryPlan(ship, market, goal, ship.StarSysDateTime, out var refuel))
            return refuel;
        if (!MovePlanner.TryBuildMoveActions(ship, market, out var actions, out var reason, goal) || actions.Count == 0)
            return PlanResult.Fail(string.IsNullOrEmpty(reason) ? "Out of range" : reason, FailCause.Unreachable);
        return PlanResult.Continue(actions);
    }

    public static double DistanceMeters(Entity from, Entity to)
    {
        if (!from.TryGetDataBlob<PositionDB>(out var source) || !to.TryGetDataBlob<PositionDB>(out var dest))
            return double.MaxValue;
        double meters = source.GetDistanceTo_m(dest);
        if (!double.IsFinite(meters) || meters < 0)
            return double.MaxValue;
        return meters;
    }
}
