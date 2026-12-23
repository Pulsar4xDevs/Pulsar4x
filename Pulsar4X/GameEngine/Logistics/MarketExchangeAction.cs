using System;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

public enum MarketSide
{
    BuyFromMarket,
    SellToMarket,
}

/// <summary>
/// One in-range exchange. The ship is the commanded entity. The market is mutated only after
/// <see cref="FactionStanceRules.CanTrade"/> succeeds. Does not move the ship and does not
/// enqueue a cargo transfer.
/// </summary>
public class MarketExchangeAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InteractWithExternalEntity;

    public override bool IsBlocking => true;

    public override string Name => "Market Exchange";

    public override string Details => _details;

    string _details = "";

    [JsonProperty]
    public int MarketEntityId { get; set; }

    [JsonProperty]
    public string CargoId { get; set; } = "";

    [JsonProperty]
    public MarketSide Side { get; set; }

    [JsonProperty]
    public long RequestedUnits { get; set; }

    /// <summary>
    /// Cargo drop pods 1219: the goods ride packed in drop pods (<see cref="PackedCargo"/>). Buying, they are packed as they go aboard,
    /// whole packs only; selling, the packs aboard go down (dropped from low orbit when the colony has no Spaceport) and unpack into
    /// the colony's stores. <see cref="RequestedUnits"/> stays in the goods' units.
    /// </summary>
    [JsonProperty]
    public bool Packed { get; set; }

    /// <summary>
    /// Drop pod parts 1224: buying packed, the shell the goods are packed in (<see cref="DropPods.ShellShare"/> for the trip's
    /// destination). The market's colony packs them out of its own drop pod parts, at no extra charge.
    /// </summary>
    [JsonProperty]
    public double ShellShare { get; set; } = Pulsar4X.Api.DropPodPacking.ShellShare;

    internal override Entity EntityCommanding => _entityCommanding!;

    public static MarketExchangeAction Create(Entity ship, int marketEntityId, string cargoId, MarketSide side, long units, bool packed = false,
        double shellShare = Pulsar4X.Api.DropPodPacking.ShellShare)
    {
        return new MarketExchangeAction
        {
            Packed = packed,
            ShellShare = shellShare,
            RequestingFactionGuid = ship.FactionOwnerID,
            EntityCommandingGuid = ship.Id,
            MarketEntityId = marketEntityId,
            CargoId = cargoId,
            Side = side,
            RequestedUnits = units,
            CreatedDate = ship.Manager.ManagerSubpulses.StarSysDateTime,
        };
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (_isFinished)
            return;
        if (_entityCommanding == null)
        {
            Fail("Cannot trade");
            return;
        }

        var game = _entityCommanding.Manager.Game;
        if (!game.GlobalManager.TryGetGlobalEntityById(MarketEntityId, out var market))
        {
            Fail("No listing");
            return;
        }

        int shipFaction = _entityCommanding.FactionOwnerID;
        int marketFaction = market.FactionOwnerID;
        if (!FactionStanceRules.CanTrade(game, shipFaction, marketFaction))
        {
            Fail("Trade is not mutual.");
            return;
        }

        bool drops = Packed && Side == MarketSide.SellToMarket && DropPods.CanDrop(_entityCommanding, market);
        if (!InRange(_entityCommanding, market) && !drops)
        {
            Fail("Out of range");
            return;
        }

        if (!TryResolve(game, shipFaction, CargoId, out var shipGood)
            || !TryResolve(game, marketFaction, CargoId, out var marketGood))
        {
            Fail("Unknown good");
            return;
        }

        bool colonists = shipGood is SpeciesCargo || marketGood is SpeciesCargo;
        if (colonists)
        {
            // Cross-faction boarding/landing is allowed when CanTrade already succeeded above.
            if (!(shipGood is SpeciesCargo shipPeople && marketGood is SpeciesCargo marketPeople)
                || shipPeople.SpeciesId != marketPeople.SpeciesId)
            {
                Fail("Unknown good");
                return;
            }
            if (!_entityCommanding.HasDataBlob<ColonyInfoDB>()
                && !market.HasDataBlob<ColonyInfoDB>())
            {
                Fail("People need a colony on one side.");
                return;
            }
        }

        MarketBook.TryGet(market, CargoId, out var listing);
        // Landing people already aboard does not need the dest listing to still
        // exist: a periodic refresh retires relocation offers mid-haul.
        if (listing == null && !(colonists && Side == MarketSide.SellToMarket))
        {
            Fail("No listing");
            return;
        }

        long requested = RequestedUnits < 0 ? 0 : RequestedUnits;
        long quantity;
        decimal price;
        Entity source;
        Entity dest;
        ICargoable sourceGood;
        ICargoable destGood;

        // A colony's people are not stock in its warehouse, so no bound reads the hold.
        // PassengerAdapter caps them once it knows which side is the colony.
        long marketStock = colonists ? long.MaxValue : MarketBook.Sellable(market, listing, marketGood);
        long shipFree = colonists ? long.MaxValue : FreeUnits(_entityCommanding, shipGood);
        long shipStock = colonists ? long.MaxValue : MarketBook.Stock(_entityCommanding, shipGood);
        long marketFree = colonists ? long.MaxValue : FreeUnits(market, marketGood);

        // Cargo drop pods 1219: the ship's side counted as packs, in the goods' units. Packs unpack at a colony whatever its room.
        PackedCargo? pack = null;
        if (Packed && !colonists && PackedCargo.CanPack(shipGood) && _entityCommanding.TryGetDataBlob<CargoStorageDB>(out var hold))
        {
            pack = PackedCargo.For(hold, shipGood, ShellShare);
            shipFree = FreeUnits(_entityCommanding, pack) * pack.UnitsPerPack;
            shipStock = MarketRun.PackedUnits(hold, shipGood);
            if (market.HasDataBlob<ColonyInfoDB>())
                marketFree = long.MaxValue;
        }

        if (Side == MarketSide.BuyFromMarket)
        {
            price = listing!.Ask;
            quantity = Min(
                requested,
                listing.SellQuantity,
                marketStock,
                shipFree);
            source = market;
            dest = _entityCommanding;
            sourceGood = marketGood;
            destGood = shipGood;
        }
        else if (Side == MarketSide.SellToMarket)
        {
            price = listing != null ? listing.Bid : 0;
            // Colonists already in the hold land up to requested; PassengerAdapter
            // clamps to remaining room. Do not require a live BuyQuantity.
            quantity = colonists
                ? requested
                : Min(
                    requested,
                    listing!.BuyQuantity,
                    shipStock,
                    marketFree);
            source = _entityCommanding;
            dest = market;
            sourceGood = shipGood;
            destGood = marketGood;
        }
        else
        {
            Fail("Nothing to exchange");
            return;
        }

        // An automatically managed market values a scrap or residue lot by its assay (industry progression plan §6 question 5):
        // it sells no cheaper than its pile melts for, and buys no dearer than the bid share of what the lot melts for.
        if (!colonists && Pulsar4X.Industry.ScrapRecycling.IsAssayed(sourceGood) && MarketSeat.ManagesMarket(market)
            && game.Factions.TryGetValue(marketFaction, out var marketOwner) && marketOwner.TryGetDataBlob<FactionInfoDB>(out var assayInfo)
            && source.TryGetDataBlob<CargoStorageDB>(out var lotStore))
            price = Pulsar4X.Industry.ScrapRecycling.AssayedPrice(game, assayInfo, sourceGood, Blends.Of(lotStore, sourceGood), price,
                marketSells: Side == MarketSide.BuyFromMarket);

        bool crossFaction = shipFaction != marketFaction;
        // An NPC ship buying from a market it does not run assays the lot itself, and passes a dear one by.
        if (!colonists && crossFaction && Side == MarketSide.BuyFromMarket
            && game.Factions.TryGetValue(shipFaction, out var assayOwner) && assayOwner.TryGetDataBlob<FactionInfoDB>(out var buyerInfo)
            && source.TryGetDataBlob<CargoStorageDB>(out var askedStore)
            && Pulsar4X.Industry.ScrapRecycling.OverAssay(game, buyerInfo, shipFaction, sourceGood, Blends.Of(askedStore, sourceGood), price))
        {
            Fail("The lot asks more than it melts for");
            return;
        }
        // Colonist fares are paid by migrants to the carrier on delivery; do not require the
        // destination or origin faction to afford a Bid/Ask up front.
        if (!colonists && crossFaction && price > 0)
        {
            int payer = Side == MarketSide.BuyFromMarket ? shipFaction : marketFaction;
            // Crew plan phase 5: the player cannot buy while its balance is negative; it can still sell.
            if (Pulsar4X.Factions.FactionSpending.IsBlocked(game, payer))
            {
                Fail(Pulsar4X.Factions.FactionSpending.FundsNegative);
                return;
            }
            quantity = Math.Min(quantity, Affordable(game, payer, price));
        }

        // Drop pod parts 1224: a packed load is no more than the colony has parts for; its industry head queues the rest.
        if (pack != null && Side == MarketSide.BuyFromMarket && market.TryGetDataBlob<CargoStorageDB>(out var packingStore))
        {
            long needed = quantity / pack.UnitsPerPack * pack.ShellKg;
            long parts = DropPods.PartsIn(packingStore);
            if (needed > parts)
            {
                Pulsar4X.Industry.IndustryTools.FeedPacking(market, needed);
                quantity = parts / pack.ShellKg * pack.UnitsPerPack;
                if (quantity <= 0)
                {
                    Fail(DropPods.PartsShortReason(market, needed));
                    return;
                }
            }
        }

        if (quantity <= 0)
        {
            Fail("Nothing to exchange");
            return;
        }

        if (!source.TryGetDataBlob<CargoStorageDB>(out var sourceStore)
            || !dest.TryGetDataBlob<CargoStorageDB>(out var destStore))
        {
            Fail("Nothing to exchange");
            return;
        }

        if (colonists)
        {
            // A colony's people are not in its warehouse, so the adapter decides the count.
            if (!TryPeople(shipFaction, marketFaction, sourceGood, source, dest, quantity,
                    out var colony, out var ship, out var people, out var landing, out var why))
            {
                // No passenger hold is a refusal the log can show. It is not a failed order:
                // nothing was asked of a hold the ship does not have.
                if (why == "The ship has no passenger capacity.")
                {
                    _details = why;
                    _isFinished = true;
                    return;
                }
                Fail(why);
                return;
            }

            long moved_People = Side == MarketSide.BuyFromMarket
                ? PassengerAdapter.Board(colony, ship, people, landing)
                : PassengerAdapter.Land(colony, ship, people, landing);
            if (moved_People <= 0)
            {
                Fail("Nothing to exchange");
                return;
            }

            if (listing != null)
            {
                if (Side == MarketSide.BuyFromMarket)
                    listing.SellQuantity = Math.Max(0, listing.SellQuantity - moved_People);
                else
                    listing.BuyQuantity = Math.Max(0, listing.BuyQuantity - moved_People);
            }

            // Migrants pay the carrier on delivery only. Credits are created as income for the
            // transporting faction; the exporter and the destination are not charged.
            if (Side == MarketSide.SellToMarket
                && SpeciesCargo.FareCreditsPerPerson > 0
                && game.Factions.TryGetValue(shipFaction, out var carrier)
                && carrier.TryGetDataBlob<FactionInfoDB>(out var carrierInfo))
            {
                decimal fare = SpeciesCargo.FareCreditsPerPerson * moved_People;
                carrierInfo.Money.AddIncome(atDateTime, TransactionCategory.Trade,
                    $"passenger fare {CargoId} {moved_People}", fare);
            }

            _details = $"{Side} {moved_People} {CargoId}";
            _isFinished = true;
            return;
        }

        var mix = pack == null && Blends.IsBlended(sourceGood) ? new System.Collections.Generic.Dictionary<string, double>(Blends.Of(sourceStore, sourceGood)) : null;
        long moved;
        if (pack != null && Side == MarketSide.BuyFromMarket)
            moved = BuyPacked(market, sourceStore, destStore, sourceGood, pack, quantity);
        else if (pack != null)
            moved = SellPacked(market, sourceStore, destStore, sourceGood, destGood, quantity, drops && SurfaceLaunch.Rate(_entityCommanding, market) <= 0);
        else
        {
            long removed = MarketBook.Take(source, sourceStore, sourceGood, quantity);
            // A blended good's lot carries the seller's shares into the buyer's pile.
            long added = Blends.Add(destStore, destGood, removed, mix);
            if (added < removed)
                sourceStore.AddCargoByUnit(sourceGood, removed - added);
            moved = added;
        }
        if (moved <= 0)
        {
            Fail("Nothing to exchange");
            return;
        }

        CargoTransferProcessor.UpdateMassFuelAndDeltaV(source);
        CargoTransferProcessor.UpdateMassFuelAndDeltaV(dest);

        // A packed sale goes in whole packs, so it can pass the request by part of one.
        if (Side == MarketSide.BuyFromMarket)
            listing.SellQuantity = Math.Max(0, listing.SellQuantity - moved);
        else
            listing.BuyQuantity = Math.Max(0, listing.BuyQuantity - moved);

        MarketHistory.RecordTrade(market, listing, price, moved);

        if (crossFaction
            && game.Factions.TryGetValue(shipFaction, out var shipFactionEntity)
            && game.Factions.TryGetValue(marketFaction, out var marketFactionEntity)
            && shipFactionEntity.TryGetDataBlob<FactionInfoDB>(out var shipInfo)
            && marketFactionEntity.TryGetDataBlob<FactionInfoDB>(out var marketInfo))
        {
            decimal amount = price * moved;
            string forShip = $"{CargoId} {moved} {marketFaction}";
            string forMarket = $"{CargoId} {moved} {shipFaction}";
            if (Side == MarketSide.BuyFromMarket)
            {
                shipInfo.Money.AddExpense(atDateTime, TransactionCategory.Trade, forShip, amount);
                marketInfo.Money.AddIncome(atDateTime, TransactionCategory.Trade, forMarket, amount);
                MarketSeat.GrantForSale(market, atDateTime, price);
            }
            else
            {
                marketInfo.Money.AddExpense(atDateTime, TransactionCategory.Trade, forMarket, amount);
                shipInfo.Money.AddIncome(atDateTime, TransactionCategory.Trade, forShip, amount);
            }
        }

        _details = $"{Side} {moved} {CargoId}";
        _isFinished = true;
    }

    internal override bool IsFinished() => _isFinished;

    internal override bool IsValidCommand(Game game)
    {
        return CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out _entityCommanding);
    }

    public override EntityAction Clone()
    {
        return new MarketExchangeAction
        {
            MarketEntityId = MarketEntityId,
            CargoId = CargoId,
            Side = Side,
            RequestedUnits = RequestedUnits,
            Packed = Packed,
            ShellShare = ShellShare,
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            ParentGoalId = ParentGoalId,
            UseActionLanes = UseActionLanes,
        };
    }

    void Fail(string message)
    {
        base.Fail(message);
        _details = message;
        _isFinished = true;
    }

    /// <summary>
    /// In range when some bay at either end reaches the other, either way (<see cref="SurfaceLaunch.Rate"/>: the Hohmann Δv, and the
    /// climb to orbit for a colony on the ground). <see cref="CargoTransferProcessor"/> stops a transfer when Δv is past that range.
    /// </summary>
    internal static bool InRange(Entity ship, Entity market)
    {
        if (!ship.HasDataBlob<CargoStorageDB>() || !market.HasDataBlob<CargoStorageDB>())
            return false;
        if (!ship.HasDataBlob<PositionDB>() || !market.HasDataBlob<PositionDB>())
            return false;

        return SurfaceLaunch.Rate(ship, market) > 0 || SurfaceLaunch.Rate(market, ship) > 0;
    }

    /// <summary>
    /// Pick the colony and the ship for one colonist exchange, then cap the count by the colony's
    /// population or its room and by the ship's passenger hold. A ship with no passenger capacity
    /// is a refusal, never an error.
    /// </summary>
    static bool TryPeople(int shipFaction, int marketFaction,
        ICargoable sourceGood, Entity source, Entity dest, long cap,
        out Entity colony, out Entity ship, out SpeciesCargo people,
        out long quantity, out string why)
    {
        colony = null!;
        ship = null!;
        people = null!;
        quantity = 0;
        why = "Nothing to exchange";

        ICargoable held = sourceGood;
        if (source.HasDataBlob<ColonyInfoDB>())
            colony = source;
        else if (source.HasDataBlob<ShipInfoDB>())
            ship = source;
        if (dest.HasDataBlob<ColonyInfoDB>())
            colony = dest;
        else if (dest.HasDataBlob<ShipInfoDB>())
            ship = dest;

        if (colony == null || ship == null)
        {
            why = "People need a colony on one side.";
            return false;
        }
        if (held is not SpeciesCargo passengers)
        {
            why = "Unknown good";
            return false;
        }
        // Keep one hold key per species: people already aboard under another faction's instance stay under it.
        people = ship.TryGetDataBlob<CargoStorageDB>(out var hold)
            ? (SpeciesCargo)SpeciesCargo.AsStoredIn(hold, passengers)
            : passengers;
        // Ship must be allowed to trade with the colony; market permission was checked earlier.
        var game = colony.Manager?.Game ?? ship.Manager?.Game;
        if (game == null
            || !FactionStanceRules.CanTrade(game, ship.FactionOwnerID, colony.FactionOwnerID)
            || ship.FactionOwnerID != shipFaction)
        {
            why = "Trade is not mutual.";
            return false;
        }

        if (ReferenceEquals(colony, source))
        {
            if (!PassengerAdapter.CanBoard(colony, ship, people, cap, out var boardable, out var reason))
            {
                why = reason;
                return false;
            }
            quantity = boardable;
            return true;
        }

        if (!PassengerAdapter.CanLand(colony, ship, people, cap, out var landing, out var landReason))
        {
            why = landReason;
            return false;
        }
        quantity = landing;
        return true;
    }

    static bool TryResolve(Game game, int factionId, string cargoId, out ICargoable cargo)
    {
        cargo = null!;
        if (string.IsNullOrEmpty(cargoId))
            return false;
        if (!game.Factions.TryGetValue(factionId, out var faction))
            return false;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return false;
        if (!info.Data.CargoGoods.Contains(cargoId) && !SpeciesCargo.EnsureKnown(game, factionId, cargoId))
            return false;
        var found = info.Data.CargoGoods.GetAny(cargoId);
        if (found == null)
            return false;
        cargo = found;
        return true;
    }

    /// <summary>
    /// Cargo drop pods 1219: takes whole packs' worth (at most <paramref name="units"/>) of <paramref name="goods"/> off the colony and
    /// puts them aboard packed. Returns the goods' units moved.
    /// </summary>
    static long BuyPacked(Entity market, CargoStorageDB colony, CargoStorageDB hold, ICargoable goods, PackedCargo pack, long units)
    {
        long packs = units / pack.UnitsPerPack;
        if (packs <= 0)
            return 0;
        long removed = MarketBook.Take(market, colony, goods, packs * pack.UnitsPerPack);
        long whole = removed / pack.UnitsPerPack;
        long added = hold.AddCargoByUnit(pack, whole);
        long back = removed - added * pack.UnitsPerPack;
        if (back > 0)
            colony.AddCargoByUnit(goods, back);
        DropPods.TakeParts(colony, added * pack.ShellKg);
        return added * pack.UnitsPerPack;
    }

    /// <summary>
    /// Cargo drop pods 1219: unpacks whole packs (enough for <paramref name="units"/> of the goods, rounded up) from the hold into the
    /// colony's stores as <paramref name="goods"/>, the market faction's own good (another faction's colony keeps its own library
    /// object); the shells are expended. <paramref name="dropped"/>: they came down by drop pod, so the shells become scrap
    /// there (the market's) and the colony view shows the landing.
    /// Returns the goods' units moved.
    /// </summary>
    long SellPacked(Entity market, CargoStorageDB hold, CargoStorageDB colony, ICargoable shipGood, ICargoable goods, long units, bool dropped)
    {
        long sold = 0;
        foreach (var pack in PackedCargo.All(hold, shipGood.ID))
        {
            if (sold >= units)
                break;
            long removed = hold.RemoveCargoByUnit(pack, (units - sold + pack.UnitsPerPack - 1) / pack.UnitsPerPack);
            long unpacked = DropPods.Unpack(colony, pack, removed, goods);
            if (dropped && unpacked > 0)
            {
                var leg = SurfaceLaunch.LegOf(_entityCommanding, market);
                DropPods.ScrapShells(market, pack, unpacked, leg.Atmosphere);
                DropPods.RecordLanding(market, pack, unpacked, false, leg);
            }
            sold += unpacked * pack.UnitsPerPack;
        }
        return sold;
    }

    static long FreeUnits(Entity entity, ICargoable cargo)
    {
        if (!entity.TryGetDataBlob<CargoStorageDB>(out var store))
            return 0;
        long space = store.GetFreeUnitSpace(cargo);
        return space < 0 ? 0 : space;
    }

    internal static long Affordable(Game game, int factionId, decimal price)
    {
        if (price <= 0)
            return 0;
        if (!game.Factions.TryGetValue(factionId, out var faction))
            return 0;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return 0;
        decimal funds = info.Money.GetCurrentFunds();
        if (funds <= 0)
            return 0;
        decimal raw = Math.Floor(funds / price);
        if (raw >= long.MaxValue)
            return long.MaxValue;
        return (long)raw;
    }

    static long Min(long a, long b, long c, long d)
    {
        long m = a < b ? a : b;
        if (c < m) m = c;
        if (d < m) m = d;
        return m < 0 ? 0 : m;
    }
}
