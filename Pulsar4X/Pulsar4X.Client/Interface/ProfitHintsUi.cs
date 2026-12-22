using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface;

/// <summary>One profit hint row, already formatted for display. Every string is non-null.</summary>
public readonly record struct ProfitHintRow(
    string Name, string SellPrice, string UnitCost, string Margin, string MarginPercent, string Demand, string Profit, string Buyer);

/// <summary>
/// Pure state, ordering, and formatting for the Market tab Profit hints panel. No ImGui.
/// Every string it returns is non-null, so it is safe for ImGui.TextUnformatted.
/// States reuse <see cref="PriceIntelState"/>: None, Locked, Empty, Ready.
/// </summary>
public static class ProfitHintsUi
{
    public const string EmptyMessage = "Nothing this colony can make now sells above its cost on this body.";
    public const string LockedFallback = "Profit hints are locked.";
    public const string NoneMessage = "Profit hints have not been read yet.";

    public static PriceIntelState StateOf(ProfitHintsView? view)
    {
        if (view == null)
            return PriceIntelState.None;
        if (!view.Unlocked)
            return PriceIntelState.Locked;
        if (view.Hints == null || view.Hints.Count == 0)
            return PriceIntelState.Empty;
        return PriceIntelState.Ready;
    }

    /// <summary>The line shown instead of a table: the Reason when locked or empty, else a fixed fallback.</summary>
    public static string Message(ProfitHintsView? view)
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

    /// <summary>
    /// Best first, the engine's order: expected profit (margin × demand, or the margin when demand is unknown),
    /// then margin, then name, then id. Re-sorted here so a cached or hand-made view still reads the same.
    /// </summary>
    public static IReadOnlyList<ProfitHint> Sort(IEnumerable<ProfitHint>? hints)
    {
        if (hints == null)
            return Array.Empty<ProfitHint>();
        return hints
            .Where(h => h != null)
            .OrderByDescending(h => h.EstimatedProfit ?? h.Margin)
            .ThenByDescending(h => h.Margin)
            .ThenBy(h => PriceIntelUi.Text(h.Name), StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => PriceIntelUi.Text(h.CargoId), StringComparer.Ordinal)
            .ToList();
    }

    public static string Percent(decimal? percent)
        => percent is decimal p ? p.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "—";

    public static ProfitHintRow Row(ProfitHint hint)
    {
        string name = PriceIntelUi.Text(hint.Name);
        if (name.Length == 0)
            name = PriceIntelUi.Text(hint.CargoId);
        return new ProfitHintRow(
            name,
            PriceIntelUi.Money(hint.SellPrice),
            PriceIntelUi.Money(hint.UnitCost),
            PriceIntelUi.SpreadText(hint.Margin),
            Percent(hint.MarginPercent),
            hint.Demand is long d ? PriceIntelUi.Quantity(d) : "?",
            hint.EstimatedProfit is decimal p ? PriceIntelUi.SpreadText(p) : "—",
            PriceIntelUi.Text(hint.Buyer));
    }

    /// <summary>"Not costed: Widget (missing prices), Gear (recipe cycle)", or "" when nothing was skipped.</summary>
    public static string SkippedLine(ProfitHintsView? view)
    {
        if (view?.Skipped == null || view.Skipped.Count == 0)
            return "";
        return "Not costed: " + string.Join(", ", view.Skipped.Select(PriceIntelUi.Text));
    }

    /// <summary>One chatter line for the market head card: the top hint, or the panel's own message.</summary>
    public static string HeadLine(ProfitHintsView? view)
    {
        var state = StateOf(view);
        if (state == PriceIntelState.None)
            return "";
        if (state != PriceIntelState.Ready)
            return "Profit hints: " + Message(view);
        var best = Row(Sort(view!.Hints)[0]);
        return "Profit hints: make " + best.Name + ", sells at " + best.SellPrice + " (" + best.Buyer + "), "
            + best.Margin + " a unit over cost.";
    }
}

/// <summary>
/// A read-on-demand cache for profit hints, like <see cref="PriceIntelCache"/>: one read per colony, again only on
/// <see cref="Refresh"/> or for a different game client. No polling.
/// </summary>
public sealed class ProfitHintsCache
{
    readonly Dictionary<int, ProfitHintsView> _views = new();
    object? _owner;

    /// <summary>How many times the fetch delegate has run, for tests.</summary>
    public int Fetches { get; private set; }

    public ProfitHintsView? Peek(object? owner, int colonyId)
    {
        if (!ReferenceEquals(owner, _owner))
            return null;
        return _views.TryGetValue(colonyId, out var view) ? view : null;
    }

    public ProfitHintsView Get(object? owner, int colonyId, Func<int, ProfitHintsView?> fetch)
        => Peek(owner, colonyId) ?? Refresh(owner, colonyId, fetch);

    /// <summary>Always reads again. A throw or a null result is stored as a locked result with a reason.</summary>
    public ProfitHintsView Refresh(object? owner, int colonyId, Func<int, ProfitHintsView?> fetch)
    {
        if (!ReferenceEquals(owner, _owner))
        {
            _views.Clear();
            _owner = owner;
        }

        ProfitHintsView view;
        Fetches++;
        try
        {
            view = fetch(colonyId) ?? ProfitHintsView.Locked(colonyId, "not connected");
        }
        catch (Exception ex)
        {
            view = ProfitHintsView.Locked(colonyId, "Could not read profit hints: " + ex.Message);
        }
        _views[colonyId] = view;
        return view;
    }
}
