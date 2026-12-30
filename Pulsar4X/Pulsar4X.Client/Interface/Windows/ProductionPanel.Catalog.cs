using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>Add a job: what the line can make as a grid of tiles, then the chosen one's quantity, needs and Queue.</summary>
    public partial class ProductionPanel
    {
        string _search = "";
        string _category = "";
        bool _readyOnly;
        bool _hideObsolete = true;
        string? _designId;
        int _quantity = 1;
        /// <summary>How tall the chosen design's card was last frame: the grid above leaves it that much.</summary>
        float _configureH;
        bool _repeat;
        bool _autoInstall = QueueConstructionOnCompletion.Default;
        string? _queueRefusal;
        bool _scrollToDesign;
        /// <summary>What is installed at the place whose catalog is drawn this frame.</summary>
        InstalledCounts _installed = new(null, null);
        float _tileH = 88;

        private void ResetForms()
        {
            _designId = null;
            _quantity = 1;
            _repeat = false;
            _category = "";
            _search = "";
            _upgradeDesignId = null;
            _refitShipId = 0;
            ResetRefitParts();
        }

        static string Category(ConstructibleItemView design)
            => design.IsShipDesign ? "Ships" : design.IsMaterial ? "Materials" : design.ComponentType.Length > 0 ? design.ComponentType : "Other";

        static bool ReadyForOne(ConstructibleItemView design) => design.Costs.All(c => c.Available >= c.PerUnit);

        private void Catalog(Place place)
        {
            var line = place.Lines.First(l => l.Id == _lineId);
            var (colour, glyph) = LineLook(line);

            float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            Kit.IconTile(glyph, colour, 44);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Title($"Add a job to {line.Name}", Kit.HeroPx);
            float headerRight = ImGui.GetItemRectMax().X;
            if (ZeroGUi.LineBadge(line) is { Length: > 0 } badge)
            {
                ImGui.SameLine(0, 10);
                Kit.Pill(badge, Kit.Violet);
                headerRight = ImGui.GetItemRectMax().X;
                Kit.Tip(ZeroGUi.LineTip(line));
            }
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small($"{place.Name} · {LineRate(line):N0} industry pts/day · {line.Jobs.Count} job(s) already queued");
            headerRight = Math.Max(headerRight, ImGui.GetItemRectMax().X);
            // A yard's slip stands at the right of the header, or under the name where there is no room.
            float slipX = 0;
            if (line.IsShipyard)
            {
                slipX = right - LaunchLimitUi.SlipWidth(line.SlipSize);
                if (slipX < headerRight + 12)
                {
                    slipX = 0;
                    LaunchLimitUi.DrawSlip(line.SlipSize, YardLimit(place, line));
                }
            }
            ImGui.EndGroup();
            if (slipX > 0)
            {
                ImGui.SameLine(slipX - ImGui.GetWindowPos().X);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 8);
                LaunchLimitUi.DrawSlip(line.SlipSize, YardLimit(place, line));
            }

            if (line.Constructibles.Count == 0)
            {
                Kit.Empty("catalog-none", glyph, "Nothing to make yet", "This line cannot make anything your faction knows how to build.", height: 120);
                return;
            }

            // Search and the category chips.
            ImGui.PushFont(Styles.MediumFont, Kit.BodyPx);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12, 7));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Surface);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.SetNextItemWidth(Math.Min(320, ImGui.GetContentRegionAvail().X));
            ImGui.InputTextWithHint("##prod-design-search", "Search what this line makes", ref _search, 64);
            ImGui.PopStyleVar(3);
            ImGui.PopStyleColor(2);
            ImGui.PopFont();
            if (ObsoleteDesignUi.AnyObsolete(line.Constructibles, d => d.IsObsolete))
            {
                ImGui.SameLine(0, 16);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 5);
                bool show = !_hideObsolete;
                if (Kit.Toggle("##show-obsolete", "Show obsolete", ref show))
                    _hideObsolete = !show;
            }

            var pool = ObsoleteDesignUi.Visible(line.Constructibles, d => d.IsObsolete, _hideObsolete);
            var categories = pool.GroupBy(Category).OrderByDescending(g => g.Count()).ToList();
            float avail = ImGui.GetContentRegionAvail().X, used = 0;
            void Flow(float w)
            {
                if (used > 0 && used + w < avail) ImGui.SameLine(0, 8);
                else used = 0;
                used += w + 8;
            }
            Flow(60);
            if (Kit.Chip("All##cat-all", _category.Length == 0 && !_readyOnly, pool.Count))
            {
                _category = "";
                _readyOnly = false;
            }
            int ready = pool.Count(ReadyForOne);
            Flow(110);
            if (Kit.Chip("Inputs on hand##cat-ready", _readyOnly, ready, Kit.Success))
                _readyOnly = !_readyOnly;
            Kit.Tip("Only what this place holds every input for, for one.");
            if (categories.Count > 1)
                foreach (var group in categories)
                {
                    Flow(Kit.Measure(group.Key, Kit.SmallPx).X + 50);
                    if (Kit.Chip($"{group.Key}##cat-{group.Key}", _category == group.Key, group.Count()))
                        _category = _category == group.Key ? "" : group.Key;
                }

            string search = _search.Trim();
            var designs = pool
                .Where(d => _category.Length == 0 || Category(d) == _category)
                .Where(d => !_readyOnly || ReadyForOne(d))
                .Where(d => search.Length == 0 || d.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                            || d.TemplateName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                            || d.ComponentType.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                .ToList();
            var chosen = line.Constructibles.FirstOrDefault(d => d.DesignId == _designId);
            _installed = InstalledCounts.At(place.Entity, _uiState.GameClient?.Galaxy);

            // With a design chosen, the grid scrolls on its own above its panel, so the panel and its Queue button stay in view.
            if (chosen != null)
            {
                float gridH = Math.Max(170, ImGui.GetContentRegionAvail().Y - Math.Max(340, _configureH + 30));
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                if (ImGui.BeginChild("##catalog-grid", new Vector2(0, gridH)))
                {
                    DesignGrid(line, designs, colour);
                    _scrollToDesign = false;
                }
                ImGui.EndChild();
                ImGui.PopStyleColor();
            }
            else
                DesignGrid(line, designs, colour);

            if (chosen != null)
                Configure(place, line, chosen);
        }

        private void DesignGrid(ProductionLineView line, List<ConstructibleItemView> designs, Vector4 colour)
        {
            if (designs.Count == 0)
                Kit.Empty("catalog-empty", Kit.Glyph.Grid, "No match", "Nothing here matches the search and filters.", height: 110);
            float gridW = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((gridW + 10) / 230));
            float tileW = (gridW - (columns - 1) * 10) / columns;
            // Facilities carry a line for how many are installed here.
            _tileH = designs.Any(InstalledCounts.IsFacility) ? 104 : 88;
            for (int i = 0; i < designs.Count; i++)
            {
                if (i % columns != 0)
                    ImGui.SameLine(0, 10);
                DesignTile(line, designs[i], tileW, colour);
            }
        }

        private void DesignTile(ProductionLineView line, ConstructibleItemView design, float width, Vector4 colour)
        {
            var size = new Vector2(width, _tileH);
            bool selected = design.DesignId == _designId;
            bool clicked = Kit.BeginTile("##design-" + design.DesignId, size, out var min, out _, selected);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-design:" + design.DesignId);
            if (clicked)
            {
                if (_designId != design.DesignId)
                    _quantity = 1;
                _designId = design.DesignId;
                _scrollToDesign = true;
            }
            // Choosing a design puts the grid in its own scroll area, so the chosen tile is brought back into view there.
            if (selected && _scrollToDesign && !ImGui.IsItemVisible())
                ImGui.SetScrollHereY(0.5f);
            DesignTip(line, design);

            var dl = ImGui.GetWindowDrawList();
            float inner = width - 28;
            var ink = design.IsObsolete ? Kit.Faint : Kit.Text;
            // The efficiency stands in the upper right corner, beside the check mark of the chosen design.
            string efficiency = EfficiencyText(design);
            float pillW = Kit.Measure(efficiency, Kit.SmallPx).X + 16;
            float pillX = width - 10 - pillW - (selected ? 22 : 0);
            ImGui.SetCursorScreenPos(min + new Vector2(pillX, 8));
            Kit.Pill(efficiency, EfficiencyColour(design) ?? Kit.Muted);
            Kit.TextFit(min + new Vector2(14, 12), ObsoleteDesignUi.Label(design.Name, design.IsObsolete), pillX - 14 - 8, ink, Kit.BodyPx);
            string sub = design.TemplateName.Length > 0 && design.TemplateName != design.Name ? design.TemplateName : Category(design);
            if (design.OutputAmount > 1)
                sub += $" · makes {design.OutputAmount}";
            // The zero-G tag stands at the right of the second row.
            string tag = ZeroGUi.RecipeTag(line, design);
            float tagW = tag.Length > 0 ? Kit.Measure(tag, Kit.SmallPx).X + 8 : 0;
            // A ship says what it weighs, to set against the slip limit above; red when that is too much for it.
            bool ship = design.IsShipDesign && design.Mass > 0;
            Kit.TextFit(min + new Vector2(14, 31), ship ? LaunchLimitUi.Tonnes(design.Mass) : sub, inner - tagW,
                !ship ? Kit.Faint : design.OverSlip ? Kit.Danger : Kit.Muted, ship ? Kit.BodyPx : Kit.SmallPx);
            if (tag.Length > 0)
                Kit.TextAt(min + new Vector2(width - 14 - tagW + 8, 31), tag, line.IsZeroG ? Kit.Violet : Kit.Faint, Kit.SmallPx);

            if (InstalledCounts.IsFacility(design))
                Kit.TextFit(min + new Vector2(14, 49), _installed.Text(design.DesignId), inner,
                    _installed.Count(design.DesignId) > 0 ? Kit.Accent : Kit.Faint, Kit.SmallPx);

            // Bottom row: how long one takes, and in the right corner whether the inputs for one are here.
            var row = min + new Vector2(14, size.Y - 14 - Kit.SmallPx);
            Kit.DrawGlyph(dl, Kit.Glyph.Clock, row + new Vector2(6, 7), 12, Kit.U32(Kit.Muted));
            string time = DesignRate(design) > 0 ? Short(design.IndustryPointsPerUnit / DesignRate(design)) : "-";
            Kit.TextAt(row + new Vector2(17, 0), time, Kit.Muted, Kit.SmallPx);
            string status;
            Vector4 statusColour;
            if (design.OverSlip) { status = "too big for the slip"; statusColour = Kit.Danger; }
            else if (ReadyForOne(design)) { status = "inputs on hand"; statusColour = Kit.Success; }
            else
            {
                status = "short: " + string.Join(", ", design.Costs.Where(c => c.Available < c.PerUnit).Select(c => c.Name));
                statusColour = Kit.Warning;
            }
            status = Kit.Fit(status, inner - 17 - Kit.Measure(time, Kit.SmallPx).X - 14 - 13, Kit.SmallPx);
            float statusX = min.X + width - 14 - Kit.Measure(status, Kit.SmallPx).X;
            Kit.TextAt(new Vector2(statusX, row.Y), status, Kit.Alpha(statusColour, 0.95f), Kit.SmallPx);
            dl.AddCircleFilled(new Vector2(statusX - 9, row.Y + 8), 3.5f, Kit.U32(statusColour));
            if (selected)
            {
                var c = min + new Vector2(width - 18, 18);
                dl.AddCircleFilled(c, 9, Kit.U32(Kit.Accent));
                Kit.DrawGlyph(dl, Kit.Glyph.Check, c, 10, Kit.U32(Kit.Canvas));
            }
            Kit.EndTile(min, size);
        }

        /// <summary>
        /// A design on hover: what it is in a sentence, its inputs for one as bars (the short ones first), and what queueing it
        /// means now. The whole description is in the panel that a click opens.
        /// </summary>
        private void DesignTip(ProductionLineView line, ConstructibleItemView design)
        {
            string kind = design.TemplateName.Length > 0 && design.TemplateName != design.Name ? design.TemplateName : Category(design);
            if (!Kit.BeginBarTip(kind, design.Name, null, Kit.TitlePx, Gist(design.Description)))
                return;
            const int rows = 6;
            var inputs = design.Costs.OrderBy(c => c.PerUnit > 0 ? Math.Min(1.0, c.Available / (double)c.PerUnit) : 1).ToList();
            // Never "+1 more": that input takes the same room itself.
            int shown = inputs.Count <= rows + 1 ? inputs.Count : rows;
            foreach (var cost in inputs.Take(shown))
            {
                var status = ClassifyHaveNeed(cost.Available, cost.PerUnit);
                Kit.BarTipRow(cost.Name, status == HaveNeedStatus.Enough ? $"{cost.PerUnit:N0}" : $"{Math.Max(0, cost.Available):N0} of {cost.PerUnit:N0}",
                    cost.PerUnit > 0 ? (float)(Math.Max(0, cost.Available) / (double)cost.PerUnit) : 1f,
                    status switch { HaveNeedStatus.Enough => null, HaveNeedStatus.Partial => Kit.Warning, _ => Kit.Danger });
            }
            if (inputs.Count > shown)
                Kit.Small($"and {inputs.Count - shown} more" + (inputs.Skip(shown).All(c => c.Available >= c.PerUnit) ? ", all here" : ""), Kit.Faint);
            if (InstalledCounts.IsFacility(design))
            {
                Kit.Rule(2);
                Kit.TipRow("Installed here", $"{_installed.Count(design.DesignId):N0}", Kit.Text, Kit.Text);
                if (_installed.OthersText(design.DesignId, design.TemplateName) is { Length: > 0 } others)
                    Kit.Wrapped(others, Kit.Muted, Kit.SmallPx, 300);
            }
            EfficiencyRows(design);
            Kit.EndBarTip(DesignAdvice(design), DesignFacts(line, design));
        }

        internal static string EfficiencyText(ConstructibleItemView design) => $"{Math.Round(design.Efficiency * 100):0}%";

        /// <summary>Green above 100%, yellow below, red under half; none at 100%.</summary>
        static Vector4? EfficiencyColour(ConstructibleItemView design) => Math.Round(design.Efficiency * 100) switch
        {
            > 100 => Kit.Success,
            100 => null,
            >= 50 => Kit.Warning,
            _ => Kit.Danger,
        };

        /// <summary>"+5%", "-50%": what one part does to the rate on its own.</summary>
        internal static string PartText(EfficiencyPart part)
        {
            double percent = Math.Round((part.Factor - 1) * 100, 1);
            return (percent > 0 ? "+" : "") + percent.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "%";
        }

        /// <summary>In a design's tooltip: its efficiency, and each thing that gains or costs some.</summary>
        private static void EfficiencyRows(ConstructibleItemView design)
        {
            Kit.Rule(2);
            Kit.TipRow("Efficiency", EfficiencyText(design), Kit.Text, EfficiencyColour(design) ?? Kit.Text);
            foreach (var part in design.EfficiencyParts)
                Kit.TipRow(part.Name, PartText(part), Kit.Muted, part.Factor > 1 ? Kit.Success : Kit.Warning);
            if (design.EfficiencyParts.Count == 0)
                Kit.Small("Nothing speeds this line up or slows it down.", Kit.Faint);
            else if (design.EfficiencyParts.Count > 1)
                Kit.Small("Each one multiplies the others.", Kit.Faint);
        }

        /// <summary>The first sentence of a description without what stands in brackets, cut at a comma or a word when even that is long.</summary>
        internal static string Gist(string description)
        {
            const int most = 150;
            string text = Regex.Replace(description.Trim().Split('\n')[0], @"\s*\([^()]*\)", "").Trim();
            var end = Regex.Match(text, @"(?<!\b(e\.g|i\.e|etc|vs|approx))[.!?](?=\s+[A-Z0-9])");
            if (end.Success)
                text = text[..(end.Index + 1)];
            if (text.Length <= most)
                return text;
            int clause = text.LastIndexOfAny(new[] { ',', ';', ':' }, most), word = text.LastIndexOf(' ', most);
            return text[..(clause > most / 2 ? clause : word > 0 ? word : most)] + "...";
        }

        /// <summary>What queueing one would do now: refused, started at once, or waiting for which inputs.</summary>
        internal static string DesignAdvice(ConstructibleItemView design)
        {
            if (design.IsObsolete)
                return ObsoleteDesignUi.QueueRefusal;
            if (design.OverSlip)
                return Gist(design.SlipReason); // the climb that sets it is on the yard
            if (design.WaitReason.Length > 0)
                return "The job will wait. " + design.WaitReason + ".";
            var missing = design.Costs.Where(c => c.Available < c.PerUnit).ToList();
            if (missing.Count == 0)
                return design.Costs.Count == 0 ? "Needs no inputs." : "Everything for one is here.";
            var bring = missing.Where(c => !c.CanProduce).ToList();
            return bring.Count > 0 ? $"Bring in or buy {Names(bring)}: none of your lines make {(bring.Count == 1 ? "it" : "them")}."
                : $"The job will wait for {Names(missing)}.";

            static string Names(List<IndustryCostItem> items)
                => items.Count == 1 ? items[0].Name : items.Count == 2 ? $"{items[0].Name} and {items[1].Name}" : $"{items[0].Name}, {items[1].Name} and {items.Count - 2} more";
        }

        /// <summary>The time, output, crew and zero-G of one job, in a line.</summary>
        private static string DesignFacts(ProductionLineView line, ConstructibleItemView design)
        {
            var facts = new List<string>();
            if (DesignRate(design) > 0)
            {
                double days = design.IndustryPointsPerUnit / DesignRate(design);
                double hours = Math.Max(1, Math.Round(days * 24));
                facts.Add(days >= 1 ? $"Takes {Days(days)}." : hours == 1 ? "Takes about 1 hour." : $"Takes about {hours:0} hours.");
            }
            if (design.OutputAmount > 1)
                facts.Add($"Each job makes {design.OutputAmount:N0}.");
            if (design.IsShipDesign && design.Mass > 0)
                facts.Add($"Weighs {Mass(design.Mass)}.");
            if (design.Automated)
                facts.Add(CrewRules.AutomatedState + ".");
            else if (design.CrewRequired > 0)
                facts.Add($"Needs {design.CrewRequired:N0} crew.");
            facts.Add(ZeroGUi.RecipeNote(line, design));
            return string.Join(" ", facts.Where(f => f.Length > 0));
        }

        private void Configure(Place place, ProductionLineView line, ConstructibleItemView design)
        {
            int entityId = place.Entity.Id;
            if (!Kit.BeginCard("configure", Kit.Accent, padding: 18))
            {
                Kit.EndCard();
                return;
            }
            float width = ImGui.GetContentRegionAvail().X;
            // Never narrower than the stepper and its three chips.
            float left = Math.Max(288, width * 0.46f);

            // Left: what it is, and how many.
            ImGui.BeginGroup();
            GoodInspectorWindow.Link(design.DesignId, design.Name, entityId, px: 20, width: left - 10);
            if (InstalledCounts.IsFacility(design))
            {
                Kit.Small($"{_installed.Text(design.DesignId)} at {place.Name}", _installed.Count(design.DesignId) > 0 ? Kit.Accent : Kit.Muted);
                Kit.Tip(_installed.Tip(design.DesignId, design.TemplateName));
            }
            if (design.Description.Length > 0)
                Kit.WrappedFit(design.Description, left - 14, 4, Kit.Muted, Kit.SmallPx);
            if (ZeroGUi.RecipeNote(line, design) is { Length: > 0 } zeroG)
                Kit.Wrapped(zeroG, line.IsZeroG ? Kit.Violet : Kit.Muted, Kit.SmallPx, left - 14);
            Kit.Eyebrow("How many");
            Kit.Stepper("prod-qty", ref _quantity);
            ImGui.SameLine(0, 10);
            foreach (int n in new[] { 5, 10, 25 })
            {
                if (Kit.Chip($"{n}##q{n}", _quantity == n))
                    _quantity = n;
                ImGui.SameLine(0, 6);
            }
            ImGui.NewLine();
            if (design.OutputAmount > 1)
                Kit.Small($"Each job makes {design.OutputAmount}: {(long)_quantity * design.OutputAmount:N0} in all.");
            Kit.Toggle("##repeat", "Keep making it (repeat)", ref _repeat);
            Kit.Tip("A repeating job starts again each time it finishes, until you cancel it. The jobs after it on the line wait.");
            bool installDisabled = QueueConstructionOnCompletion.IsDisabled(design);
            bool install = QueueConstructionOnCompletion.DisplayedValue(_autoInstall, design);
            if (Kit.Toggle("##install", "Install it when done", ref install, !installDisabled))
                _autoInstall = install;
            Kit.Tip(QueueConstructionOnCompletion.IsForced(design) ? QueueConstructionOnCompletion.SiteOnlyTooltip
                : installDisabled ? QueueConstructionOnCompletion.Tooltip(design)
                : "When each one is made, it goes on this place's installation queue to be mounted.");
            ImGui.EndGroup();

            // Right: what it needs against what is here.
            ImGui.SameLine(left + 18);
            ImGui.BeginGroup();
            float rightW = width - left - 4;
            Kit.Eyebrow($"Needs for {_quantity:N0}");
            bool anyShort = false;
            NeedRow("Work", design.IndustryPointsPerUnit * _quantity, -1, rightW, $"{DesignRate(design):N0}/day", PointsHelp);
            foreach (var cost in design.Costs)
            {
                long total = cost.PerUnit * _quantity;
                anyShort |= cost.Available < total;
                NeedRow(cost.Name, total, cost.Available, rightW, null,
                    cost.Available >= total ? $"{cost.Available:N0} here, enough."
                    : cost.CanProduce ? "Make it here, bring it in, or buy it. The job waits for it, taking it as it arrives."
                    : "Nothing here can make it: bring it in or buy it. The job waits for it.", cost.ItemId, entityId);
            }
            if (design.WaitReason.Length > 0)
                Kit.Wrapped(design.WaitReason + ". The job will wait until the mix is right.", Kit.Warning, Kit.SmallPx, rightW);
            if (design.Automated)
                Kit.Small(CrewRules.AutomatedState);
            else if (design.CrewRequired > 0)
                Kit.Small($"{design.CrewRequired:N0} crew" + (design.CrewBerths > 0 ? $", {design.CrewBerths:N0} berths" : ""), design.CrewWarning.Length > 0 ? Kit.Warning : Kit.Muted);
            ImGui.EndGroup();

            Kit.Rule(10);
            bool blocked = design.OverSlip || design.IsObsolete;
            double days = DesignRate(design) > 0 ? design.IndustryPointsPerUnit * (double)_quantity / DesignRate(design) : double.NaN;
            string summary = _repeat ? "Repeats until you cancel it" : double.IsFinite(days) ? $"{Days(days)} with nothing ahead of it"
                : design.LinePointsPerDay > 0 ? "This line is at a standstill" : "This line has no rate for it";
            if (anyShort && place.IsColony)
                summary += place.Industry?.IndustryHeadName is { Length: > 0 } ? " · the industry head will queue what is short"
                    : " · nobody will queue what is short for you";
            float appraiseW = design.IsShipDesign ? 0 : Kit.Measure("Appraise", Kit.BodyPx).X + 34;
            string label = Kit.Fit($"Queue {_quantity:N0} × {design.Name}{(_repeat ? ", repeating" : "")}", width - appraiseW - 58, Kit.BodyPx + 1);
            float buttonW = Kit.Measure(label, Kit.BodyPx + 1).X + 50;
            float buttonsX = ImGui.GetWindowWidth() - buttonW - appraiseW - (appraiseW > 0 ? 26 : 18);

            string adds = "Adds to the end of " + line.Name + "'s queue";
            float textW = Math.Max(Kit.Measure(adds, Kit.SmallPx).X, Kit.Measure(summary, Kit.BodyPx).X);
            ImGui.BeginGroup();
            Kit.Small(adds, Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Wrapped(summary, anyShort && place.Industry?.IndustryHeadName is not { Length: > 0 } ? Kit.Warning : Kit.Muted);
            ImGui.EndGroup();

            // The buttons sit beside the text when there is room for both, else on a row of their own.
            if (ImGui.GetCursorPosX() + textW + 12 <= buttonsX)
                ImGui.SameLine(buttonsX);
            else
                ImGui.SetCursorPosX(buttonsX);
            if (appraiseW > 0)
            {
                if (Kit.Button("Appraise##prod-appraise", Kit.Tone.Ghost, null, appraiseW, 40))
                    MarketAppraisalDisplay.Open(entityId, design.DesignId, design.Name, _uiState.GameClient);
                Kit.Tip("What it would sell for here, per 1, 100 and 1,000.");
                ImGui.SameLine(0, 8);
            }
            bool queue = Kit.Button(label + "##prod-queue", Kit.Tone.Primary, Kit.Glyph.Plus, buttonW, 40, !blocked, Kit.BodyPx + 1);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-queue:" + design.DesignId);
            Kit.Tip(blocked ? design.IsObsolete ? ObsoleteDesignUi.QueueRefusal : design.SlipReason : "");
            if (queue)
            {
                JobQueueRefusal.Submit(_uiState, new QueueIndustryJobCommand(entityId, line.Id, design.DesignId, _quantity, _repeat,
                    QueueConstructionOnCompletion.CommandAutoInstall(_autoInstall, design)), ref _queueRefusal);
                if (_queueRefusal == null)
                    _page = Page.Board;
            }
            JobQueueRefusal.DrawRefusal(ref _queueRefusal);
            Kit.EndCard();
            _configureH = ImGui.GetItemRectSize().Y;
        }

        /// <summary>How well stock covers a need: enough, some but short, or none at all.</summary>
        public enum HaveNeedStatus { Enough, Partial, Missing }

        /// <summary>A need of 0 or less is always enough; a negative stock counts as none.</summary>
        public static HaveNeedStatus ClassifyHaveNeed(long have, long need)
        {
            if (need <= 0 || have >= need)
                return HaveNeedStatus.Enough;
            if (have > 0)
                return HaveNeedStatus.Partial;
            return HaveNeedStatus.Missing;
        }

        /// <summary>
        /// One input: its name (a link to its inspector page, given <paramref name="itemId"/>), how many against what is here as
        /// a bar (green enough, yellow short, red none), and the shortfall.
        /// </summary>
        static void NeedRow(string name, long need, long have, float width, string? note, string tip, string itemId = "", int? placeId = null)
        {
            var p = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            bool work = have < 0;
            var status = work ? HaveNeedStatus.Enough : ClassifyHaveNeed(have, need);
            bool enough = status == HaveNeedStatus.Enough;
            var tone = status switch { HaveNeedStatus.Enough => Kit.Success, HaveNeedStatus.Partial => Kit.Warning, _ => Kit.Danger };
            if (itemId.Length > 0)
            {
                GoodInspectorWindow.Link(itemId, name, placeId, px: Kit.SmallPx + 1, width: width * 0.36f);
                ImGui.SetCursorScreenPos(p);
            }
            else
                Kit.TextFit(p, name, width * 0.36f, Kit.Text, Kit.SmallPx + 1);
            var barAt = p + new Vector2(width * 0.38f, 5);
            var barSize = new Vector2(width * 0.3f, 7);
            if (work)
                Kit.DrawBar(dl, barAt, barSize, 1f, Kit.Alpha(Kit.Accent, 0.5f));
            else
                Kit.DrawBar(dl, barAt, barSize, need > 0 ? (float)Math.Min(1.0, Math.Max(0, have) / (double)need) : 1f, tone);
            string right = work ? $"{need:N0} pts" : enough ? $"{need:N0}" : $"{need - have:N0} short";
            Kit.TextFit(p + new Vector2(width * 0.71f, 0), right, width * 0.29f, enough ? Kit.Muted : tone, Kit.SmallPx);
            ImGui.Dummy(new Vector2(width, 18));
            Kit.Tip(work ? $"{need:N0} industry points at {note}. {tip}" : $"Needs {need:N0}, {have:N0} here. {tip}");
        }
    }
}
