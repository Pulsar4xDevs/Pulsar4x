using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>Finance's Money page: the balance so far and where it is heading, what each month costs, and month by month.</summary>
public partial class LedgerWindow
{
    string? _flowMonthId;

    void MoneyPage(FactionSnapshot f, DateTime now)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        bool side = avail >= 820;
        float costsW = side ? MathF.Max(330, avail * 0.38f) : avail;

        if (Kit.BeginCard("fin-balance-chart", width: side ? avail - costsW - 10 : 0, padding: 16))
            BalanceChart(f, now);
        Kit.EndCard();
        if (side) ImGui.SameLine(0, 10);
        if (Kit.BeginCard("fin-costs-card", width: side ? costsW : 0, padding: 16))
            CostsCard(f, now);
        Kit.EndCard();

        if (Kit.BeginCard("fin-months", padding: 16))
            MonthsCard(f);
        Kit.EndCard();
    }

    // ---- The balance, so far and ahead ---------------------------------------------------------------------------

    /// <summary>
    /// The balance after each ledger line from <paramref name="from"/> to now, as steps, worked back from today's funds.
    /// </summary>
    internal static List<(DateTime At, decimal Balance)> BalanceHistory(IReadOnlyList<LedgerEntrySnapshot> lines, decimal funds, DateTime from, DateTime now)
    {
        var after = lines.Where(e => e.Date > from && e.Date <= now).OrderBy(e => e.Date).ToList();
        decimal balance = funds - after.Sum(e => e.Amount);
        var points = new List<(DateTime, decimal)> { (from, balance) };
        foreach (var e in after)
        {
            points.Add((e.Date, balance));
            balance += e.Amount;
            points.Add((e.Date, balance));
        }
        points.Add((now, balance));
        return points;
    }

    /// <summary>
    /// Where the balance heads if nothing new comes in: a month's running costs off on each payday (tax added, for a bloc),
    /// from now to <paramref name="until"/>.
    /// </summary>
    internal static List<(DateTime At, decimal Balance)> BalanceAhead(FactionSnapshot f, DateTime now, DateTime until)
    {
        var points = new List<(DateTime, decimal)> { (now, f.Funds) };
        decimal balance = f.Funds;
        var pay = f.NextPayday ?? new DateTime(now.Year, now.Month, 1).AddMonths(1);
        while (pay <= until && (f.RunningCostsPerMonth > 0 || f.TaxIncomePerMonth > 0))
        {
            points.Add((pay, balance));
            balance += f.TaxIncomePerMonth - f.RunningCostsPerMonth;
            points.Add((pay, balance));
            pay = pay.AddMonths(1);
        }
        points.Add((until, balance));
        return points;
    }

    static void BalanceChart(FactionSnapshot f, DateTime now)
    {
        DateTime first = f.Transactions.Count > 0 ? f.Transactions.Min(e => e.Date) : now;
        DateTime from = first > now.AddDays(-180) ? first : now.AddDays(-180);
        double pastDays = (now - from).TotalDays;
        DateTime until = now.AddDays(Math.Clamp(pastDays, 120, 365));
        var past = BalanceHistory(f.Transactions, f.Funds, from, now);
        var ahead = BalanceAhead(f, now, until);
        if (pastDays < 1)
            from = now.AddDays(-(until - now).TotalDays * 0.15);

        Kit.Eyebrow("BALANCE");
        ImGui.SameLine();
        // The key, in words.
        string keyPast = "so far", keyAhead = "if nothing new comes in";
        float keyW = 22 + Kit.Measure(keyPast, Kit.SmallPx).X + 18 + 22 + Kit.Measure(keyAhead, Kit.SmallPx).X;
        Kit.RightAlign(keyW);
        var kp = ImGui.GetCursorScreenPos() + new Vector2(0, 2);
        var dlKey = ImGui.GetWindowDrawList();
        dlKey.AddLine(kp + new Vector2(0, 8), kp + new Vector2(16, 8), Kit.U32(Kit.Accent), 2f);
        Kit.TextAt(kp + new Vector2(22, 0), keyPast, Kit.Muted, Kit.SmallPx);
        float x2 = 22 + Kit.Measure(keyPast, Kit.SmallPx).X + 18;
        Dashed(dlKey, kp + new Vector2(x2, 8), kp + new Vector2(x2 + 16, 8), Kit.U32(Kit.Muted), 1.5f);
        Kit.TextAt(kp + new Vector2(x2 + 22, 0), keyAhead, Kit.Muted, Kit.SmallPx);
        ImGui.Dummy(new Vector2(keyW, Kit.SmallPx));

        float w = ImGui.GetContentRegionAvail().X;
        const float h = 362;
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##balance-plot", new Vector2(w, h));
        bool hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();

        decimal hi = Math.Max(0, Math.Max(past.Max(p => p.Balance), ahead.Max(p => p.Balance)));
        decimal lo = Math.Min(0, Math.Min(past.Min(p => p.Balance), ahead.Min(p => p.Balance)));
        if (hi == lo) hi = lo + 1;
        hi += (hi - lo) * 0.08m;
        const float axisW = 70, bottomH = 20;
        var plotMin = origin + new Vector2(axisW, 6);
        var plotMax = origin + new Vector2(w, h - bottomH);
        double span = (until - from).TotalSeconds;
        Vector2 At(DateTime t, decimal b) => new(
            plotMin.X + (float)((t - from).TotalSeconds / span) * (plotMax.X - plotMin.X),
            plotMax.Y - (float)((b - lo) / (hi - lo)) * (plotMax.Y - plotMin.Y));

        // Guides: the top, the middle and zero, each with its amount.
        foreach (var g in new[] { hi - (hi - lo) * 0.08m, (hi + lo) / 2, 0m }.Distinct())
        {
            float y = At(now, g).Y;
            bool zero = g == 0;
            // A guide too close to the zero line would print over it.
            if (!zero && MathF.Abs(y - At(now, 0).Y) < 18) continue;
            bool danger = zero && ahead.Any(p => p.Balance < 0);
            if (danger) Dashed(dl, new Vector2(plotMin.X, y), new Vector2(plotMax.X, y), Kit.U32(Kit.Danger), 1.2f);
            else dl.AddLine(new Vector2(plotMin.X, y), new Vector2(plotMax.X, y), Kit.U32(Kit.Alpha(Kit.Line, zero ? 1f : 0.55f)), 1f);
            string label = Short(g);
            Kit.TextAt(new Vector2(origin.X + axisW - 10 - Kit.Measure(label, Kit.SmallPx).X, y - 8), label, danger ? Kit.Danger : Kit.Faint, Kit.SmallPx);
        }

        // Today.
        float todayX = At(now, 0).X;
        dl.AddLine(new Vector2(todayX, plotMin.Y), new Vector2(todayX, plotMax.Y), Kit.U32(Kit.Alpha(Kit.Muted, 0.5f)), 1f);
        Kit.TextAt(new Vector2(todayX - Kit.Measure("Today", Kit.SmallPx).X * 0.5f, plotMax.Y + 4), "Today", Kit.Muted, Kit.SmallPx);
        string fromLabel = from.ToString("MMM yyyy", CultureInfo.CurrentCulture), untilLabel = until.ToString("MMM yyyy", CultureInfo.CurrentCulture);
        if (todayX - plotMin.X > 120)
            Kit.TextAt(new Vector2(plotMin.X, plotMax.Y + 4), fromLabel, Kit.Faint, Kit.SmallPx);
        Kit.TextAt(new Vector2(plotMax.X - Kit.Measure(untilLabel, Kit.SmallPx).X, plotMax.Y + 4), untilLabel, Kit.Faint, Kit.SmallPx);

        // So far: a filled step line. Ahead: dashed.
        var pts = past.Select(p => At(p.At, p.Balance)).ToArray();
        float zeroY = At(now, 0).Y;
        for (int i = 1; i < pts.Length; i++)
            if (pts[i].X > pts[i - 1].X)
                dl.AddRectFilledMultiColor(new Vector2(pts[i - 1].X, MathF.Min(pts[i - 1].Y, zeroY)), new Vector2(pts[i].X, MathF.Max(pts[i - 1].Y, zeroY)),
                    Kit.U32(Kit.Alpha(Kit.Accent, 0.16f)), Kit.U32(Kit.Alpha(Kit.Accent, 0.16f)), Kit.U32(Kit.Alpha(Kit.Accent, 0.03f)), Kit.U32(Kit.Alpha(Kit.Accent, 0.03f)));
        for (int i = 1; i < pts.Length; i++)
            dl.AddLine(pts[i - 1], pts[i], Kit.U32(Kit.Accent), 2f);
        var apts = ahead.Select(p => At(p.At, p.Balance)).ToArray();
        for (int i = 1; i < apts.Length; i++)
            Dashed(dl, apts[i - 1], apts[i], Kit.U32(Kit.Muted), 1.5f);
        dl.AddCircleFilled(At(now, f.Funds), 4, Kit.U32(Kit.Accent));

        // Where it crosses zero, said in words.
        var broke = ahead.FirstOrDefault(p => p.Balance < 0);
        if (broke.At != default && f.Funds >= 0)
        {
            var bp = At(broke.At, 0);
            dl.AddCircleFilled(bp, 4, Kit.U32(Kit.Danger));
            string text = "First bill it can't pay: " + broke.At.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
            float tw = Kit.Measure(text, Kit.SmallPx).X;
            Kit.TextAt(new Vector2(MathF.Min(bp.X + 6, plotMax.X - tw), bp.Y - 20), text, Kit.Danger, Kit.SmallPx);
        }

        if (hovered)
        {
            float mx = Math.Clamp(ImGui.GetMousePos().X, plotMin.X, plotMax.X);
            var t = from.AddSeconds((mx - plotMin.X) / (plotMax.X - plotMin.X) * span);
            var series = t <= now ? past : ahead;
            decimal b = series.LastOrDefault(p => p.At <= t).Balance;
            dl.AddLine(new Vector2(mx, plotMin.Y), new Vector2(mx, plotMax.Y), Kit.U32(Kit.Alpha(Kit.Text, 0.25f)), 1f);
            Kit.Tip($"{DateDisplay.FormatDate(t)}\n{LedgerTree.Money(b)}{(t > now ? "  (if nothing new comes in)" : "")}");
        }
    }

    static void Dashed(ImDrawListPtr dl, Vector2 a, Vector2 b, uint col, float thickness)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 0.5f) return;
        var dir = d / len;
        const float on = 6, off = 4;
        for (float s = 0; s < len; s += on + off)
            dl.AddLine(a + dir * s, a + dir * MathF.Min(s + on, len), col, thickness);
    }

    // ---- What a month costs --------------------------------------------------------------------------------------

    static void CostsCard(FactionSnapshot f, DateTime now)
    {
        Kit.Eyebrow("EACH MONTH COSTS");
        Kit.Title(Short(f.RunningCostsPerMonth), Kit.HeroPx);
        Kit.Small(f.RunningCostsPerMonth > 0 ? $"{Short(f.RunningCostsPerDay)} a day, billed together on the 1st" : "Nothing costs anything yet.", Kit.Muted);
        ImGui.Dummy(new Vector2(0, 2));

        var details = new Dictionary<string, string>
        {
            ["Crew wages"] = f.CrewWagePerDay <= 0 && f.PayrollPerDay <= 0
                ? $"{f.CrewOnPayroll:N0} crew, not paid yet"
                : $"{f.CrewOnPayroll:N0} crew × {Short(f.CrewWagePerDay)} a day",
            ["Staff wages"] = f.StaffWagePerDay <= 0 && f.StaffWagesPerDay <= 0
                ? $"{f.StaffOnPayroll + f.CommutersOnPayroll:N0} staff, not paid yet"
                : $"{f.StaffOnPayroll + f.CommutersOnPayroll:N0} staff × {Stringify.Money(f.StaffWagePerDay, 2, CultureInfo.CurrentCulture)} a day"
                  + (f.CommutersOnPayroll > 0 ? $" ({f.CommutersOnPayroll:N0} commute)" : ""),
            ["Research labs"] = f.LabCostsPerMonth > 0 ? "labs researching today" : "no lab is researching",
        };
        decimal biggest = Math.Max(1m, CostParts(f).Max(c => c.Amount));
        int i = 0;
        foreach (var (name, amount, verb, act) in CostParts(f))
            CostRow("cost-" + i++, name, details[name], amount, (float)(amount / biggest), verb, act);

        // What came in over the last 30 days, by kind: the other side of the books.
        var came = f.Transactions.Where(e => e.Amount > 0 && e.Date > now.AddDays(-30))
            .GroupBy(e => e.Category).Select(g => (Kind: CategoryLabel(g.Key), Total: g.Sum(e => e.Amount)))
            .OrderByDescending(k => k.Total).ToList();
        Kit.Rule(10);
        Kit.Eyebrow("CAME IN, LAST 30 DAYS");
        if (f.TaxIncomePerMonth > 0)
            Line("Tax, every month", "+" + Short(f.TaxIncomePerMonth));
        if (came.Count == 0 && f.TaxIncomePerMonth <= 0)
            Kit.Small("Nothing. Selling goods at the market brings money in.", Kit.Faint);
        foreach (var (kind, total) in came.Take(4))
            Line(kind, "+" + Short(total));
    }

    static void Line(string name, string amount)
    {
        Kit.Label(name, Kit.Muted);
        ImGui.SameLine();
        Kit.RightAlign(Kit.Measure(amount, Kit.BodyPx).X);
        Kit.Label(amount, Kit.Success);
    }

    /// <summary>One cost: its name and amount, what makes it up, its share as a bar, and the window that changes it.</summary>
    static void CostRow(string id, string name, string detail, decimal amount, float share, string verb, Action act)
    {
        float w = ImGui.GetContentRegionAvail().X;
        var size = new Vector2(w, 62);
        bool clicked = Kit.BeginTile(id, size, out var min, out bool hovered);
        var dl = ImGui.GetWindowDrawList();
        Kit.TextAt(min + new Vector2(12, 9), name, Kit.Text);
        string value = Short(amount);
        Kit.TextAt(min + new Vector2(w - 12 - Kit.Measure(value, Kit.BodyPx).X, 9), value, Kit.Text);
        Kit.DrawBar(dl, min + new Vector2(12, 31), new Vector2(w - 24, 4), share, Kit.Muted);
        string action = verb + " ›";
        float aw = Kit.Measure(action, Kit.SmallPx).X;
        Kit.TextFit(min + new Vector2(12, 41), detail, w - 36 - aw, Kit.Faint, Kit.SmallPx);
        Kit.TextAt(min + new Vector2(w - 12 - aw, 41), action, hovered ? Kit.Accent : Kit.Muted, Kit.SmallPx);
        Kit.EndTile(min, size);
        Kit.Tip($"{verb}: change what drives this cost.");
        if (clicked) act();
    }

    // ---- Month by month ----------------------------------------------------------------------------------------------

    void MonthsCard(FactionSnapshot f)
    {
        var years = LedgerTree.Build(f.Transactions);
        var months = years.SelectMany(y => y.Months).OrderBy(m => m.MonthStart).TakeLast(12).ToList();
        Kit.Eyebrow("MONTH BY MONTH");
        if (months.Count == 0)
        {
            Kit.Small("No money has moved yet. Each month shows here once it has.", Kit.Faint);
            return;
        }
        var periods = LedgerSankeyLayout.Periods(years);
        var selected = LedgerSankeyLayout.Resolve(periods, _flowMonthId ?? LedgerSankeyLayout.MonthId(months[^1].Year, months[^1].Month));
        if (selected != null) _flowMonthId = selected.Id;

        float avail = ImGui.GetContentRegionAvail().X;
        bool side = avail >= 760;
        float barsW = side ? MathF.Min(avail * 0.42f, 64 * Math.Max(6, months.Count)) : avail;
        ImGui.BeginGroup();
        MonthBars(months, barsW);
        ImGui.EndGroup();
        if (side) ImGui.SameLine(0, 24);
        ImGui.BeginGroup();
        if (selected != null)
        {
            var month = months.FirstOrDefault(m => LedgerSankeyLayout.MonthId(m.Year, m.Month) == selected.Id);
            decimal net = selected.IncomeTotal + selected.ExpenseTotal;
            Kit.Label(selected.Label, Kit.Text, Kit.TitlePx);
            int lines = selected.IncomeCategories.Concat(selected.ExpenseCategories).Sum(c => c.Entries.Count);
            string see = $"See its {lines} {(lines == 1 ? "line" : "lines")}";
            float bw = Kit.Measure(see, Kit.SmallPx + 1).X + 30;
            ImGui.SameLine();
            Kit.RightAlign(bw);
            if (Kit.Button(see + "##fin-see-month", Kit.Tone.Secondary, null, bw, 26, px: Kit.SmallPx + 1))
                OpenMonth(selected.Year, selected.Month);
            Kit.Small($"{Short(selected.IncomeTotal)} came in  ·  {Short(-selected.ExpenseTotal)} went out  ·  " + (net >= 0 ? $"{Short(net)} better off" : $"{Short(-net)} worse off"),
                net >= 0 ? Kit.Muted : Kit.Danger);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##fin-flow", new Vector2(0, 190), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar))
                DrawSankey(selected);
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }
        ImGui.EndGroup();
    }

    void MonthBars(List<LedgerMonthStatement> months, float width)
    {
        const float h = 220, labelH = 22;
        var origin = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(width, h));
        var dl = ImGui.GetWindowDrawList();
        decimal scale = Math.Max(1m, months.Max(m => Math.Max(m.IncomeTotal, -m.ExpenseTotal)));
        // Wide columns while there are few months; twelve fill the width.
        float colW = MathF.Min(64, width / Math.Max(6, months.Count));
        float mid = origin.Y + (h - labelH) * 0.5f;
        float half = (h - labelH) * 0.5f - 8;
        dl.AddLine(new Vector2(origin.X, mid), new Vector2(origin.X + colW * months.Count, mid), Kit.U32(Kit.Line), 1f);
        for (int i = 0; i < months.Count; i++)
        {
            var m = months[i];
            string id = LedgerSankeyLayout.MonthId(m.Year, m.Month);
            var min = new Vector2(origin.X + i * colW, origin.Y);
            ImGui.SetCursorScreenPos(min);
            bool clicked = ImGui.InvisibleButton("##month-" + id, new Vector2(colW, h));
            bool hover = ImGui.IsItemHovered();
            bool sel = id == _flowMonthId;
            if (sel || hover)
                dl.AddRectFilled(min, min + new Vector2(colW, h), Kit.U32(sel ? Kit.Alpha(Kit.Accent, 0.10f) : Kit.SurfaceHover), 8f);
            if (sel)
                dl.AddRect(min, min + new Vector2(colW, h), Kit.U32(Kit.Alpha(Kit.Accent, 0.6f)), 8f);
            float bw = MathF.Min(26, colW * 0.5f);
            float cx = min.X + colW * 0.5f;
            float up = (float)(m.IncomeTotal / scale) * half;
            float down = (float)(-m.ExpenseTotal / scale) * half;
            if (up > 0) dl.AddRectFilled(new Vector2(cx - bw / 2, mid - MathF.Max(2, up)), new Vector2(cx + bw / 2, mid), Kit.U32(Kit.Teal), 3f);
            if (down > 0) dl.AddRectFilled(new Vector2(cx - bw / 2, mid), new Vector2(cx + bw / 2, mid + MathF.Max(2, down)), Kit.U32(Kit.Muted), 3f);
            string label = m.MonthStart.ToString(m.Month == 1 || i == 0 ? "MMM yy" : "MMM", CultureInfo.CurrentCulture);
            float lw = Kit.Measure(label, Kit.SmallPx).X;
            Kit.TextAt(new Vector2(cx - lw / 2, origin.Y + h - labelH + 4), label, sel ? Kit.Text : Kit.Faint, Kit.SmallPx);
            if (hover)
                Kit.Tip($"{LedgerTree.MonthLabel(m.MonthStart)}\n{LedgerTree.Money(m.IncomeTotal)} came in\n{LedgerTree.Money(-m.ExpenseTotal)} went out\nClick to see where it went.");
            if (clicked)
                _flowMonthId = id;
        }
        // The key under the bars.
        ImGui.SetCursorScreenPos(origin + new Vector2(0, h + 4));
        var k = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(k + new Vector2(0, 3), k + new Vector2(10, 13), Kit.U32(Kit.Teal), 2f);
        Kit.TextAt(k + new Vector2(16, 0), "came in", Kit.Muted, Kit.SmallPx);
        float x = 16 + Kit.Measure("came in", Kit.SmallPx).X + 16;
        dl.AddRectFilled(k + new Vector2(x, 3), k + new Vector2(x + 10, 13), Kit.U32(Kit.Muted), 2f);
        Kit.TextAt(k + new Vector2(x + 16, 0), "went out", Kit.Muted, Kit.SmallPx);
        ImGui.Dummy(new Vector2(width, Kit.SmallPx + 2));
    }

    // ---- The flow of one month: where the money came from and went ----------------------------------------------

    static void DrawSankey(LedgerSankeyPeriod period)
    {
        var origin = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        avail.X = MathF.Max(1f, avail.X);
        avail.Y = MathF.Max(1f, avail.Y);
        ImGui.Dummy(avail);

        var diagram = LedgerSankeyLayout.Build(period.IncomeCategories, period.ExpenseCategories, period.IncomeTotal, period.ExpenseTotal,
            origin.X, origin.Y, avail.X, avail.Y, t => Kit.Measure(t, Kit.SmallPx), LedgerTree.Money);
        if (diagram.IsEmpty)
        {
            Kit.TextAt(origin, diagram.EmptyMessage ?? LedgerSankeyLayout.EmptyMessage, Kit.Faint, Kit.SmallPx);
            return;
        }

        var draw = ImGui.GetWindowDrawList();
        foreach (var band in diagram.Bands)
        {
            var poly = LedgerSankeyLayout.BandPolygon(band);
            for (int i = 0; i < poly.Length; i++)
                draw.PathLineTo(poly[i]);
            draw.PathFillConcave(Colour(band.Kind, node: false));
        }
        foreach (var node in diagram.Nodes)
            draw.AddRectFilled(new Vector2(node.X, node.Y), new Vector2(node.X + node.Width, node.Y + node.Height), Colour(node.Kind, node: true), 3f);
        foreach (var node in diagram.Nodes)
        {
            float line = node.LabelLineHeight > 1f ? node.LabelLineHeight : Kit.SmallPx + 2;
            NodeLabel(node, node.FittedLabel, node.LabelY, Kit.Text);
            NodeLabel(node, node.FittedAmount, node.LabelY + line, Kit.Muted);
        }

        if (ImGui.IsWindowHovered() && diagram.HitTest(ImGui.GetMousePos().X, ImGui.GetMousePos().Y) is { } hit)
            Kit.Tip(string.Join("\n", LedgerSankeyLayout.TooltipLines(hit, a => a.ToString("C2", CultureInfo.CurrentCulture))));
    }

    static void NodeLabel(LedgerSankeyNode node, string text, float y, Vector4 colour)
    {
        if (string.IsNullOrEmpty(text))
            return;
        float x = node.LabelX;
        if (node.LabelAlignRight)
            x = node.LabelX + Math.Max(0f, node.LabelMaxWidth - Kit.Measure(text, Kit.SmallPx).X);
        Kit.TextAt(new Vector2(x, y), text, colour, Kit.SmallPx);
    }

    // Income teal, spending grey, money kept the accent, a shortfall the warning colour: colour that the labels name.
    static uint Colour(LedgerSankeyBandKind kind, bool node)
        => Colour(kind switch
        {
            LedgerSankeyBandKind.Income => LedgerSankeyNodeKind.Income,
            LedgerSankeyBandKind.Expense => LedgerSankeyNodeKind.Expense,
            LedgerSankeyBandKind.NetSaved => LedgerSankeyNodeKind.NetSaved,
            _ => LedgerSankeyNodeKind.Shortfall,
        }, node);

    static uint Colour(LedgerSankeyNodeKind kind, bool node)
    {
        var c = kind switch
        {
            LedgerSankeyNodeKind.Income => Kit.Teal,
            LedgerSankeyNodeKind.Expense => Kit.Muted,
            LedgerSankeyNodeKind.NetSaved => Kit.Accent,
            LedgerSankeyNodeKind.Shortfall => Kit.Warning,
            _ => Kit.Faint,
        };
        return Kit.U32(node ? c : Kit.Alpha(c, 0.28f));
    }
}
