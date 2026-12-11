using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface;

public enum PriceIntelState
{
    /// <summary>No result has been read yet (no client, or not fetched).</summary>
    None,
    /// <summary>Locked or an access error. <see cref="PriceIntelUi.Message"/> carries the Reason.</summary>
    Locked,
    /// <summary>Unlocked, but no partner quote beats this office.</summary>
    Empty,
    /// <summary>Unlocked with at least one good that has a better quote.</summary>
    Ready,
}

/// <summary>One quote row, already formatted for display. Every string is non-null.</summary>
public readonly record struct PriceIntelRow(string Colony, string Faction, string Price, string Quantity, string Spread);

/// <summary>
/// Pure sorting, spread, and formatting for the Market tab price-intel panel. No ImGui.
/// Every string it returns is non-null, so it is safe for ImGui.TextUnformatted
/// (a null or '%' string aborts native ImGui).
/// </summary>
public static class PriceIntelUi
{
    public const string EmptyMessage = "No same-body trade partner beats this office right now.";
    public const string LockedFallback = "Price intel is locked.";
    public const string NoneMessage = "Price intel has not been read yet.";

    public static string Text(string? value) => value ?? "";

    public static PriceIntelState StateOf(PriceIntelView? view)
    {
        if (view == null)
            return PriceIntelState.None;
        if (!view.Unlocked)
            return PriceIntelState.Locked;
        if (view.Goods == null || view.Goods.Count == 0)
            return PriceIntelState.Empty;
        return PriceIntelState.Ready;
    }

    /// <summary>The line shown instead of a table: the Reason when locked or empty, else a fixed fallback.</summary>
    public static string Message(PriceIntelView? view)
    {
        switch (StateOf(view))
        {
            case PriceIntelState.None:
                return NoneMessage;
            case PriceIntelState.Locked:
                return string.IsNullOrWhiteSpace(view!.Reason) ? LockedFallback : view.Reason!;
            case PriceIntelState.Empty:
                return string.IsNullOrWhiteSpace(view!.Reason) ? EmptyMessage : view.Reason!;
            default:
                return "";
        }
    }

    public static string Money(decimal? amount)
    {
        if (amount is not decimal value)
            return "—";
        return value.ToString("0.########", CultureInfo.InvariantCulture) + " cr";
    }

    /// <summary>A spread is a gain, so it carries a sign: "+1.5 cr". Zero has none.</summary>
    public static string SpreadText(decimal spread)
    {
        string body = Math.Abs(spread).ToString("0.########", CultureInfo.InvariantCulture) + " cr";
        if (spread > 0)
            return "+" + body;
        if (spread < 0)
            return "-" + body;
        return body;
    }

