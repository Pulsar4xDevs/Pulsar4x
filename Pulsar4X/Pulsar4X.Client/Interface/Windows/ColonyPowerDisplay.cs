using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The colony window's Power tab, a sibling of <see cref="ShipPowerDisplay"/>. Both use
    /// PowerBars for the stacked generation/demand bars, the compact rows, and the two-way
    /// storage bar, but they are not one class: the history charts, summary rows, section
    /// order, and load models differ (daily tiered industry vs must-run warp and life support).
    /// </summary>
    public static class ColonyPowerDisplay
    {
        static readonly Vector4 PowerDemandColour = new(1f, 0.6f, 0.2f, 1f);
        static readonly Vector4 PowerGenerationColour = new(0.35f, 0.75f, 1f, 1f);
        static readonly Vector4 PowerDeliveredColour = PowerRing.FullColour;
        static readonly Vector4 PowerShortfallColour = new(0.9f, 0.2f, 0.2f, 0.35f);

        const string ColonyPowerHowItWorks = "Plants burn fuel from the colony stockpile once a day. Power goes down the priority order, top first; in a shortfall the rows lower down go short and industry, mining and research slow to their share. Grid batteries cover the shortfall of the rows below Battery discharge and charge at Battery charge from what is left. Drag the rows to change the order.";

        /// <summary>
        /// The colony power grid: a summary beside 90 days of history, then a stacked demand bar with one
        /// compact row per entry of the priority order (batteries included; drag to reorder when
        /// <paramref name="submit"/> is given), then a stacked generation bar with one row per plant, then
        /// the Storage section's two-way charge bar (PowerBars, shared with the ship Power tab).
        /// </summary>
        public static void Display(ColonyPowerView power, int colonyId, Action<GameCommand>? submit)
        {
            if (ImGui.BeginTable("PowerTop", 2, ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Summary", ImGuiTableColumnFlags.WidthFixed, 250f);
                ImGui.TableSetupColumn("History", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                PowerSummary(power);
                ImGui.TableNextColumn();
                PowerHistoryChart(power.History, new Vector2(Math.Max(200f, ImGui.GetContentRegionAvail().X), 150f));
                ImGui.EndTable();
            }

            ImGui.SeparatorText("Priority order (served top first)");
            PowerPriorities(power, colonyId, submit);

            ImGui.SeparatorText("Generation");
            PowerPlants(power);

            var batteries = power.Plants.Where(p => p.Kind == "Battery").ToList();
            PowerBars.Storage("##colonyStorage", power.Battery_kW, power.StoredFraction, power.StoreMax_kJ,
                power.MaxCharge_kW, power.MaxDischarge_kW, power.TimeToFullOrEmpty_s,
                batteries.Select(b => (b.Count > 1 ? $"{b.Count} x {b.Name}" : b.Name, Stringify.Energy(b.Store_kJ) + (b.Note != null ? " (" + b.Note + ")" : ""))).ToList());
            // A pass with solar can charge by day and discharge by night; the net rate above hides that.
            if (power.BatteryCharge_kW > 1e-9 && power.BatteryDischarge_kW > 1e-9)
                PlainText.Disabled($"Last day: charged {Stringify.Power(power.BatteryCharge_kW)} by day, gave {Stringify.Power(power.BatteryDischarge_kW)} by night (averages)");
        }

        private static void PowerSummary(ColonyPowerView power)
        {
            double share = PowerRing.Share(power);
            ImGui.PushStyleColor(ImGuiCol.Text, PowerRing.ColourFor(share, PowerRing.BatteryCovers(power)));
            string words = PowerRing.WordsFor(share);
            ImGui.TextUnformatted(char.ToUpperInvariant(words[0]) + words.Substring(1));
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.TextDisabled("[?]");
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(ColonyPowerHowItWorks);

            // PrintRow uses the Columns API (a nested table would not show it).
            ImGui.Columns(2, "PowerSummaryCols", false);
            ImGui.SetColumnWidth(0, 96f);
            DisplayHelpers.PrintRow("Demand", Stringify.Power(power.Demand_kW));
            DisplayHelpers.PrintRow("Generation", Stringify.Power(power.Generation_kW),
                tooltipTwo: "What the plants can give now");
            DisplayHelpers.PrintRow("Potential", Stringify.Power(ColonyPowerTotals.PotentialLoad_kW(power)),
                tooltipTwo: "Demand if every load ran at once: each facility at its nameplate (idle production included).");
            if (power.HasDispatched)
                DisplayHelpers.PrintRow("Running at", Stringify.Power(power.Dispatched_kW),
                    tooltipTwo: "Average plant output in the last daily pass"
                        + (power.LastDispatch is { } last ? " (" + DateDisplay.FormatDateTime(last) + ")" : ""));
            else
                DisplayHelpers.PrintRow("Running at", "awaiting daily pass",
                    tooltipTwo: "The plants have not had their first daily pass yet");
            DisplayHelpers.PrintRow("Available", Stringify.Power(power.Delivered_kW),
                tooltipTwo: $"After grid loss ({(1 - power.GridEfficiency) * 100:0.#}%)");
            DisplayHelpers.PrintRow("Balance", (power.Balance_kW < 0 ? "-" : "+") + Stringify.Power(Math.Abs(power.Balance_kW)),
                separator: power.StoreMax_kJ > 0);
            if (power.StoreMax_kJ > 0)
                DisplayHelpers.PrintRow("Grid storage", $"{Math.Clamp(power.StoredFraction, 0, 1) * 100:0}% of {Stringify.Energy(power.StoreMax_kJ, "0.#")}",
                    tooltipTwo: "Charge level and capacity; see Storage below", separator: false);
            ImGui.Columns(1);
            if (LifeSupportRows.ColonyLine(power) is { Length: > 0 } lifeLine)
            {
                ImGui.PushTextWrapPos(0f);
                Finances.ColouredText(Styles.DescriptiveColor, lifeLine);
                ImGui.PopTextWrapPos();
            }
            if (power.Balance_kW < 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, PowerDemandColour);
                ImGui.PushTextWrapPos(0f);
                ImGui.TextUnformatted("Generation does not cover demand. Rows lower in the priority order go short first.");
                ImGui.PopTextWrapPos();
                ImGui.PopStyleColor();
            }
        }

        /// <summary>
        /// One stacked bar of demand in priority order (hatched where unmet), then one compact row per entry of the
        /// colony's priority order, the two battery entries included; facilities on hover or click. With
        /// <paramref name="submit"/>, dragging a row onto another sends the new order.
        /// </summary>
        private static void PowerPriorities(ColonyPowerView power, int colonyId, Action<GameCommand>? submit)
        {
            var order = ColonyPowerPriority.Order(power);
            var segments = new List<PowerSegment>();
            var rows = new List<PowerRow>();
            bool anyDemand = false;
            foreach (var group in ColonyPowerPriority.Groups(power, order))
            {
                int position = rows.Count + 1;
                if (group.IsBattery)
                {
                    rows.Add(BatteryRow(power, group.Entry!.Value, position));
                    continue;
                }
                var consumers = group.Consumers;
                double demand = group.Tier?.Demand_kW ?? 0;
                if (demand <= 0 && consumers.Count == 0)
                {
                    // Kept so its place in the order can still be set.
                    rows.Add(new PowerRow
                    {
                        Id = group.Name,
                        Chip = PowerBars.GroupColour((group.Tier?.TierRank ?? 1) - 1),
                        Name = group.Name,
                        Trailing = "nothing draws",
                        Tooltip = $"{group.Name}: no demand (#{position} in priority)",
                    });
                    continue;
                }
                anyDemand = true;
                var tier = group.Tier!;

                double share = Math.Clamp(tier.Satisfaction, 0, 1);
                Vector4 chip = PowerBars.GroupColour(tier.TierRank - 1);
                Vector4 state = PowerRing.ColourFor(share);
                string words = PowerRing.WordsFor(share);
                segments.Add(new PowerSegment(tier.Tier, tier.Demand_kW, share, chip,
                    $"{tier.Tier}: {Stringify.Power(tier.Demand_kW)}, {words}"));

                string tip = $"{tier.Tier}: {Stringify.Power(tier.Demand_kW)} demand, {words} "
                    + (group.Entry != null ? $"(#{position} in priority)" : "(after the priority order)");
                bool lifeTier = consumers.Any(c => c.DesignId == "life-support");
                if (lifeTier)
                    tip += $"\n{power.LifeSupportColonists:N0} colonists: a base draw per person, more on hostile worlds"
                        + (power.LifeSupportRateLabel.Length > 0 ? "\n" + power.LifeSupportRateLabel : "");
                if (consumers.Any(c => c.Nameplate_kW > c.Draw_kW + 1e-6))
                    tip += "\nProduction draws its jobs' build energy, up to the nameplate. Idle, it draws a tenth of the nameplate.";
                if (consumers.Any(c => c.DesignId == "scrapping"))
                    tip += "\nScrapping: facility upgrades taking a site-built facility apart.";
                rows.Add(new PowerRow
                {
                    Id = tier.TierRank.ToString(),
                    Chip = chip,
                    Name = tier.Tier,
                    Value = Stringify.Power(tier.Demand_kW),
                    Percent = PowerBars.Percent(tier.Demand_kW, power.Demand_kW),
                    Fill = (float)share,
                    FillColour = state,
                    Trailing = lifeTier && power.LifeSupportRateLabel.Length > 0 ? words + "  " + power.LifeSupportRateLabel : words,
                    TrailingColour = state,
                    Tooltip = tip,
                    Detail = consumers.Select(c => (
                        c.DesignId == "life-support" ? c.Name : $"{c.Count} x {c.Name}",
                        Stringify.Power(c.Draw_kW) + (c.Nameplate_kW > c.Draw_kW + 1e-6 ? " of " + Stringify.Power(c.Nameplate_kW) : ""))).ToList(),
                });
            }
            if (!anyDemand)
                ImGui.TextDisabled("Nothing on this colony draws power.");
            else
            {
                // Charging is its own slice so the bar adds up to demand plus what goes into the batteries.
                if (PowerBars.ChargeSegment(power.Battery_kW) is { } charge)
                    segments.Add(charge);
                PowerBars.StackedBar("##colonyDemandBar", segments, power.Demand_kW + Math.Max(0, power.Battery_kW));
            }

            Action<int, int>? reorder = null;
            if (submit != null)
                reorder = (from, to) =>
                {
                    if (ColonyPowerPriority.MoveCommand(colonyId, order, from, to) is { } command)
                        submit(command);
                };
            PowerBars.Rows("##colonyTiers", rows, reorder: reorder);

            if (submit != null)
            {
                ImGui.TextDisabled("Drag a row onto another to move it.");
                if (!ColonyPowerPriority.IsDefault(order))
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Reset order"))
                        submit(new SetPowerPriorityCommand(colonyId, ColonyPowerPriority.Default));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Order served: life support, control, storage, industry, mining, research; then charging.");
                }
            }
        }

        /// <summary>A battery entry's row: what the batteries give or take now, and what its place means.</summary>
        private static PowerRow BatteryRow(ColonyPowerView power, PowerPriorityEntry entry, int position)
        {
            bool discharge = entry == PowerPriorityEntry.BatteryDischarge;
            string name = ColonyPowerPriority.Name(entry);
            double now_kW = discharge ? Math.Max(0, -power.Battery_kW) : Math.Max(0, power.Battery_kW);
            string meaning = discharge
                ? "The batteries cover the shortfall of every entry below this row. Entries above it get grid power only."
                : "The batteries charge from the grid power left at this row. Above a load, charging takes power that load would have had.";
            bool storage = power.StoreMax_kJ > 0;
            return new PowerRow
            {
                Id = entry.ToString(),
                Chip = discharge ? PowerBars.DischargeColour : PowerBars.ChargeColour,
                Name = name,
                Value = storage && now_kW > 0 ? Stringify.Power(now_kW) : "",
                Trailing = !storage ? "no grid storage" : discharge ? "covers rows below" : "charges here",
                Tooltip = $"{name} (#{position} in priority)\n{meaning}"
                    + (storage ? "" : "\nThis colony has no grid storage yet."),
            };
        }

        /// <summary>A stacked bar of plant output (grey for idle capacity) with a demand marker, then one row per plant with its fuel inline.</summary>
        private static void PowerPlants(ColonyPowerView power)
        {
            if (power.Plants.Count == 0)
            {
                ImGui.TextDisabled("No power plants.");
                return;
            }
            var generators = power.Plants.Where(p => p.Kind != "Battery").ToList();
            double nameplate = generators.Sum(p => p.Nameplate_kW);
            double output = generators.Sum(p => p.Output_kW);
            var segments = new List<PowerSegment>();
            foreach (var p in generators)
                segments.Add(new PowerSegment(p.Name, p.Output_kW, 1, PowerBars.SourceColour(p.Kind),
                    $"{p.Name}: {PlantOutputText(p)}"));
            if (PowerBars.DischargeSegment(power.Battery_kW) is { } discharge)
                segments.Add(discharge);
            if (nameplate > output)
                segments.Add(new PowerSegment("Idle", nameplate - output, 0, PowerBars.UnservedColour,
                    $"{Stringify.Power(nameplate - output)} installed but not available now"));
            if (generators.Count > 0)
                PowerBars.StackedBar("##colonyGenBar", segments,
                    Math.Max(nameplate + Math.Max(0, -power.Battery_kW), power.Demand_kW + Math.Max(0, power.Battery_kW)),
                    marker_kW: power.Demand_kW > 0 ? power.Demand_kW : null, markerTooltip: $"Demand {Stringify.Power(power.Demand_kW)}");

            var rows = new List<PowerRow>();
            var shownFuel = new HashSet<string>();
            foreach (var p in power.Plants)
            {
                string name = p.Count > 1 ? $"{p.Name} x{p.Count}" : p.Name;
                // Batteries have their own Storage section below.
                if (p.Kind == "Battery")
                    continue;
                var fuel = p.FuelName == null ? null : power.Fuel.FirstOrDefault(f => f.FuelName == p.FuelName);
                if (fuel != null)
                    shownFuel.Add(fuel.FuelId);
                string tip = $"{p.Name} ({p.Kind}): {PlantOutputText(p)}";
                if (p.Kind == "Fuel" && p.ActualOutput_kW is not null)
                    tip += "\nAverage output over the last day; the plant runs only for what solar and the batteries leave short.";
                if (p.FuelName != null)
                    tip += $"\n{p.FuelName}: {Stringify.Mass(p.FuelAtFull_kgPerDay)}/day at full output";
                if (fuel != null)
                    tip += "\n" + FuelLongText(fuel);
                if (p.Note != null)
                    tip += "\n" + p.Note;
                if (p.Status != null)
                    tip += "\n" + p.Status + "\nSolar farms give full output by day and none at night; the figure is the average over the coming day.";
                rows.Add(new PowerRow
                {
                    Id = p.DesignId,
                    Chip = PowerBars.SourceColour(p.Kind),
                    Name = name,
                    Value = p.Kind == "Fuel" && p.ActualOutput_kW is double avg ? Stringify.Power(avg) + " avg" : Stringify.Power(p.Output_kW),
                    Percent = PowerBars.Percent(p.Output_kW, power.Generation_kW),
                    Fill = p.Nameplate_kW > 0 ? (float)Math.Clamp(p.Output_kW / p.Nameplate_kW, 0, 1) : 0f,
                    FillColour = PowerBars.SourceColour(p.Kind),
                    Trailing = p.Note ?? (fuel != null ? FuelShortText(fuel) : p.Kind == "Solar" ? p.Status ?? "sunlight" : p.FuelName ?? ""),
                    TrailingColour = p.Note != null ? PowerDemandColour : null,
                    Tooltip = tip,
                });
            }
            // A stocked fuel no plant names (e.g. after the plant was removed).
            foreach (var f in power.Fuel.Where(f => !shownFuel.Contains(f.FuelId)))
            {
                rows.Add(new PowerRow
                {
                    Id = "fuel-" + f.FuelId,
                    Chip = Styles.DescriptiveColor,
                    Name = f.FuelName,
                    Value = Stringify.Mass(f.Stock_kg),
                    Trailing = "in stock",
                    Tooltip = FuelLongText(f),
                });
            }
            PowerBars.Rows("##colonyPlants", rows);
        }

        /// <summary>
        /// A plant's output for its row and tooltips: a fuel plant after a daily pass shows its average over the last
        /// day against what it can give ("2.1 MW avg (7 MW max)"); otherwise what it gives now of its full output.
        /// </summary>
        private static string PlantOutputText(ColonyPowerPlantRow p)
            => p.Kind == "Fuel" && p.ActualOutput_kW is double avg
                ? $"{Stringify.Power(avg)} avg ({Stringify.Power(p.Output_kW)} max)"
                : $"{Stringify.Power(p.Output_kW)} of {Stringify.Power(p.Nameplate_kW)}";

        /// <summary>"Fissile fuels, 359 kg, 730 d" for the row.</summary>
        private static string FuelShortText(ColonyPowerFuelRow f)
            => $"{f.FuelName}, {Stringify.Mass(f.Stock_kg, "0.#")}" + (f.RunwayDays is { } d ? $", {d:N0} d" : "");

        private static string FuelLongText(ColonyPowerFuelRow f)
            => $"In stock {Stringify.Mass(f.Stock_kg)}; burnt last day {Stringify.Mass(f.BurntLastDay_kg)}; "
               + (f.RunwayDays is { } d ? $"lasts {d:N0} days at that burn" : "nothing burnt, so no runway");

        /// <summary>
        /// Demand, generation and delivered power over the stored days, drawn with the window draw list.
        /// Where delivered falls below demand the gap is shaded. Hover shows that day's values.
        /// </summary>
        private static void PowerHistoryChart(IReadOnlyList<ColonyPowerSampleView> history, Vector2 size)
        {
            ImGui.TextColored(PowerDemandColour, "- Demand");
            ImGui.SameLine();
            ImGui.TextColored(PowerGenerationColour, "- Generation");
            ImGui.SameLine();
            ImGui.TextColored(PowerDeliveredColour, "- Available");
            ImGui.SameLine();
            ImGui.TextColored(new Vector4(0.9f, 0.3f, 0.3f, 1f), "# Shortfall");

            if (history.Count < 2)
            {
                ImGui.TextDisabled("History builds daily");
                return;
            }

            const float axisLeft = 70f;
            const float axisBottom = 18f;
            var draw = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("PowerHistoryPlot", size);
            bool hovered = ImGui.IsItemHovered();

            float x0 = origin.X + axisLeft;
            float x1 = origin.X + size.X - 4f;
            float y0 = origin.Y + 4f;
            float y1 = origin.Y + size.Y - axisBottom;

            double max = 0;
            foreach (var h in history)
                max = Math.Max(max, Math.Max(h.Demand_kW, Math.Max(h.Generation_kW, h.Delivered_kW)));
            if (max <= 0)
                max = 1;

            int n = history.Count;
            float X(int i) => x0 + (x1 - x0) * i / (n - 1);
            float Y(double kW) => y1 - (float)(kW / max) * (y1 - y0);

            uint axisColour = ImGui.GetColorU32(ImGuiCol.TextDisabled);
            uint gridColour = ImGui.GetColorU32(ImGuiCol.Border);
            draw.AddRect(new Vector2(x0, y0), new Vector2(x1, y1), gridColour);
            foreach (float f in new[] { 0f, 0.5f, 1f })
            {
                float y = Y(max * f);
                draw.AddLine(new Vector2(x0, y), new Vector2(x1, y), gridColour);
                string label = Stringify.Power(max * f);
                var labelSize = ImGui.CalcTextSize(label);
                draw.AddText(new Vector2(x0 - labelSize.X - 4f, y - labelSize.Y / 2), axisColour, label);
            }
            string firstDay = DateDisplay.FormatDate(history[0].Date);
            string lastDay = DateDisplay.FormatDate(history[n - 1].Date);
            draw.AddText(new Vector2(x0, y1 + 2f), axisColour, firstDay);
            draw.AddText(new Vector2(x1 - ImGui.CalcTextSize(lastDay).X, y1 + 2f), axisColour, lastDay);
            string daysLabel = n + " days";
            draw.AddText(new Vector2((x0 + x1 - ImGui.CalcTextSize(daysLabel).X) / 2, y1 + 2f), axisColour, daysLabel);

            uint shortfall = ImGui.GetColorU32(PowerShortfallColour);
            for (int i = 0; i < n - 1; i++)
            {
                var a = history[i];
                var b = history[i + 1];
                if (a.Delivered_kW >= a.Demand_kW && b.Delivered_kW >= b.Demand_kW)
                    continue;
                // The top edge never dips below delivered, so the quad does not fold over itself.
                draw.AddQuadFilled(
                    new Vector2(X(i), Y(Math.Max(a.Demand_kW, a.Delivered_kW))),
                    new Vector2(X(i + 1), Y(Math.Max(b.Demand_kW, b.Delivered_kW))),
                    new Vector2(X(i + 1), Y(b.Delivered_kW)),
                    new Vector2(X(i), Y(a.Delivered_kW)),
                    shortfall);
            }

            uint demandColour = ImGui.GetColorU32(PowerDemandColour);
            uint generationColour = ImGui.GetColorU32(PowerGenerationColour);
            uint deliveredColour = ImGui.GetColorU32(PowerDeliveredColour);
            for (int i = 0; i < n - 1; i++)
            {
                var a = history[i];
                var b = history[i + 1];
                draw.AddLine(new Vector2(X(i), Y(a.Generation_kW)), new Vector2(X(i + 1), Y(b.Generation_kW)), generationColour, 1.5f);
                draw.AddLine(new Vector2(X(i), Y(a.Demand_kW)), new Vector2(X(i + 1), Y(b.Demand_kW)), demandColour, 1.5f);
                draw.AddLine(new Vector2(X(i), Y(a.Delivered_kW)), new Vector2(X(i + 1), Y(b.Delivered_kW)), deliveredColour, 1.5f);
            }

            if (hovered)
            {
                float mouseX = ImGui.GetIO().MousePos.X;
                int day = (int)Math.Round((mouseX - x0) / (x1 - x0) * (n - 1));
                day = Math.Clamp(day, 0, n - 1);
                draw.AddLine(new Vector2(X(day), y0), new Vector2(X(day), y1), axisColour);
                var h = history[day];
                string tip = DateDisplay.FormatDate(h.Date)
                    + "\nDemand: " + Stringify.Power(h.Demand_kW)
                    + "\nGeneration: " + Stringify.Power(h.Generation_kW)
                    + "\nAvailable: " + Stringify.Power(h.Delivered_kW);
                if (h.Delivered_kW < h.Demand_kW)
                    tip += "\nShort: " + Stringify.Power(h.Demand_kW - h.Delivered_kW);
                PlainText.Tooltip(tip);
            }
        }
    }
}
