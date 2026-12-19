using System;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// One cargo id at one market. <see cref="CargoId"/> is <see cref="ICargoable.UniqueID"/>.
/// </summary>
public sealed class MarketListing
{
    public string CargoId = "";
    public long SellQuantity;
    public decimal Ask;
    public long BuyQuantity;
    public decimal Bid;
    public long Reserve;

    /// <summary>
    /// Set on the offers the periodic migration refresh posts so it can find and replace them
    /// without disturbing an ordinary listing for the same cargo id. Never set by hand.
    /// </summary>
    public bool Relocation;

    public MarketListing Copy() => new()
    {
        CargoId = CargoId,
        SellQuantity = SellQuantity,
        Ask = Ask,
        BuyQuantity = BuyQuantity,
        Bid = Bid,
        Reserve = Reserve,
        Relocation = Relocation,
    };
}

/// <summary>
/// Read and write a logistics office's book. Does not move cargo and does not run a processor.
/// </summary>
public static class MarketBook
{
    public static bool TryGet(Entity entity, string cargoId, out MarketListing listing)
    {
        listing = null!;
        if (string.IsNullOrEmpty(cargoId))
            return false;
        if (!entity.TryGetDataBlob<LogiBaseDB>(out var book))
            return false;
        if (!book.Listings.TryGetValue(cargoId, out var found))
            return false;
        listing = found;
        return true;
    }

    /// <summary>
    /// Replace the listing for <see cref="MarketListing.CargoId"/>.
    /// Rejects a negative quantity or price, an empty id, and a new id when the book is at capacity.
    /// </summary>
    public static bool SetListing(Entity entity, MarketListing listing)
    {
        if (listing == null || string.IsNullOrEmpty(listing.CargoId))
            return false;
        if (listing.SellQuantity < 0 || listing.BuyQuantity < 0 || listing.Reserve < 0)
            return false;
        if (listing.Ask < 0 || listing.Bid < 0)
            return false;
        if (!entity.TryGetDataBlob<LogiBaseDB>(out var book))
            return false;

        bool exists = book.Listings.TryGetValue(listing.CargoId, out var previous);
        // A relocation follows the population. It does not take one of the office's listing slots.
        // Replacing a relocation with an ordinary row does, and a full office rejects that.
        int occupied = 0;
        foreach (var row in book.Listings.Values)
        {
            if (!row.Relocation)
                occupied++;
        }
        bool consumesSlot = !listing.Relocation && (!exists || previous.Relocation);
        if (consumesSlot && occupied >= book.Capacity)
            return false;

        var stored = listing.Copy();
        book.Listings[listing.CargoId] = stored;
        if (!stored.Relocation)
            MarketHistory.RecordQuote(entity, stored);
        return true;
    }

    /// <summary>Drop one cargo id from the book. Missing ids are a no-op.</summary>
    public static void RemoveListing(Entity entity, string cargoId)
    {
        if (string.IsNullOrEmpty(cargoId))
            return;
        if (entity.TryGetDataBlob<LogiBaseDB>(out var book))
            book.Listings.Remove(cargoId);
    }

    /// <summary>
    /// Units of the item the entity holds for trade. A component design counts both storage forms
    /// (<see cref="CargoMath.GetUnitsStoredByDesign"/>: the design stack and loose instances), less instances a refit
    /// job has claimed (<see cref="ShipRefitJob.Reserved"/>), which are never sellable.
    /// </summary>
    public static long Stock(Entity entity, ICargoable cargo)
    {
        if (cargo == null || !entity.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        long units = storage.GetUnitsStoredByDesign(cargo, includeEscro: false);
        if (cargo is ComponentDesign design)
        {
            foreach (var (instance, count) in CargoMath.InstancesOf(storage, design))
                if (ShipRefitJob.Reserved(entity, instance.ID))
                    units -= count;
        }
        return Math.Max(0, units);
    }

    /// <summary>
    /// Removes up to <paramref name="units"/> of the item as <see cref="Stock"/> counts it: a component design from its
    /// stack first, then loose instances no refit has claimed (lowest id first). Returns the number removed.
    /// </summary>
    internal static long Take(Entity entity, CargoStorageDB storage, ICargoable cargo, long units)
    {
        if (units <= 0)
            return 0;
        long removed = storage.RemoveCargoByUnit(cargo, units);
        if (cargo is not ComponentDesign design)
            return removed;
        foreach (var (instance, count) in CargoMath.InstancesOf(storage, design))
        {
            if (removed >= units)
                break;
            if (!ShipRefitJob.Reserved(entity, instance.ID))
                removed += storage.RemoveCargoByUnit(instance, Math.Min(count, units - removed));
        }
        return removed;
    }

    public static long Sellable(Entity entity, MarketListing listing, ICargoable cargo)
    {
        if (listing == null || cargo == null)
            return 0;
        long stock;
        if (listing.Relocation && cargo is SpeciesCargo people
            && entity.TryGetDataBlob<ColonyInfoDB>(out var info))
        {
            info.Population.TryGetValue(people.SpeciesId, out stock);
        }
        else
        {
            stock = Stock(entity, cargo);
        }
        long hold = listing.Reserve;
        // With a market head seated, a sale never takes what the colony's queued jobs still need for their whole order
        // (RunMarketPlan.Needed), even when the listing was sized before the job was queued. Without one, only the
        // listing's reserve is held here (Jon, 7 Dec 2026).
        if (!listing.Relocation && GameEngine.People.MarketSeat.HasHead(entity))
            hold = Math.Max(hold, RunMarketPlan.Needed(entity, cargo.UniqueID));
        long sellable = stock - hold;
        return sellable > 0 ? sellable : 0;
    }
}
