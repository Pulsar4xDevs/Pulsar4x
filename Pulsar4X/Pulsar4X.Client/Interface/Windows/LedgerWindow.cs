using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The corporation ledger. Opened from the funds line in <see cref="StatusStrip"/> and the Finance button of <see cref="FunctionBar"/>.
/// Rows come from <see cref="FactionSnapshot.Transactions"/>, newest first.
/// </summary>
public class LedgerWindow : UniquePulsarGuiWindow<LedgerWindow>
{
    string? _flowPeriodId;

    LedgerWindow()
    {
    }

    internal static LedgerWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<LedgerWindow>(out var window))
            return window;

        return _uiState.AddUniqueWindow(new LedgerWindow());
    }

    internal override void Display()
    {
        if (!IsActive)
            return;

        ImGui.SetNextWindowSize(new Vector2(820, 520), ImGuiCond.FirstUseEver);
        using (var w = Window.Scope("Transactions", ref IsActive))
        {
            if (!w.Visible)
                return;

            var faction = _uiState.GameClient?.Galaxy.Faction;
            if (faction == null)
            {
                ImGui.TextUnformatted("No corporation.");
                return;
            }

            ImGui.TextUnformatted(faction.Name);
            if (faction.Funds < 0)
                Finances.ColouredText(Finances.BannerColour, "Balance " + LedgerTree.Money(faction.Funds));
            else
                ImGui.TextUnformatted("Balance " + LedgerTree.Money(faction.Funds));
            string exactBalance = Stringify.MoneyExactTip(faction.Funds, 2, CultureInfo.CurrentCulture);
            if (exactBalance.Length > 0 && ImGui.IsItemHovered())
                ImGui.SetTooltip(exactBalance);
            // The galaxy's faction is the player's own; NPC factions pay no wages and have no books here.
            Finances.Draw(faction);
            if (ImGui.CollapsingHeader(AssetsValuationLines.Heading + "###assets-valuation", ImGuiTreeNodeFlags.DefaultOpen))
            {
                if (faction.AssetsValuation == null)
                    ImGui.TextDisabled(AssetsValuationLines.Unavailable);
                else
                    DrawAssetsValuation(faction.AssetsValuation, "ledger");
            }
            ImGui.Separator();

            var years = LedgerTree.Build(faction.Transactions);
            if (ImGui.BeginTabBar("LedgerTabs"))
            {
                if (ImGui.BeginTabItem("Transactions"))
                {
                    DrawTransactions(faction.Transactions, _uiState.GameClient?.Galaxy.Time.GameDateTime ?? DateTime.MaxValue);
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("By month"))
                {
                    DrawStatement(years);
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("Flow"))
                {
                    DrawFlow(years);
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
        }
    }

    enum Period { Days30, Year, All }

    Period _period = Period.Days30;
    string _search = "";

    /// <summary>
    /// Every transaction in one table, newest first, for the last 30 days, this calendar year or all time, matching the search
    /// on description or category; the period's income, spending and net above it.
    /// </summary>
    void DrawTransactions(IReadOnlyList<LedgerEntrySnapshot> all, DateTime now)
    {
        foreach (var (period, label) in new[] { (Period.Days30, "Last 30 days"), (Period.Year, "This year"), (Period.All, "All") })
        {
            if (ImGui.RadioButton(label + "##ledger-period", _period == period))
                _period = period;
            ImGui.SameLine();
        }
        ImGui.SetNextItemWidth(Math.Min(220f, ImGui.GetContentRegionAvail().X));
        ImGui.InputTextWithHint("##ledger-search", "Search", ref _search, 64);

        DateTime from = _period switch
        {
            Period.Days30 => now.AddDays(-30),
            Period.Year => new DateTime(now.Year, 1, 1),
            _ => DateTime.MinValue,
        };
        string search = _search.Trim();
        var rows = all
            .Where(e => e.Date >= from)
            .Where(e => search.Length == 0
                || e.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || e.Category.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(e => e.Date)
            .ToList();

        decimal income = rows.Where(e => e.Amount > 0).Sum(e => e.Amount);
        decimal spent = rows.Where(e => e.Amount < 0).Sum(e => e.Amount);
        ImGui.TextUnformatted($"{rows.Count:N0} {(rows.Count == 1 ? "transaction" : "transactions")}   in {LedgerTree.Money(income)}   out {LedgerTree.Money(-spent)}   net ");
        ImGui.SameLine(0, 0);
        if (income + spent < 0)
            Finances.ColouredText(Finances.BannerColour, LedgerTree.Money(income + spent));
        else
            ImGui.TextUnformatted(LedgerTree.Money(income + spent));

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("##ledger-rows", 4, flags))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Date", ImGuiTableColumnFlags.None, 0.16f);
        ImGui.TableSetupColumn("Category", ImGuiTableColumnFlags.None, 0.18f);
        ImGui.TableSetupColumn("Description", ImGuiTableColumnFlags.None, 0.48f);
        ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.None, 0.18f);
        ImGui.TableHeadersRow();

        // Only the rows on screen are drawn; a long ledger stays cheap.
        unsafe
        {
            var clipper = new ImGuiListClipperPtr(ImGuiNative.ImGuiListClipper_ImGuiListClipper());
            clipper.Begin(rows.Count);
            while (clipper.Step())
            {
                for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var entry = rows[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(DateDisplay.FormatDate(entry.Date));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(entry.Category);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(entry.Description);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(entry.Count > 1 ? $"{entry.Description} ({entry.Count} trades)" : entry.Description);
                    ImGui.TableNextColumn();
                    string amount = LedgerTree.Money(entry.Amount);
                    if (entry.Amount < 0)
                        Finances.ColouredText(Finances.BannerColour, amount);
                    else
                        ImGui.TextUnformatted(amount);
                }
            }
            clipper.End();
            clipper.Destroy();
        }
        ImGui.EndTable();
    }

    /// <summary>The categories and Total in a table (build cost, then market price in brackets; the bank's
    /// ledger balance and liabilities indented and greyed under it), then the unscored population line.
    /// Also used by the scenario creator's start score.</summary>
    internal static void DrawAssetsValuation(AssetsValuationView valuation, string id)
    {
        ImGui.TextDisabled(AssetsValuationLines.ValueNote);
        if (ImGui.BeginTable("##assets-valuation-" + id, 2, ImGuiTableFlags.SizingFixedFit))
        {
            foreach (var row in AssetsValuationLines.Rows(valuation))
            {
                ImGui.TableNextColumn();
                if (row.Detail)
                {
                    ImGui.Indent();
                    ImGui.TextDisabled(row.Label);
                    ImGui.Unindent();
                    ImGui.TableNextColumn();
                    ImGui.TextDisabled(row.Amount);
                    continue;
                }
                ImGui.TextUnformatted(row.Label);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Amount);
            }
            ImGui.EndTable();
        }
        ImGui.TextDisabled(AssetsValuationLines.PopulationLine(valuation.PopulationHeadCount));
    }

    static void DrawStatement(IReadOnlyList<LedgerYearStatement> years)
    {
        if (years.Count == 0)
        {
            ImGui.TextUnformatted("No transactions.");
            return;
        }

        if (ImGui.BeginChild("LedgerTree", new Vector2(0, ImGui.GetContentRegionAvail().Y), ImGuiChildFlags.None))
        {
            for (int y = 0; y < years.Count; y++)
                DrawYear(years[y]);
        }
        ImGui.EndChild();
    }

    void DrawFlow(IReadOnlyList<LedgerYearStatement> years)
    {
        var periods = LedgerSankeyLayout.Periods(years);
        var period = LedgerSankeyLayout.Resolve(periods, _flowPeriodId);
        if (period != null)
            _flowPeriodId = period.Id;

        if (ImGui.BeginCombo("##flow-period", period?.Label ?? "No periods"))
        {
            foreach (var option in periods)
            {
                bool selected = period != null && option.Id == period.Id;
                if (ImGui.Selectable(option.Label + "###" + option.Id, selected))
                    _flowPeriodId = option.Id;
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }

        if (ImGui.BeginChild("LedgerFlow", new Vector2(0, ImGui.GetContentRegionAvail().Y), ImGuiChildFlags.None))
        {
            if (period == null)
                ImGui.TextUnformatted(LedgerSankeyLayout.EmptyMessage);
            else
                DrawSankey(period);
        }
        ImGui.EndChild();
    }

    static void DrawSankey(LedgerSankeyPeriod period)
    {
        var origin = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        if (avail.X < 1f)
            avail.X = 1f;
        if (avail.Y < 1f)
            avail.Y = 1f;
        ImGui.Dummy(avail);

        var diagram = LedgerSankeyLayout.Build(
            period.IncomeCategories,
            period.ExpenseCategories,
            period.IncomeTotal,
            period.ExpenseTotal,
            origin.X,
            origin.Y,
            avail.X,
            avail.Y,
            ImGui.CalcTextSize,
            LedgerTree.Money);

        if (diagram.IsEmpty)
        {
            ImGui.SetCursorScreenPos(origin);
            ImGui.TextUnformatted(diagram.EmptyMessage ?? LedgerSankeyLayout.EmptyMessage);
            return;
        }

        var draw = ImGui.GetWindowDrawList();
        foreach (var band in diagram.Bands)
        {
            uint colour = Colour(band.Kind, node: false);
            var poly = LedgerSankeyLayout.BandPolygon(band);
            for (int i = 0; i < poly.Length; i++)
                draw.PathLineTo(poly[i]);
            draw.PathFillConcave(colour);
        }

        foreach (var node in diagram.Nodes)
        {
            draw.AddRectFilled(
                new Vector2(node.X, node.Y),
                new Vector2(node.X + node.Width, node.Y + node.Height),
                Colour(node.Kind, node: true),
                3f);
        }

        foreach (var node in diagram.Nodes)
        {
            DrawNodeLabel(node);
        }

        if (ImGui.IsWindowHovered())
        {
            var mouse = ImGui.GetMousePos();
            var hit = diagram.HitTest(mouse.X, mouse.Y);
            if (hit != null)
            {
                ImGui.BeginTooltip();
                // The node labels are shortened; the tooltip has the exact amounts.
                foreach (var tip in LedgerSankeyLayout.TooltipLines(hit, a => a.ToString("C2", CultureInfo.CurrentCulture)))
                    ImGui.TextUnformatted(tip);
                ImGui.EndTooltip();
            }
        }
    }

    static uint Colour(LedgerSankeyBandKind kind, bool node)
        => Colour(kind switch
        {
            LedgerSankeyBandKind.Income => LedgerSankeyNodeKind.Income,
            LedgerSankeyBandKind.Expense => LedgerSankeyNodeKind.Expense,
            LedgerSankeyBandKind.NetSaved => LedgerSankeyNodeKind.NetSaved,
            _ => LedgerSankeyNodeKind.Shortfall,
        }, node);

    static void DrawNodeLabel(LedgerSankeyNode node)
    {
        float line = node.LabelLineHeight > 1f ? node.LabelLineHeight : ImGui.GetTextLineHeight();
        DrawAlignedLabel(node, node.FittedLabel, node.LabelY);
        DrawAlignedLabel(node, node.FittedAmount, node.LabelY + line);
    }

    static void DrawAlignedLabel(LedgerSankeyNode node, string text, float y)
    {
        if (string.IsNullOrEmpty(text))
            return;
        float x = node.LabelX;
        if (node.LabelAlignRight)
        {
            float w = ImGui.CalcTextSize(text).X;
            x = node.LabelX + Math.Max(0f, node.LabelMaxWidth - w);
        }
        ImGui.SetCursorScreenPos(new Vector2(x, y));
        ImGui.TextUnformatted(text);
    }

    static uint Colour(LedgerSankeyNodeKind kind, bool node)
    {
        Vector4 rgb = kind switch
        {
            LedgerSankeyNodeKind.Income => new Vector4(0.22f, 0.62f, 0.35f, 1f),
            LedgerSankeyNodeKind.Expense => new Vector4(0.78f, 0.28f, 0.26f, 1f),
            LedgerSankeyNodeKind.NetSaved => new Vector4(0.18f, 0.55f, 0.52f, 1f),
            LedgerSankeyNodeKind.Shortfall => new Vector4(0.78f, 0.52f, 0.20f, 1f),
            _ => new Vector4(0.32f, 0.40f, 0.52f, 1f),
        };
        if (node)
            return ImGui.ColorConvertFloat4ToU32(rgb);
        const float lift = 0.40f;
        var band = new Vector4(
            rgb.X + (1f - rgb.X) * lift,
            rgb.Y + (1f - rgb.Y) * lift,
            rgb.Z + (1f - rgb.Z) * lift,
            0.50f);
        return ImGui.ColorConvertFloat4ToU32(band);
    }

    static void DrawYear(LedgerYearStatement year)
    {
        bool open = ImGui.TreeNode(LedgerTree.StatementLabel(LedgerTree.YearLabel(year.Year), year.IncomeTotal, year.ExpenseTotal)
            + "###year-" + year.Year.ToString(CultureInfo.InvariantCulture));
        if (!open)
            return;

        DrawCategoryGroups(year.IncomeCategories, year.ExpenseCategories, "year-" + year.Year.ToString(CultureInfo.InvariantCulture));
        foreach (var month in year.Months)
            DrawMonth(month);
        ImGui.TreePop();
    }

    static void DrawMonth(LedgerMonthStatement month)
    {
        string id = month.Year.ToString(CultureInfo.InvariantCulture) + "-" + month.Month.ToString("00", CultureInfo.InvariantCulture);
        bool open = ImGui.TreeNode(LedgerTree.StatementLabel(LedgerTree.MonthLabel(month.MonthStart), month.IncomeTotal, month.ExpenseTotal)
            + "###month-" + id);
        if (!open)
            return;

        DrawCategoryGroups(month.IncomeCategories, month.ExpenseCategories, "month-" + id);
        ImGui.TreePop();
    }

    static void DrawCategoryGroups(
        IReadOnlyList<LedgerCategoryTotal> income,
        IReadOnlyList<LedgerCategoryTotal> expense,
        string idPrefix)
    {
        if (income.Count > 0)
        {
            ImGui.TextDisabled("Income");
            foreach (var category in income)
                DrawCategory(category, idPrefix);
        }
        if (expense.Count > 0)
        {
            ImGui.TextDisabled("Expense");
            foreach (var category in expense)
                DrawCategory(category, idPrefix);
        }
    }

    static void DrawCategory(LedgerCategoryTotal category, string idPrefix)
    {
        bool open = ImGui.TreeNode(LedgerTree.CategoryLine(category)
            + "###cat-" + idPrefix + "-" + category.Category + (category.Income ? "-in" : "-ex"));
        if (!open)
            return;

        if (ImGui.BeginTable("##entries-" + idPrefix + "-" + category.Category + (category.Income ? "-in" : "-ex"),
                3, Styles.TableFlags))
        {
            ImGui.TableSetupColumn("Date", ImGuiTableColumnFlags.WidthFixed,
                System.Math.Max(168f, ImGui.CalcTextSize(DateDisplay.WidestDateTimeSample()).X + 8f));
            ImGui.TableSetupColumn("Description", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthFixed, 120);
            ImGui.TableHeadersRow();
            foreach (var row in category.Entries)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(DateDisplay.FormatDateTime(row.Date));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Description);
                if (ImGui.IsItemHovered() && row.Description.Length > 0)
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(row.Description);
                    ImGui.EndTooltip();
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(LedgerTree.Money(row.Amount));
                string exact = Stringify.MoneyExactTip(row.Amount, 2, CultureInfo.CurrentCulture);
                if (exact.Length > 0 && ImGui.IsItemHovered())
                    ImGui.SetTooltip(exact);
            }
            ImGui.EndTable();
        }
        ImGui.TreePop();
    }

    /// <summary>The ledger's category column. Wages and research are billed once a month, on the 1st.</summary>
    public static string CategoryLabel(string category) => category switch
    {
        "InitialInvestment" => "Initial investment",
        "Research" => "Research (monthly)",
        "Trade" => "Trade",
        FactionSnapshot.WagesCategory => "Wages (monthly)",
        FactionSnapshot.StaffWagesCategory => "Staff wages (monthly)",
        FactionSnapshot.TaxCategory => "Tax",
        "CrewTransfer" => "Crew transfer",
        "Charter" => "Charter",
        _ => category
    };
}
