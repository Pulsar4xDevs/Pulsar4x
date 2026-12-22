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
/// Finance, drawn with <see cref="Kit"/>. The headlines say how much there is, what a month costs, how long the money
/// lasts and when the next bill comes. Three pages under them: Money (the balance over time with where it is heading,
/// what each month costs with the window that changes each cost, and month by month), Ledger (every line, filtered by
/// period, kind and search) and Worth (what the company owns, each part one click from its window).
/// Opened from the funds in <see cref="StatusStrip"/> and the Finance button of <see cref="FunctionBar"/>.
/// </summary>
public partial class LedgerWindow : UniquePulsarGuiWindow<LedgerWindow>
{
    internal const string Title = "Finance";

    enum Page { Money, Ledger, Worth }
    Page _page = Page.Money;

    LedgerWindow()
    {
    }

    internal static LedgerWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<LedgerWindow>(out var window))
            return window;

        return _uiState.AddUniqueWindow(new LedgerWindow());
    }

    /// <summary>Opens Finance on its ledger, showing one month's lines.</summary>
    internal void OpenMonth(int year, int month)
    {
        _page = Page.Ledger;
        _period = Period.Month;
        _month = new DateTime(year, month, 1);
        _category = null;
        SetActive(true);
    }

    /// <summary>Test hook: which page shows.</summary>
    internal void SetPageForTest(int page) => _page = (Page)page;

    internal override void Display()
    {
        if (!IsActive)
            return;

        ImGui.SetNextWindowSize(new Vector2(980, 760), ImGuiCond.FirstUseEver);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
        using (var w = Window.Scope(Title, ref IsActive, _flags))
        {
            ImGui.PopStyleColor();
            if (!w.Visible)
                return;
            var galaxy = _uiState.GameClient?.Galaxy;
            var faction = galaxy?.Faction;
            Kit.PushBody();
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
            if (galaxy == null || faction == null)
                Kit.Empty("fin-none", Kit.Glyph.Coins, "No company", "Start or load a game to see its money.");
            else
                Content(faction, galaxy.Time.GameDateTime);
            ImGui.PopStyleVar(2);
            Kit.PopFont();
        }
    }

    void Content(FactionSnapshot f, DateTime now)
    {
        Kit.Title(Title, Kit.HeroPx);
        string[] pages = { "Money", "Ledger", "Worth" };
        var glyphs = new[] { Kit.Glyph.Coins, Kit.Glyph.List, Kit.Glyph.Layers };
        float segW = 6 + pages.Sum(p => Kit.Measure(p, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
        ImGui.SameLine();
        Kit.RightAlign(segW);
        int page = (int)_page;
        if (Kit.Segmented("fin-page", ref page, pages, glyphs))
            _page = (Page)page;

        Headlines(f, now);
        Warnings(f);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        if (ImGui.BeginChild("##fin-body", Vector2.Zero, ImGuiChildFlags.None, _page == Page.Ledger ? ImGuiWindowFlags.NoScrollbar : ImGuiWindowFlags.None))
        {
            switch (_page)
            {
                case Page.Money: MoneyPage(f, now); break;
                case Page.Ledger: LedgerPage(f, now); break;
                case Page.Worth: WorthPage(f); break;
            }
            if (_page != Page.Ledger)
                ImGui.Dummy(new Vector2(0, 8));
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    // ---- Words and numbers -------------------------------------------------------------------------------------------

    /// <summary>Money for a headline: "$671,150", "$25.00M", "-$3.40B".</summary>
    internal static string Short(decimal amount)
        => Math.Abs(amount) >= 1_000_000m ? LedgerTree.Money(amount) : Stringify.Money(amount, 0, CultureInfo.CurrentCulture);

    /// <summary>How long the money lasts: "no end in sight" (nothing costs anything), "gone now", "12 days", "about 4 months", "about 3.2 years".</summary>
    internal static string RunwayText(double? days)
    {
        if (days is not { } d || double.IsInfinity(d) || double.IsNaN(d)) return "no end";
        if (d <= 0) return "gone now";
        if (d < 1) return "under a day";
        if (d < 60) return Math.Floor(d) == 1 ? "1 day" : $"{Math.Floor(d):0} days";
        if (d < 730) return $"{d / 30.4:0} months";
        return $"{d / 365.25:0.#} years";
    }

    /// <summary>How worrying a runway is: below a month is danger, below three a warning, otherwise nothing to say.</summary>
    internal static Vector4? RunwayColour(double? days)
        => days is not { } d ? null : d < 30 ? Kit.Danger : d < 91 ? Kit.Warning : null;

    // ---- Headlines ---------------------------------------------------------------------------------------------------

    void Headlines(FactionSnapshot f, DateTime now)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        int columns = avail >= 700 ? 4 : 2;
        float width = (avail - (columns - 1) * 10) / columns;

        bool broke = f.Funds < 0;
        decimal free = f.Funds - f.AccruedThisMonth;
        if (Kit.StatTile("fin-balance", "Balance", Short(f.Funds),
                broke ? "below zero: spending is stopped" : f.AccruedThisMonth > 0 ? $"{Short(free)} free after this month's bill" : "nothing owed this month",
                broke ? Kit.Danger : Kit.Faint, Kit.Glyph.Coins, width, clickable: true))
            _page = Page.Ledger;
        Kit.Tip("The company's funds now. Click for every line of the ledger.");
        ImGui.SameLine(0, 10);

        if (Kit.StatTile("fin-costs", "Costs a month", Short(f.RunningCostsPerMonth),
                f.RunningCostsPerMonth > 0 ? "crew, staff and labs, billed on the 1st" : "nothing costs anything yet",
                Kit.Faint, Kit.Glyph.Down, width, clickable: true))
            _page = Page.Money;
        Kit.Tip("Crew wages, staff wages and research labs for this month. Click for what each part costs and where to change it.");
        if (columns == 4) ImGui.SameLine(0, 10);

        var runwayColour = broke ? Kit.Danger : RunwayColour(f.DaysUntilBroke);
        Kit.StatTile("fin-runway", "Lasts", RunwayText(broke ? 0 : f.DaysUntilBroke),
            f.DaysUntilBroke == null ? "nothing is being spent" : "if nothing new comes in",
            runwayColour ?? Kit.Faint, Kit.Glyph.Clock, width);
        Kit.Tip("(Funds less what is owed this month) divided by the running costs a day. Income is not counted.");
        ImGui.SameLine(0, 10);

        string when = f.NextPayday is { } pay ? pay.ToString("d MMM", CultureInfo.CurrentCulture) : "none";
        int daysTo = f.NextPayday is { } p2 ? Math.Max(0, (int)Math.Ceiling((p2 - now).TotalDays)) : 0;
        Kit.StatTile("fin-bill", "Next bill", when,
            f.NextPayday == null ? "nothing is billed" : $"in {(daysTo == 1 ? "1 day" : $"{daysTo} days")}: {Short(f.AccruedThisMonth)} owed so far",
            Kit.Faint, Kit.Glyph.Bell, width);
        Kit.Tip("Wages and research add up every day and are billed together on the 1st. If the funds can't cover the bill, the balance goes below zero and spending stops.");
    }

    /// <summary>Spending stopped, or the money running out soon: said in words, with the one thing to do about it.</summary>
    void Warnings(FactionSnapshot f)
    {
        if (f.Funds < 0 || f.SpendingBlocked)
        {
            string stopped = f.BlockedSpending.Count > 0
                ? string.Join(", ", f.BlockedSpending.Select((s, i) => i == 0 ? s : s.ToLowerInvariant()))
                : "Research, buying and building";
            if (Kit.Callout("fin-broke", Kit.Glyph.Warning, Kit.Danger, $"Spending is stopped: funds are {Short(f.Funds)}",
                    $"{stopped} wait until the balance is above zero again. Income still comes in: selling goods is the quickest way back.",
                    "Sell at the market"))
                MarketPanel.GetInstance().Open(null);
            return;
        }
        if (RunwayColour(f.DaysUntilBroke) is { } colour)
        {
            var (name, _, verb, act) = CostParts(f).OrderByDescending(c => c.Amount).First();
            if (Kit.Callout("fin-short", Kit.Glyph.Clock, colour, $"The money runs out in {RunwayText(f.DaysUntilBroke)}",
                    $"At today's costs and with nothing new coming in. {name} is the biggest cost; selling goods at the market also buys time.",
                    verb))
                act();
        }
    }

    /// <summary>What a month costs, part by part, each with the window that changes it.</summary>
    static IEnumerable<(string Name, decimal Amount, string Verb, Action Act)> CostParts(FactionSnapshot f)
    {
        yield return ("Crew wages", f.PayrollPerMonth, "Open fleets", () => FleetWindow.GetInstance().SetActive(true));
        yield return ("Staff wages", f.StaffWagesPerMonth, "Open workforce", () => PeoplePanel.GetInstance().Open(workforce: true));
        yield return ("Research labs", f.LabCostsPerMonth, "Open research", () => ResearchWindow.GetInstance().SetActive(true));
    }

    // ---- Ledger --------------------------------------------------------------------------------------------------

    enum Period { Days30, Year, All, Month }

    Period _period = Period.Days30;
    DateTime _month;
    string? _category;
    string _search = "";

    void LedgerPage(FactionSnapshot f, DateTime now)
    {
        // Period, the month when one was chosen, and the search.
        string[] periods = { "Last 30 days", "This year", "All time" };
        int period = _period == Period.Month ? -1 : (int)_period;
        if (Kit.Segmented("fin-period", ref period, periods))
        {
            _period = (Period)period;
            _category = null;
        }
        if (_period == Period.Month)
        {
            ImGui.SameLine();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3);
            if (Kit.Chip(_month.ToString("MMMM yyyy", CultureInfo.CurrentCulture) + "  ✕", true))
                _period = Period.Days30;
            Kit.Tip("Showing one month. Click to go back to the last 30 days.");
        }
        ImGui.SameLine();
        float searchW = MathF.Min(240, ImGui.GetContentRegionAvail().X);
        Kit.RightAlign(searchW);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 1);
        ImGui.SetNextItemWidth(searchW);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
        ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 6));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.InputTextWithHint("##fin-search", "Search the ledger", ref _search, 64);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(2);

        (DateTime from, DateTime to) = _period switch
        {
            Period.Days30 => (now.AddDays(-30), DateTime.MaxValue),
            Period.Year => (new DateTime(now.Year, 1, 1), DateTime.MaxValue),
            Period.Month => (_month, _month.AddMonths(1)),
            _ => (DateTime.MinValue, DateTime.MaxValue),
        };
        string search = _search.Trim();
        var inPeriod = f.Transactions
            .Where(e => e.Date >= from && e.Date < to)
            .Where(e => search.Length == 0
                || e.Description.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || CategoryLabel(e.Category).Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .ToList();

        // One chip per kind of line, with its total; a chip narrows the list to that kind.
        var kinds = inPeriod.GroupBy(e => e.Category)
            .Select(g => (Category: g.Key, Total: g.Sum(e => e.Amount), Count: g.Count()))
            .OrderByDescending(k => Math.Abs(k.Total)).ToList();
        if (_category != null && kinds.All(k => k.Category != _category))
            _category = null;
        if (kinds.Count > 1)
        {
            if (Kit.Chip("All kinds", _category == null, inPeriod.Count))
                _category = null;
            foreach (var k in kinds)
            {
                string label = $"{CategoryLabel(k.Category)}  {(k.Total >= 0 ? "+" : "")}{Short(k.Total)}";
                float w = Kit.Measure(label, Kit.SmallPx).X + 30;
                if (ImGui.GetContentRegionAvail().X > w + 10) ImGui.SameLine(0, 6);
                if (Kit.Chip(label + "##kind-" + k.Category, _category == k.Category))
                    _category = _category == k.Category ? null : k.Category;
                Kit.Tip($"{k.Count} {(k.Count == 1 ? "line" : "lines")}. Click to show only these.");
            }
        }

        var rows = inPeriod.Where(e => _category == null || e.Category == _category).OrderByDescending(e => e.Date).ToList();
        decimal income = rows.Where(e => e.Amount > 0).Sum(e => e.Amount);
        decimal spent = -rows.Where(e => e.Amount < 0).Sum(e => e.Amount);
        decimal net = income - spent;
        Kit.Small($"{rows.Count:N0} {(rows.Count == 1 ? "line" : "lines")}  ·  {Short(income)} came in  ·  {Short(spent)} went out  ·  ", Kit.Muted);
        ImGui.SameLine(0, 0);
        Kit.Small(net >= 0 ? $"{Short(net)} better off" : $"{Short(-net)} worse off", net >= 0 ? Kit.Muted : Kit.Danger);

        if (rows.Count == 0)
        {
            if (Kit.Empty("fin-ledger-empty", Kit.Glyph.List, "No lines here",
                    search.Length > 0 || _category != null ? "Nothing matches. Clear the search or pick another kind." : "No money moved in this period.",
                    _period != Period.All ? "Show all time" : null))
            {
                _period = Period.All;
                _category = null;
            }
            return;
        }
        LedgerTable(rows);
    }

    static void LedgerTable(List<LedgerEntrySnapshot> rows)
    {
        // A fixed child: the page is the same height however long the ledger is.
        float h = ImGui.GetContentRegionAvail().Y - 4;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 10));
        if (ImGui.BeginChild("##fin-ledger-rows", new Vector2(0, MathF.Max(160, h)), ImGuiChildFlags.Borders | ImGuiChildFlags.AlwaysUseWindowPadding))
        {
            var dl = ImGui.GetWindowDrawList();
            float w = ImGui.GetContentRegionAvail().X;
            const float rowH = 34;
            float dateW = 110, amountW = 130;
            string? lastDay = null;
            unsafe
            {
                var clipper = new ImGuiListClipperPtr(ImGuiNative.ImGuiListClipper_ImGuiListClipper());
                clipper.Begin(rows.Count, rowH);
                while (clipper.Step())
                {
                    for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var e = rows[i];
                        var at = ImGui.GetCursorScreenPos();
                        ImGui.InvisibleButton($"##row{i}", new Vector2(w, rowH));
                        bool hover = ImGui.IsItemHovered();
                        if (hover)
                            dl.AddRectFilled(at, at + new Vector2(w, rowH), Kit.U32(Kit.SurfaceHover), 6f);
                        else if (i > 0)
                            dl.AddLine(at, at + new Vector2(w, 0), Kit.U32(Kit.Alpha(Kit.Line, 0.6f)));
                        string day = DateDisplay.FormatDate(e.Date);
                        bool newDay = i == clipper.DisplayStart || day != lastDay;
                        lastDay = day;
                        float y = at.Y + (rowH - Kit.BodyPx) * 0.5f;
                        Kit.TextAt(new Vector2(at.X + 4, y + 1), day, newDay ? Kit.Muted : Kit.Alpha(Kit.Faint, 0.6f), Kit.SmallPx);

                        string kind = CategoryLabel(e.Category);
                        var kindSize = Kit.Measure(kind, Kit.SmallPx);
                        var pillMin = new Vector2(at.X + dateW, at.Y + (rowH - kindSize.Y - 6) * 0.5f);
                        dl.AddRectFilled(pillMin, pillMin + kindSize + new Vector2(16, 6), Kit.U32(Kit.Sunken), 8f);
                        Kit.TextAt(pillMin + new Vector2(8, 3), kind, Kit.Muted, Kit.SmallPx);

                        float descX = at.X + dateW + MathF.Max(120, kindSize.X + 28);
                        string desc = e.Count > 1 ? $"{e.Description}  ×{e.Count}" : e.Description;
                        Kit.TextFit(new Vector2(descX, y), desc, MathF.Max(40, at.X + w - amountW - descX - 10), Kit.Text);

                        string amount = (e.Amount > 0 ? "+" : "") + LedgerTree.Money(e.Amount);
                        float aw = Kit.Measure(amount, Kit.BodyPx).X;
                        Kit.TextAt(new Vector2(at.X + w - aw - 6, y), amount, e.Amount > 0 ? Kit.Success : Kit.Text);
                        if (hover)
                        {
                            string exact = Stringify.MoneyExactTip(e.Amount, 2, CultureInfo.CurrentCulture);
                            Kit.Tip($"{DateDisplay.FormatDateTime(e.Date)}\n{e.Description}{(e.Count > 1 ? $" ({e.Count} lines folded)" : "")}\n{(exact.Length > 0 ? exact : LedgerTree.Money(e.Amount))}");
                        }
                    }
                }
                clipper.End();
                clipper.Destroy();
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
    }

    // ---- Worth -------------------------------------------------------------------------------------------------------

    void WorthPage(FactionSnapshot f)
    {
        var v = f.AssetsValuation;
        if (v == null)
        {
            Kit.Empty("fin-worth-none", Kit.Glyph.Layers, "No valuation yet", "The company's assets could not be valued just now. It comes back once the game has run a moment.");
            return;
        }

        if (Kit.BeginCard("fin-worth-hero", padding: 18))
        {
            Kit.Eyebrow("WHAT THE COMPANY IS WORTH");
            Kit.Title(LedgerTree.Money(v.Total.Build), Kit.DisplayPx);
            Kit.Tip(Stringify.MoneyExactTip(v.Total.Build, 2, CultureInfo.CurrentCulture));
            Kit.Small($"to build it all again  ·  {LedgerTree.Money(v.Total.Market)} at today's market prices", Kit.Muted);
            Kit.Small($"Not counted: your {v.PopulationHeadCount.ToString("N0", CultureInfo.CurrentCulture)} people, who have no price yet.", Kit.Faint);
        }
        Kit.EndCard();

        var parts = new (string Name, AssetsValue Value, Kit.Glyph Glyph, string Note, string Verb, Action Act)[]
        {
            ("Bank", v.Bank, Kit.Glyph.Coins, $"{Short(v.LedgerBalance)} less {Short(v.AccruedWages + v.AccruedLabCosts)} owed this month", "Open the ledger", () => _page = Page.Ledger),
            ("Ships", v.Ships, Kit.Glyph.Rocket, "hulls and parts, at build cost", "Open fleets", () => FleetWindow.GetInstance().SetActive(true)),
            ("Installations", v.InstallationsAndComponents, Kit.Glyph.Grid, "buildings and parts at colonies", "Open production", () => ProductionPanel.GetInstance().SetActive(true)),
            ("Stock", v.Stockpiles, Kit.Glyph.Box, "goods in storage", "Open stock", () => StockPanel.GetInstance().SetActive(true)),
            ("In production", v.InProduction, Kit.Glyph.Wrench, "part-built jobs", "Open production", () => ProductionPanel.GetInstance().SetActive(true)),
            ("Tech", v.Tech, Kit.Glyph.Flask, "what the research cost", "Open research", () => ResearchWindow.GetInstance().SetActive(true)),
        };
        float avail = ImGui.GetContentRegionAvail().X;
        int columns = avail >= 760 ? 3 : 2;
        float tileW = (avail - (columns - 1) * 10) / columns;
        var size = new Vector2(tileW, 132);
        decimal total = Math.Max(1m, parts.Sum(p => Math.Max(0, p.Value.Build)));
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (i % columns != 0) ImGui.SameLine(0, 10);
            bool clicked = Kit.BeginTile("worth-" + i, size, out var min, out bool hovered);
            var dl = ImGui.GetWindowDrawList();
            dl.AddCircleFilled(min + new Vector2(28, 30), 15, Kit.U32(Kit.Alpha(Kit.Accent, 0.12f)));
            Kit.DrawGlyph(dl, part.Glyph, min + new Vector2(28, 30), 15, Kit.U32(Kit.Accent));
            Kit.TextAt(min + new Vector2(54, 14), part.Name.ToUpperInvariant(), Kit.Faint, Kit.SmallPx);
            Kit.TextFit(min + new Vector2(54, 30), LedgerTree.Money(part.Value.Build), tileW - 70, Kit.Text, Kit.TitlePx + 3);
            float share = (float)(Math.Max(0, part.Value.Build) / total);
            Kit.TextFit(min + new Vector2(16, 62), $"{share:P0} of the total  ·  {LedgerTree.Money(part.Value.Market)} at market", tileW - 32, Kit.Muted, Kit.SmallPx);
            Kit.DrawBar(dl, min + new Vector2(16, 82), new Vector2(tileW - 32, 5), share, Kit.Muted);
            Kit.TextFit(min + new Vector2(16, 98), part.Note, tileW - 32 - (hovered ? 110 : 0), Kit.Faint, Kit.SmallPx);
            if (hovered)
            {
                string verb = part.Verb + " ›";
                Kit.TextAt(min + new Vector2(tileW - 16 - Kit.Measure(verb, Kit.SmallPx).X, 98), verb, Kit.Accent, Kit.SmallPx);
            }
            Kit.EndTile(min, size);
            if (clicked) part.Act();
        }
        Kit.Small("Build cost is what it would take to make again; the market price is what it would fetch if sold.", Kit.Faint);
    }

    // ---- Shared statics ------------------------------------------------------------------------------------------------

    /// <summary>The categories and Total in a table (build cost, then market price in brackets; the bank's
    /// ledger balance and liabilities indented and greyed under it), then the unscored population line.
    /// Used by the scenario creator's start score.</summary>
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

    /// <summary>The ledger's name for a kind of line. Wages and research are billed once a month, on the 1st.</summary>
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
