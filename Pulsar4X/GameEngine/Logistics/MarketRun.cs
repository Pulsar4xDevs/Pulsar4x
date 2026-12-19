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

/// <summary>
/// Markets in the ship's system and in systems the faction knows, and the current buy or sell leg.
/// Trade and Freighter each score their own pairs.
/// </summary>
static class MarketRun
{
    public static bool HasRoute(Goal goal)
        => !string.IsNullOrEmpty(goal.CargoId) && goal.SourceEntityId >= 0 && goal.DestEntityId >= 0;

    public static bool TryMarket(Entity ship, int id, out Entity market)
        => ship.Manager.TryGetGlobalEntityById(id, out market) && market.HasDataBlob<LogiBaseDB>();

    public static List<Entity> Markets(Entity ship)
    {
        var seen = new HashSet<int>();
        var list = new List<Entity>();

        void AddFrom(EntityManager manager)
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

    /// <summary>
    /// One load for a fleet-handed child. A player-issued goal (no parent) keeps the leaf fail messages.
    /// </summary>
    public static PlanResult HandedLeg(Entity ship, Goal goal, Entity source, Entity dest, string cargoId, ICargoable good, bool capBuyAtRequest)
    {
        bool handed = !string.IsNullOrEmpty(goal.ParentGoalId);
        long share = goal.UnitShare;
        long held = 0;
        if (ship.TryGetDataBlob<CargoStorageDB>(out var store))
            held = HeldUnits(store, good);

        if (handed && share > 0 && held == 0 && goal.Message == ShareInFlight)
            return PlanResult.Done("share delivered");

        if (!MarketBook.TryGet(source, cargoId, out var sell) || !MarketBook.TryGet(dest, cargoId, out var buy))
        {
            // People already aboard still need to land. A mid-route market refresh
            // retires relocation listings, so do not fail a player haul or close a
            // handed share while the hold is not empty.
            if (held > 0 && good is SpeciesCargo)
                return NextLeg(ship, source, dest, cargoId, good, capBuyAtRequest, handed ? share : 0, goal);
            return handed ? PlanResult.Done("share closed") : PlanResult.Fail("listing gone");
        }

        if (handed && held == 0 && (sell.SellQuantity <= 0 || buy.BuyQuantity <= 0))
            return PlanResult.Done("share closed");
        if (handed && held > 0 && buy.BuyQuantity <= 0 && good is not SpeciesCargo)
            return PlanResult.Done("share closed");

        var leg = NextLeg(ship, source, dest, cargoId, good, capBuyAtRequest, handed ? share : 0, goal);
        if (handed && share > 0 && held > 0 && leg.Status == GoalStatus.Active)
            return leg.WithMessage(ShareInFlight);
        return leg;
    }

    /// <summary>Cargo drop pods 1219: units of <paramref name="good"/> aboard, open or packed in drop pods.</summary>
    static long HeldUnits(CargoStorageDB store, ICargoable good)
    {
        long held = store.GetUnitsStored(good, includeEscro: false);
        if (PackedCargo.In(store, good) is { } packed)
            held += store.GetUnitsStored(packed, includeEscro: false) * packed.UnitsPerPack;
        return held;
    }

    /// <summary>
    /// Cargo drop pods 1219: the captain packs the goods in drop pods for this trip when the destination is the faction's own colony and
    /// unpacked cargo cannot go down there from this ship (no Spaceport, the shuttles do not reach). Decided at each load, so a
    /// Spaceport built later is used from the next trip on.
    /// </summary>
    static bool PacksForTrip(Entity ship, Entity dest, ICargoable good)
        => dest.FactionOwnerID == ship.FactionOwnerID && PackedCargo.CanPack(good) && !SurfaceLaunch.ReceivesUnpacked(ship, dest);

    public static PlanResult NextLeg(Entity ship, Entity source, Entity dest, string cargoId, ICargoable good, bool capBuyAtRequest = false, long unitShare = 0, Goal goal = null)
    {
        var store = ship.GetDataBlob<CargoStorageDB>();
        // Cargo drop pods 1219: goods aboard packed in drop pods go down first; they unpack at the destination, Spaceport or not.
        if (PackedCargo.In(store, good) is { } packed && store.GetUnitsStored(packed, includeEscro: false) is > 0 and var packs)
        {
            if (!MarketBook.TryGet(dest, cargoId, out var buyPacked))
                return PlanResult.Fail("listing gone");
            return ExchangeOrMove(ship, dest, cargoId, MarketSide.SellToMarket,
                Math.Min(packs * packed.UnitsPerPack, buyPacked.BuyQuantity), goal, packedInDropPods: true);
        }

        long held = store.GetUnitsStored(good, includeEscro: false);
        if (held > 0)
        {
            // Passengers already loaded are delivered to the goal destination even
            // if MigrationBook retired the relocation listings while en route.
            if (good is SpeciesCargo)
                return ExchangeOrMove(ship, dest, cargoId, MarketSide.SellToMarket, held, goal);

            if (!MarketBook.TryGet(dest, cargoId, out var buyHeld))
                return PlanResult.Fail("listing gone");
            return ExchangeOrMove(ship, dest, cargoId, MarketSide.SellToMarket, Math.Min(held, buyHeld.BuyQuantity), goal);
        }

        if (!MarketBook.TryGet(source, cargoId, out var sell) || !MarketBook.TryGet(dest, cargoId, out var buy))
            return PlanResult.Fail("listing gone");

        bool pack = PacksForTrip(ship, dest, good);
        long free = store.GetFreeUnitSpace(good);
        if (pack)
        {
            var packing = PackedCargo.In(store, good) ?? new PackedCargo(good);
            free = store.GetFreeUnitSpace(packing) * packing.UnitsPerPack;
        }
        long buyUnits = Math.Min(sell.SellQuantity, Math.Max(0, free));
        if (capBuyAtRequest)
            buyUnits = Math.Min(buyUnits, Math.Max(0, buy.BuyQuantity));
        if (unitShare > 0)
            buyUnits = Math.Min(buyUnits, unitShare);
        return ExchangeOrMove(ship, source, cargoId, MarketSide.BuyFromMarket, buyUnits, goal, pack);
    }

    /// <summary>
    /// <paramref name="packedInDropPods"/>: buying, the goods go aboard packed in drop pods; selling, the packed goods aboard go down
    /// (dropped from low orbit onto a colony with no Spaceport) and unpack.
    /// </summary>
    public static PlanResult ExchangeOrMove(Entity ship, Entity market, string cargoId, MarketSide side, long units, Goal goal = null,
        bool packedInDropPods = false)
    {
        if (market.Manager != ship.Manager)
            return JumpRoute.LegToward(ship, market, goal);

        if (MarketExchangeAction.InRange(ship, market)
            || (packedInDropPods && side == MarketSide.SellToMarket && DropPods.CanDrop(ship, market)))
            return PlanResult.Continue(MarketExchangeAction.Create(ship, market.Id, cargoId, side, units, packedInDropPods));

        // Drop pods need a low orbit over the colony: the same approach as Move goods, which parks there.
        if (packedInDropPods && side == MarketSide.SellToMarket)
        {
            if (!MoveGoodsPlan.TryMoveIntoRange(ship, market, out var moves, out var why, goal))
                return PlanResult.Fail(DropPods.WhyNot(ship, market, ship.FactionOwnerID) ?? (string.IsNullOrEmpty(why) ? "Out of range" : why));
            return PlanResult.Continue(moves);
        }

        if (!MovePlanner.TryBuildMoveActions(ship, market, out var actions, out var reason, goal) || actions.Count == 0)
            return PlanResult.Fail(string.IsNullOrEmpty(reason) ? "Out of range" : reason);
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
