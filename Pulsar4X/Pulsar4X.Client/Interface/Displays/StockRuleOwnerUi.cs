using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>Who set a stock rule, the administrator's recommendation, and passive producers at Make. No ImGui.</summary>
public static class StockRuleOwnerUi
{
    public const string Admin = "Admin";
    public const string You = "You";
    public const string ResetLabel = "Reset to admin";

    /// <summary>"Admin" or "You" for a rule; empty with no rule.</summary>
    public static string Tag(bool hasRule, bool adminSet) => !hasRule ? "" : adminSet ? Admin : You;

    public static string TagTip(bool adminSet) => adminSet
        ? "The colony administrator set this rule. Editing it makes it yours."
        : "You set this rule. The administrator leaves it alone.";

    /// <summary>The recommendation's bounds to draw as ghosted markers.</summary>
    public static IReadOnlyList<(WarehouseHandle Handle, long Value)> Ghosts(StockRecommendationView? rec)
    {
        var list = new List<(WarehouseHandle, long)>();
        if (rec == null)
            return list;
        if (rec.MarketMin is long buy) list.Add((WarehouseHandle.MarketMin, buy));
        if (rec.IndustryMin is long make) list.Add((WarehouseHandle.IndustryMin, make));
        if (rec.IndustryMax is long recycle) list.Add((WarehouseHandle.IndustryMax, recycle));
        if (rec.MarketMax is long sell) list.Add((WarehouseHandle.MarketMax, sell));
        return list;
    }

    /// <summary>The axis floor that keeps every ghosted marker on the slider; null with none.</summary>
    public static int? GhostAxis(StockRecommendationView? rec)
        => rec == null ? null : WarehouseStockUi.LayoutCeiling(0, 0, rec.IndustryMin, rec.MarketMax, rec.MarketMin, rec.IndustryMax);

    public static string RecommendationText(StockRecommendationView? rec)
    {
        if (rec == null)
            return "The administrator would set no rule for this good.";
        var parts = new List<string>();
        if (rec.IndustryMin is long make) parts.Add($"make {make:N0}");
        if (rec.MarketMin is long buy) parts.Add($"buy {buy:N0}");
        if (rec.MarketMax is long sell) parts.Add($"sell above {sell:N0}");
        if (rec.IndustryMax is long recycle) parts.Add($"recycle above {recycle:N0}");
        return "The administrator recommends " + string.Join(" · ", parts) + ".";
    }

    /// <summary>True when a rule needs an industry head: a Make on a good nothing makes passively, or a Recycle.</summary>
    public static bool NeedsIndustryHead(StockRuleView rule)
        => rule.IndustryMax != null || rule.IndustryMin != null && string.IsNullOrEmpty(rule.PassiveProducer);

    public static string PassiveMake(string producer, long make)
        => $"{producer}: makes it up to {make:N0}, pauses there and resumes below it. No industry head needed.";

    /// <summary>A passive good's state at its Make, or null when its Make says nothing.</summary>
    public static (string Word, string Why, bool Paused)? PassiveState(WarehouseStockRow row, long units)
    {
        if (!row.IsPassive || row.Min is not long make)
            return null;
        if (row.PassivePaused || units >= make)
            return ("Paused", $"{row.PassiveProducer}: paused at Make {make:N0}. Resumes below it.", true);
        return ("Producing", $"{row.PassiveProducer}: {make - units:N0} under Make, producing toward it.", false);
    }
}