    public static string Quantity(long quantity) => quantity.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Goods by name (case-insensitive), then id, so the order is stable between refreshes.</summary>
    public static IReadOnlyList<PriceIntelGood> SortGoods(IEnumerable<PriceIntelGood>? goods)
    {
        if (goods == null)
            return Array.Empty<PriceIntelGood>();
        return goods
            .Where(g => g != null)
            .OrderBy(g => Text(g.Name), StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => Text(g.CargoId), StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Higher bids elsewhere: best (highest) price first, then widest spread, then name.</summary>
    public static IReadOnlyList<PriceIntelQuote> SortBids(IEnumerable<PriceIntelQuote>? quotes)
    {
        if (quotes == null)
            return Array.Empty<PriceIntelQuote>();
        return quotes
            .Where(q => q != null)
            .OrderByDescending(q => q.Price)
            .ThenByDescending(q => q.Spread)
            .ThenBy(q => Text(q.ColonyName), StringComparer.OrdinalIgnoreCase)
            .ThenBy(q => q.ColonyId)
            .ToList();
    }

    /// <summary>Cheaper asks elsewhere: best (lowest) price first, then widest spread, then name.</summary>
    public static IReadOnlyList<PriceIntelQuote> SortAsks(IEnumerable<PriceIntelQuote>? quotes)
    {
        if (quotes == null)
            return Array.Empty<PriceIntelQuote>();
        return quotes
            .Where(q => q != null)
            .OrderBy(q => q.Price)
            .ThenByDescending(q => q.Spread)
            .ThenBy(q => Text(q.ColonyName), StringComparer.OrdinalIgnoreCase)
            .ThenBy(q => q.ColonyId)
            .ToList();
    }

    public static PriceIntelRow Row(PriceIntelQuote quote) => new(
        Text(quote.ColonyName),
        Text(quote.FactionName),
        Money(quote.Price),
        Quantity(quote.Quantity),
        SpreadText(quote.Spread));

    /// <summary>The widest spread among a good's quotes, or null when it has none.</summary>
    public static decimal? BestSpread(PriceIntelGood good)
    {
        decimal? best = null;
        foreach (var quote in good.HigherBids ?? Array.Empty<PriceIntelQuote>())
            if (quote != null && (best == null || quote.Spread > best))
                best = quote.Spread;
        foreach (var quote in good.LowerAsks ?? Array.Empty<PriceIntelQuote>())
            if (quote != null && (best == null || quote.Spread > best))
                best = quote.Spread;
        return best;
    }

    /// <summary>"Iron  (our ask 12 cr, our bid —)" with the best spread when there is one.</summary>
    public static string GoodHeading(PriceIntelGood good)
    {
        string name = Text(good.Name);
        if (name.Length == 0)
            name = Text(good.CargoId);
        string text = name + "  (our ask " + Money(good.OurAsk) + ", our bid " + Money(good.OurBid) + ")";
        if (BestSpread(good) is decimal spread)
            text += "  best " + SpreadText(spread);
        return text;
    }

    /// <summary>A stable ImGui id suffix for a good, never null.</summary>
    public static string IdOf(PriceIntelGood good)
        => Text(good.CargoId).Length > 0 ? Text(good.CargoId) : Text(good.Name);
}

/// <summary>
/// A read-on-demand cache for price intel. It fetches a colony once, hands back the cached
/// result on every later frame, and fetches again only on <see cref="Refresh"/>, for a
/// different colony, or for a different game client. No polling.
/// </summary>
public sealed class PriceIntelCache
{
    readonly Dictionary<int, PriceIntelView> _views = new();
    object? _owner;

    /// <summary>How many times the fetch delegate has run, for tests.</summary>
    public int Fetches { get; private set; }

    /// <summary>The cached result, or null when this colony has not been read for this owner.</summary>
    public PriceIntelView? Peek(object? owner, int colonyId)
    {
        if (!ReferenceEquals(owner, _owner))
            return null;
        return _views.TryGetValue(colonyId, out var view) ? view : null;
    }

    /// <summary>The cached result; reads it once through <paramref name="fetch"/> when there is none.</summary>
    public PriceIntelView Get(object? owner, int colonyId, Func<int, PriceIntelView?> fetch)
        => Peek(owner, colonyId) ?? Refresh(owner, colonyId, fetch);

    /// <summary>Always reads again. A throw or a null result is stored as a locked result with a reason.</summary>
    public PriceIntelView Refresh(object? owner, int colonyId, Func<int, PriceIntelView?> fetch)
    {
        if (!ReferenceEquals(owner, _owner))
        {
            _views.Clear();
            _owner = owner;
        }

        PriceIntelView view;
        Fetches++;
        try
        {
            view = fetch(colonyId) ?? PriceIntelView.Locked(colonyId, "not connected");
        }
        catch (Exception ex)
        {
            view = PriceIntelView.Locked(colonyId, "Could not read price intel: " + ex.Message);
        }
        _views[colonyId] = view;
        return view;
    }

    public void Clear()
    {
        _views.Clear();
        _owner = null;
    }
}
