using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>The Mines page: a card per colony of yours that can mine, with what it digs, what holds it back and what runs out.</summary>
    public partial class MiningPanel
    {
        string? _buildRefusal;

        private void MinesPage(List<Site> sites, List<Surveyor> surveyors, IClientGalaxy galaxy)
        {
            var colonies = sites.Where(s => s.Mining != null)
                .OrderByDescending(s => s.HasMines)
                .ThenByDescending(s => Dug(s.Mining!))
                .ThenBy(s => s.ColonyName, StringComparer.CurrentCulture)
                .ToList();
            if (_buildRefusal != null)
            {
                Kit.Wrapped(_buildRefusal, Kit.Danger, Kit.SmallPx);
            }
            if (colonies.Count == 0)
            {
                Kit.Empty("mines-none", Kit.Glyph.Pick, "No colony of yours can mine yet",
                    "Mines go on a colony on a body with deposits. Survey a body, found a colony there, then build mines in Production.",
                    height: 130);
                return;
            }
            // One colony at a time, like Production: the switcher, the colonies whose mines are held back or stopped as
            // tiles, then the survey of the chosen colony's body and the colony's card.
            bool manySystems = colonies.Select(c => c.SystemId).Distinct().Count() > 1;
            var options = colonies.Select(c => MineOption(galaxy, c, manySystems)).ToList();
            var selected = colonies.FirstOrDefault(c => c.Colony!.Id == _mineColonyId) ?? colonies[0];
            _mineColonyId = selected.Colony!.Id;
            if (PlaceSwitcher.Draw("mining-colony", options, selected.Colony.Id, out int chosen, "colony", "colonies"))
                _mineColonyId = chosen;
            var worstFirst = options.Where(o => o.NeedsYou).OrderBy(o => o.Colour == Kit.Danger ? 0 : 1).ToList();
            if (PlaceSwitcher.Problems("mining-colony", "Mines that need you", worstFirst, selected.Colony.Id, out int picked))
                _mineColonyId = picked;
            selected = colonies.FirstOrDefault(c => c.Colony!.Id == _mineColonyId) ?? selected;
            SurveySection(selected, surveyors, galaxy);
            Kit.Eyebrow("Mining");
            ColonyCard(selected, galaxy, compact: !selected.HasMines, onBodyPage: false);
        }

        int? _mineColonyId;

        private static PlaceOption MineOption(IClientGalaxy galaxy, Site site, bool manySystems)
        {
            var m = site.Mining!;
            var (state, colour) = ColonyState(m, ByProducts(m));
            bool needs = colour == Kit.Danger || colour == Kit.Warning;
            string where = manySystems ? $"{site.Name} · {site.SystemName}" : site.Name;
            return new PlaceOption(site.Colony!.Id, site.ColonyName, site.HasMines ? "With mines" : "Without mines", where, 0,
                needs ? colour : null, needs ? state : null, Kit.Glyph.Pick);
        }

        /// <summary>
        /// A colony's mining: header with its state and actions, the factor callout when something holds the mines back, the
        /// minerals as rows, and the mines installed. <paramref name="compact"/> draws a colony without mines as one line of
        /// what it could dig.
        /// </summary>
        private void ColonyCard(Site site, IClientGalaxy galaxy, bool compact, bool onBodyPage)
        {
            var m = site.Mining!;
            var byProducts = ByProducts(m);
            var dugAndByProducts = DugAndByProducts(m);
            var (state, stateColour) = ColonyState(m, byProducts);
            int colonyId = site.Colony!.Id;
            if (!Kit.BeginCard("mine-card-" + colonyId, site.HasMines ? stateColour == Kit.Success ? Kit.Accent : stateColour : null))
            {
                Kit.EndCard();
                return;
            }

            Kit.IconTile(Kit.Glyph.Pick, site.HasMines ? Kit.Accent : Kit.Faint, 40);
            ImGui.SameLine(0, 12);
            ImGui.BeginGroup();
            Kit.Title(site.ColonyName);
            ImGui.SameLine(0, 10);
            Kit.Pill(state, stateColour);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            string facts = $"{KindText(site.Body.Kind)} {site.Name} · {site.SystemName}";
            if (site.HasMines)
                facts += $" · {m.NumberOfMines:N0} mine{(m.NumberOfMines == 1 ? "" : "s")} · {Mass(Dug(m))} a year";
            Kit.Small(facts);
            ImGui.EndGroup();

            // The action on the right of the header.
            float buildW = Kit.Measure("Build mines", Kit.BodyPx).X + Kit.BodyPx + 32;
            ImGui.SameLine(ImGui.GetWindowWidth() - buildW - 16);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4);
            BuildMinesButton(site, m, galaxy);

            if (compact)
            {
                var could = m.Minerals.Where(r => r.AvailableToMine is null or > 0).OrderByDescending(r => r.AvailableToMine ?? 0).Take(5).ToList();
                ImGui.Dummy(new Vector2(0, 0));
                Kit.Small(could.Count > 0
                    ? "Could dig: " + string.Join(" · ", could.Select(r => r.AvailableToMine is { } a ? $"{r.Name} {Mass(a)}" : r.Name))
                    : "No deposit known here yet. Survey the body to find one.", Kit.Faint);
                Kit.EndCard();
                return;
            }

            ImGui.Dummy(new Vector2(0, 2));
            FactorCallout(site, m);
            MineralTable(site, m, byProducts, dugAndByProducts, onBodyPage);
            MineChips(m);
            Kit.EndCard();
        }

        internal static HashSet<string> ByProducts(ColonyMiningView m)
        {
            // A mineral is a by-product here only when no installed mine digs it as a main product.
            var main = m.Mines.SelectMany(d => d.MainMinerals).ToHashSet();
            return m.Mines.SelectMany(d => d.ByProducts).Where(b => !main.Contains(b)).ToHashSet();
        }

        /// <summary>The minerals a mine here digs as a main product that another mine here also brings up as a by-product.</summary>
        internal static HashSet<string> DugAndByProducts(ColonyMiningView m)
        {
            var main = m.Mines.SelectMany(d => d.MainMinerals).ToHashSet();
            return m.Mines.SelectMany(d => d.ByProducts).Where(b => main.Contains(b)).ToHashSet();
        }

        /// <summary>Build mines: straight to Production's Add a job with the mine picked, or a menu when there are several.</summary>
        private void BuildMinesButton(Site site, ColonyMiningView m, IClientGalaxy galaxy)
        {
            int colonyId = site.Colony!.Id;
            var buildable = m.MineDesigns.Where(d => ProductionPanel.LineThatMakes(site.Colony, d.DesignId) != null).ToList();
            bool primary = !site.HasMines;
            string label = $"Build mines##build-{colonyId}";
            bool pressed = Kit.Button(label, primary ? Kit.Tone.Primary : Kit.Tone.Secondary, Kit.Glyph.Plus, enabled: buildable.Count > 0);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("mining-build", colonyId);
            Kit.Tip(buildable.Count == 0
                ? m.MineDesigns.Count == 0
                    ? "Your faction has no mine design yet."
                    : $"No production line at {site.ColonyName} makes a mine. A factory line does."
                : buildable.Count == 1
                    ? $"Queue {buildable[0].Name} on {ProductionPanel.LineThatMakes(site.Colony, buildable[0].DesignId)}: {MineText(buildable[0])}."
                    : "Choose which mine to build.");
            string popup = "##build-mine-" + colonyId;
            if (pressed)
            {
                if (buildable.Count == 1)
                    OpenBuild(site, buildable[0]);
                else
                    ImGui.OpenPopup(popup);
            }
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            if (ImGui.BeginPopup(popup))
            {
                // Designs that dig something this body holds first, best rate first; the others folded into a line.
                MineralMiningRow? Here(string mineral, DepositLayer layer)
                    => m.Minerals.FirstOrDefault(r => r.Name == mineral && r.Layer == layer && r.AvailableToMine is null or > 0);
                var useful = buildable.Where(d => d.MainMinerals.Any(n => Here(n, d.Layer) != null))
                    .OrderByDescending(d => d.MainMinerals.Select(n => Here(n, d.Layer)).Where(r => r != null).Any(r => !r!.CanMine))
                    .ThenByDescending(d => d.KgPerYear).ThenBy(d => d.Name).ToList();
                var useless = buildable.Except(useful).ToList();
                Kit.Small($"MINES FOR WHAT {site.Name.ToUpperInvariant()} HOLDS", Kit.Faint);
                if (useful.Count == 0)
                    Kit.Small("None of your mine designs digs anything known here.", Kit.Warning);
                foreach (var design in useful)
                {
                    var p = ImGui.GetCursorScreenPos();
                    if (ImGui.Selectable($"##pick-{design.DesignId}", false, ImGuiSelectableFlags.None, new Vector2(380, 38)))
                        OpenBuild(site, design);
                    var deposits = design.MainMinerals.Select(n => Here(n, design.Layer)).Where(r => r != null).ToList();
                    bool fresh = deposits.Any(r => !r!.CanMine);
                    Kit.TextAt(p + new Vector2(4, 1), design.Name, Kit.Text);
                    string rate = $"{Mass(design.KgPerYear)} a year";
                    Kit.TextAt(p + new Vector2(380 - Kit.Measure(rate, Kit.SmallPx).X - 4, 3), rate, Kit.Muted, Kit.SmallPx);
                    string what = string.Join(" · ", deposits.Select(r => $"{r!.Name} {(r.AvailableToMine is { } a ? Mass(a) : "?")} here, {Ease(r.Accessibility)}"))
                                  + (fresh ? "" : " · already dug here");
                    Kit.TextFit(p + new Vector2(4, 20), what, 372, fresh ? Kit.Success : Kit.Faint, Kit.SmallPx);
                    Kit.Tip($"{design.Name}: {MineText(design)}. Opens Production with it picked.");
                }
                if (useless.Count > 0)
                {
                    ImGui.Dummy(new Vector2(0, 2));
                    ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 380);
                    Kit.Small($"Nothing known here for: {string.Join(", ", useless.Select(d => d.Name))}.", Kit.Faint);
                    ImGui.PopTextWrapPos();
                }
                ImGui.EndPopup();
            }
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }

        private void OpenBuild(Site site, MineDesignView design)
        {
            _buildRefusal = ProductionPanel.GetInstance().OpenAddJob(site.Colony!.Id, site.SystemId, design.DesignId)
                ? null
                : $"No line at {site.ColonyName} makes {design.Name}.";
        }

        static string MineText(MineDesignView d)
        {
            string text = $"{GeoSurveyUi.LayerTitle(d.Layer).ToLowerInvariant()}, {string.Join(", ", d.MainMinerals)}";
            if (d.ByProducts.Count > 0)
                text += $" (and {string.Join(", ", d.ByProducts)} as by-products)";
            return text + $", {Mass(d.KgPerYear)} a year each before accessibility";
        }

        /// <summary>When a factor holds the mines back: which, by how much, and the panel that fixes it.</summary>
        private void FactorCallout(Site site, ColonyMiningView m)
        {
            if (m.NumberOfMines == 0 || m.OutputFactor >= FullRate)
                return;
            var low = Factors(m).Where(f => f.Value < FullRate).OrderBy(f => f.Value).ToList();
            var worst = low[0];
            string body = string.Join(" ", low.Select(f => f.Name switch
            {
                "Power" => $"Power: the mining tier gets {Percent(f.Value)} of what it draws.",
                "Staff" => $"Staff: the mines have {Percent(f.Value)} of their workers.",
                "Infrastructure" => $"Infrastructure: it covers {Percent(f.Value)} of what the buildings here need.",
                _ => $"Food and water: shortages cut output to {Percent(f.Value)}.",
            }));
            string action = worst.Name switch
            {
                "Power" => "Open Power",
                "Staff" => "Open Workforce",
                "Infrastructure" => "Open Production",
                _ => "Open Stock",
            };
            if (Kit.Callout("factor-" + site.Colony!.Id, Kit.Glyph.Warning, Kit.Warning,
                    $"The mines at {site.ColonyName} dig at {Percent(m.OutputFactor)} of their rate", body, action))
            {
                int colonyId = site.Colony.Id;
                switch (worst.Name)
                {
                    case "Power": PowerPanel.GetInstance().Open(colonyId); break;
                    case "Staff": PeoplePanel.GetInstance().Open(workforce: true); break;
                    case "Infrastructure": ProductionPanel.GetInstance().Open(colonyId, site.SystemId); break;
                    default: StockPanel.GetInstance().Open(colonyId); break;
                }
            }
            Kit.Tip(FactorHelp);
        }

        readonly HashSet<int> _showUndug = new();

        /// <summary>
        /// The colony's minerals as rows: what it is, its state, what it digs a year (after the factors), what is in store, how much
        /// is left in the ground with a bar of the years left, those years, and how easy it is. Dug minerals first. One table per
        /// layer, so a layer's heading and note span the card. Except <paramref name="onBodyPage"/>, minerals no mine digs fold
        /// away behind a button.
        /// </summary>
        private void MineralTable(Site site, ColonyMiningView m, HashSet<string> byProducts, HashSet<string> dugAndByProducts, bool onBodyPage)
        {
            var groups = GeoSurveyUi.GroupMining(m.Minerals, site.Survey).Where(g => g.Exists).ToList();
            if (groups.All(g => g.Rows.Count == 0))
            {
                Kit.Small(GeoSurveyUi.HasRecon(site.Survey) ? "No minerals found here." : "Not surveyed", Kit.Faint);
                return;
            }
            // With nothing dug, the undug rows are the whole story: show them.
            bool unfolded = _showUndug.Contains(site.Colony!.Id);
            bool fold = !onBodyPage && !unfolded && m.Minerals.Any(r => r.CanMine);
            int folded = fold ? m.Minerals.Count(r => !r.CanMine) : 0;
            bool headings = groups.Count > 1;
            bool first = true;
            // The state and the years have no heading. They are as wide as their longest text, the same in every layer's table; a
            // long state ("Digging + by-product") takes two lines in a narrow panel.
            bool wide = ImGui.GetContentRegionAvail().X >= 800;
            var shownRows = groups.SelectMany(g => g.Rows).Where(r => !fold || r.CanMine).ToList();
            float stateW = shownRows.Max(r => Kit.Measure(RowState(r, byProducts, dugAndByProducts, m.NumberOfMines > 0).Word, Kit.SmallPx).X) + 1;
            if (!wide)
                stateW = MathF.Min(stateW, 70);
            float yearsW = shownRows.Max(r => r.YearsToDepletion is { } y ? Kit.Measure(Years(y), Kit.SmallPx).X : 0);
            // Room for the whole of "0.45 fair" beside its bar, which is shorter in a narrow panel.
            float accessW = MathF.Max(Kit.Measure("ACCESSIBILITY", Kit.SmallPx).X,
                (wide ? 56 : 28) + 8 + shownRows.Max(r => Kit.Measure(AccessText(r), Kit.SmallPx).X));
            foreach (var group in groups)
            {
                if (headings)
                {
                    ImGui.Dummy(new Vector2(0, 0));
                    Kit.Small(group.Title.ToUpperInvariant(), Kit.Faint);
                    if (group.Rows.Count == 0)
                    {
                        ImGui.SameLine(0, 10);
                        Kit.Small(LayerNote(group.Note), group.Locked ? Kit.Warning : Kit.Faint);
                        if (group.Note == GeoSurveyUi.LockedNote)
                            Kit.Tip("A survey station on a colony here surveys this layer.");
                    }
                }
                var rows = group.Rows.Where(r => !fold || r.CanMine)
                    .OrderByDescending(r => r.CanMine).ThenByDescending(r => r.AnnualProduction).ThenBy(r => r.Name).ToList();
                if (rows.Count == 0)
                    continue;
                var flags = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoBordersInBody;
                ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(wide ? 6 : 4, 5));
                if (ImGui.BeginTable($"##minerals-{site.Body.Id}-{group.Layer}", 7, flags))
                {
                    ImGui.TableSetupColumn("Mineral", ImGuiTableColumnFlags.None, 0.23f);
                    ImGui.TableSetupColumn("##state", ImGuiTableColumnFlags.WidthFixed, stateW);
                    ImGui.TableSetupColumn("Dug a year", ImGuiTableColumnFlags.None, 0.14f);
                    ImGui.TableSetupColumn("In store", ImGuiTableColumnFlags.None, 0.13f);
                    ImGui.TableSetupColumn("Left in the ground", ImGuiTableColumnFlags.None, 0.24f);
                    ImGui.TableSetupColumn("##years", ImGuiTableColumnFlags.WidthFixed, yearsW);
                    ImGui.TableSetupColumn("Accessibility", ImGuiTableColumnFlags.WidthFixed, accessW);
                    if (first)
                    {
                        ImGui.TableNextRow();
                        HeaderCell("Mineral", "Each mineral the body holds, in the layers you have surveyed.");
                        ImGui.TableNextColumn();
                        HeaderCell("Dug a year", "What the mines here dig of it in a year at today's power, staff, infrastructure and supply.", right: true);
                        HeaderCell("In store", "What this colony holds of it now.", right: true);
                        HeaderCell("Left in the ground", "What is left in the deposit, and the years until it runs out at what every colony on the body digs.");
                        ImGui.TableNextColumn();
                        HeaderCell("Accessibility", AccessHelp);
                        first = false;
                    }
                    foreach (var row in rows)
                        MineralRow(row, m, byProducts, dugAndByProducts);
                    ImGui.EndTable();
                }
                ImGui.PopStyleVar();
            }
            if (folded > 0)
            {
                string names = string.Join(", ", m.Minerals.Where(r => !r.CanMine).Select(r => r.Name).Take(6));
                if (folded > 6) names += ", ...";
                if (Kit.Button($"See all minerals##undug-{site.Colony!.Id}", Kit.Tone.Ghost, Kit.Glyph.ChevronRight, px: Kit.SmallPx + 1))
                    _showUndug.Add(site.Colony!.Id);
                Kit.Tip($"{folded} more here that no mine digs: {names}.");
            }
            else if (!onBodyPage && unfolded && m.Minerals.Any(r => !r.CanMine))
            {
                if (Kit.Button($"Hide not dug##undug-{site.Colony!.Id}", Kit.Tone.Ghost, Kit.Glyph.Up, px: Kit.SmallPx + 1))
                    _showUndug.Remove(site.Colony!.Id);
            }
        }

        static string AccessText(MineralMiningRow row) => $"{row.Accessibility:0.00} {Ease(row.Accessibility)}";

        /// <summary>A layer's note in this panel's words.</summary>
        static string LayerNote(string note) => note == GeoSurveyUi.LockedNote ? "not surveyed" : note;

        private static void HeaderCell(string text, string tip, bool right = false)
        {
            ImGui.TableNextColumn();
            string upper = text.ToUpperInvariant();
            if (right)
                RightCell(Kit.Measure(upper, Kit.SmallPx).X);
            Kit.Small(upper, Kit.Faint);
            Kit.Tip(tip);
        }

        private static void RightCell(float width)
        {
            float x = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width;
            ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), x));
        }

        private static void NumberCell(string text, Vector4 colour, string tip = "")
        {
            ImGui.TableNextColumn();
            RightCell(Kit.Measure(text, Kit.BodyPx).X);
            Kit.Label(text, colour);
            Kit.Tip(tip);
        }

        private static void MineralRow(MineralMiningRow row, ColonyMiningView m, HashSet<string> byProducts, HashSet<string> dugAndByProducts)
        {
            var (word, colour, why) = RowState(row, byProducts, dugAndByProducts, m.NumberOfMines > 0);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Kit.Dot(colour, 3.5f);
            ImGui.SameLine(0, 6);
            Kit.Label(Kit.Fit(row.Name, ImGui.GetContentRegionAvail().X), row.CanMine ? Kit.Text : Kit.Muted);
            if (ImGui.IsItemHovered() && row.Description.Length > 0)
                DisplayHelpers.DescriptiveTooltip(row.Name, "Mineral", row.Description);
            ImGui.TableNextColumn();
            Kit.Wrapped(word, colour, Kit.SmallPx, ImGui.GetContentRegionAvail().X);
            Kit.Tip(why);

            double dug = row.AnnualProduction * m.OutputFactor;
            NumberCell(row.CanMine ? Mass(dug) : "-", row.CanMine ? Kit.Text : Kit.Faint,
                row.CanMine && m.OutputFactor < FullRate ? $"{Mass(row.AnnualProduction)} at full rate; {Percent(m.OutputFactor)} today." : "");
            NumberCell(row.Stockpile is { } s ? Mass(s) : "no store", row.Stockpile is > 0 ? Kit.Text : Kit.Faint,
                row.StoreRoom is { } room ? $"Room for {Mass(room)} more." : "");

            // Left in the ground: the amount, and a bar of the years left (full at 50 years or more).
            ImGui.TableNextColumn();
            if (row.AvailableToMine is not { } left)
            {
                Kit.Small("not surveyed", Kit.Faint);
                Kit.Tip("A crust survey gives the amount.");
                ImGui.TableNextColumn();
            }
            else
            {
                string years = row.YearsToDepletion is { } y ? Years(y) : "";
                var barColour = row.YearsToDepletion switch
                {
                    < 5 => Kit.Danger,
                    < 25 => Kit.Warning,
                    null => Kit.Faint,
                    _ => Kit.Success,
                };
                float cell = ImGui.GetContentRegionAvail().X;
                float barW = MathF.Max(40, cell * 0.38f);
                var p = ImGui.GetCursorScreenPos();
                float line = ImGui.GetTextLineHeight();
                float fraction = row.YearsToDepletion is { } yy ? (float)Math.Clamp(yy / 50.0, 0.02, 1.0) : 1f;
                Kit.DrawBar(ImGui.GetWindowDrawList(), p + new Vector2(0, line * 0.5f - 3), new Vector2(barW, 6), fraction,
                    row.YearsToDepletion == null ? Kit.Alpha(Kit.Faint, 0.5f) : barColour);
                ImGui.Dummy(new Vector2(barW, line));
                ImGui.SameLine(0, 10);
                Kit.Label(Mass(left), Kit.Text);
                string tip = row.YearsToDepletion is { } yrs
                    ? $"{Mass(left)} left; every colony on the body digs {Mass(row.BodyAnnualProduction)} a year, so it lasts {Years(yrs)}."
                    : $"{Mass(left)} left; nobody digs it.";
                Kit.Tip(tip);
                ImGui.TableNextColumn();
                if (years.Length > 0)
                {
                    Kit.Small(years, barColour);
                    Kit.Tip(tip);
                }
            }

            // Accessibility as a short bar and a word.
            ImGui.TableNextColumn();
            float aw = MathF.Min(56, ImGui.GetContentRegionAvail().X - 8 - Kit.Measure(AccessText(row), Kit.SmallPx).X);
            var ap = ImGui.GetCursorScreenPos();
            float lh = ImGui.GetTextLineHeight();
            Kit.DrawBar(ImGui.GetWindowDrawList(), ap + new Vector2(0, lh * 0.5f - 3), new Vector2(aw, 6), (float)row.Accessibility, Kit.Teal);
            ImGui.Dummy(new Vector2(aw, lh));
            ImGui.SameLine(0, 8);
            Kit.Small(AccessText(row));
            Kit.Tip(AccessHelp);
        }

        /// <summary>
        /// The mines installed, one line per design: how many, its name, and what it digs with its by-products. Names and
        /// minerals are cut with "..." to the card's width; the whole of it is on hover.
        /// </summary>
        private static void MineChips(ColonyMiningView m)
        {
            if (m.Mines.Count == 0)
                return;
            Kit.Rule(6);
            Kit.Small("MINES HERE", Kit.Faint);
            float width = ImGui.GetContentRegionAvail().X;
            float countW = m.Mines.Max(d => Kit.Measure($"{d.Count:N0} ×", Kit.BodyPx).X);
            float line = Kit.Measure("Mg", Kit.BodyPx).Y;
            float smallDrop = (line - Kit.Measure("Mg", Kit.SmallPx).Y) * 0.5f;
            foreach (var mine in m.Mines)
            {
                var p = ImGui.GetCursorScreenPos();
                Kit.DrawGlyph(ImGui.GetWindowDrawList(), Kit.Glyph.Pick, p + new Vector2(6, line * 0.5f), 12, Kit.U32(Kit.Accent));
                float x = 18;
                Kit.TextAt(p + new Vector2(x, 0), $"{mine.Count:N0} ×", Kit.Accent);
                x += countW + 6;
                float nameW = MathF.Max(0, MathF.Min(Kit.Measure(mine.Name, Kit.BodyPx).X, (width - x) * 0.5f));
                Kit.TextFit(p + new Vector2(x, 0), mine.Name, nameW, Kit.Text);
                x += nameW + 10;
                string digs = "digs " + string.Join(", ", mine.MainMinerals);
                if (mine.ByProducts.Count > 0)
                    digs += " · by-products " + string.Join(", ", mine.ByProducts);
                if (width - x > 0)
                    Kit.TextFit(p + new Vector2(x, smallDrop), digs, width - x, Kit.Muted, Kit.SmallPx);
                ImGui.Dummy(new Vector2(width, line + 2));
                Kit.Tip($"{mine.Name}: {MineText(mine)}.");
            }
        }
    }
}
