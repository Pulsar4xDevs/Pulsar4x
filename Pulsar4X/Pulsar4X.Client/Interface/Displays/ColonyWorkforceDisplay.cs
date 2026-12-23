using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Colony Workforce tab (multi-faction phases 5–6): required / employed / commuters / civilians / target,
    /// staffing by tier and facility, and same-body bloc contracts. Formatters and action reasons are pure for tests.
    /// </summary>
    public static class ColonyWorkforceDisplay
    {
        /// <summary>Signing fee to turn one commuter into a resident, cr (engine: RelocateCommutersCommand).</summary>
        public const decimal RelocateFee = 100m;

        sealed class Draft
        {
            public int ColonyId;
            public int Target;
            public readonly Dictionary<int, int> Counts = new();
        }

        static readonly Dictionary<int, Draft> _drafts = new();

        public static string StaffedPercent(double staffed)
            => (Math.Clamp(staffed, 0, 1) * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";

        public static long OpenPosts(WorkforceView view)
            => Math.Max(0, view.Target - view.Employed - view.Commuters);

        public static string? ContractReason(WorkforceView view, WorkforceContractRow row, long count)
        {
            if (count < 1)
                return "Enter a count of at least 1.";
            if (!row.CanContract)
                return "Relations must be Friendly both ways.";
            if (row.LabourPool <= 0)
                return "No labour available in this bloc's pool.";
            if (OpenPosts(view) <= 0)
                return "No open posts (raise Target to hire).";
            return null;
        }

        public static string? EndReason(WorkforceContractRow row, long count)
        {
            if (count < 1)
                return "Enter a count of at least 1.";
            if (row.Contracted <= 0)
                return "No commuters under contract.";
            return null;
        }

        public static string? RelocateReason(WorkforceContractRow row, long count, decimal funds)
        {
            if (count < 1)
                return "Enter a count of at least 1.";
            if (row.Contracted <= 0)
                return "No commuters to relocate.";
            decimal cost = RelocateFee * Math.Min(count, row.Contracted);
            if (funds < cost)
                return "Need " + cost.ToString("0", CultureInfo.InvariantCulture) + " cr (" + RelocateFee.ToString("0", CultureInfo.InvariantCulture) + " cr each).";
            return null;
        }

        public static string RelocateButtonLabel() => "Relocate (" + RelocateFee.ToString("0", CultureInfo.InvariantCulture) + " cr each)";

        /// <summary>One consumption good. Food and water use <see cref="Short"/>; 7b goods use <see cref="Met"/> (null before the first monthly draw).
        /// A <see cref="BonusOnly"/> good (spice) gives a bonus when met and costs nothing when short.
        /// <see cref="Rate"/> is kg per person a day for food and water, kg per 1,000 people a month for the monthly goods.</summary>
        public readonly record struct NeedGoodRow(
            string Name, double PerDay, long Stock, double? DaysOfStock, bool Short, bool? Met = null, bool MonthlyMet = false, bool BonusOnly = false,
            double Rate = 0);

        /// <summary>The consumption rows; spice only once the faction has spice as cargo.</summary>
        public static NeedGoodRow[] Goods(ColonyNeedsView needs)
        {
            var goods = new List<NeedGoodRow>
            {
                new NeedGoodRow("Food", needs.FoodPerDay, needs.FoodStock, needs.FoodDaysOfStock, needs.FoodShort,
                    Rate: needs.FoodPerPersonPerDay),
                new NeedGoodRow("Water", needs.WaterPerDay, needs.WaterStock, needs.WaterDaysOfStock, needs.WaterShort,
                    Rate: needs.WaterPerPersonPerDay),
                new NeedGoodRow("Consumer Goods", needs.ConsumerGoodsPerDay, needs.ConsumerGoodsStock, needs.ConsumerGoodsDaysOfStock, needs.ConsumerGoodsShort, needs.ConsumerGoodsMet, true,
                    Rate: needs.ConsumerGoodsPer1000PerMonth),
                new NeedGoodRow("Medical Supplies", needs.MedicalPerDay, needs.MedicalStock, needs.MedicalDaysOfStock, needs.MedicalShort, needs.MedicalMet, true,
                    Rate: needs.MedicalPer1000PerMonth),
                new NeedGoodRow("Luxury Goods", needs.LuxuryPerDay, needs.LuxuryStock, needs.LuxuryDaysOfStock, needs.LuxuryShort, needs.LuxuryMet, true,
                    Rate: needs.LuxuryPer1000PerMonth),
            };
            if (needs.SpiceKnown)
                goods.Add(new NeedGoodRow("Spice", needs.SpicePerDay, needs.SpiceStock, needs.SpiceDaysOfStock, false, needs.SpiceMet, true, true,
                    Rate: needs.SpicePer1000PerMonth));
            return goods.ToArray();
        }

        /// <summary>"+3 satisfaction" while last month's spice was met; otherwise "None (no penalty)".</summary>
        public static string SpiceBonusText(ColonyNeedsView needs)
            => needs.SpiceMet == true
                ? FormatSatisfactionDelta(needs.SpiceBonus) + " satisfaction"
                : "None (no penalty)";

        /// <summary>Today's worm hazard on a spice world: struck (and the harvest share lost) or calm (and the odds).</summary>
        public static string WormText(ColonyNeedsView needs)
        {
            string loss = Percent(needs.WormOutputLoss);
            if (needs.WormHarvestFactorToday < 1)
                return "Struck today: -" + loss + " spice harvest";
            return "Calm today (" + Percent(needs.WormChancePerDay) + " a day, -" + loss + " harvest on a strike)";
        }

        static string Percent(double share)
            => (share * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";

        /// <summary>
        /// "Water per person: 12.5 kg a day (comfortable)": the water tiers, under 1 kg dying of thirst, under 4 short, under 10
        /// rationed, 10 comfortable, more plenty (up to 200 kg).
        /// </summary>
        public static string WaterPerPersonText(double kg)
        {
            string tier = kg < 1 ? "dying of thirst" : kg < 4 ? "short" : kg < 9.95 ? "rationed" : kg < 10.5 ? "comfortable" : "plenty";
            return "Water per person: " + kg.ToString("0.#", CultureInfo.InvariantCulture) + " kg a day (" + tier + ")";
        }

        /// <summary>"0.5 kg per person a day".</summary>
        public static string FormatPerPersonPerDay(double kg)
            => kg.ToString("0.##", CultureInfo.InvariantCulture) + " kg per person a day";

        /// <summary>"2 kg per 1,000 people a month".</summary>
        public static string FormatPer1000PerMonth(double kg)
            => kg.ToString("0.##", CultureInfo.InvariantCulture) + " kg per 1,000 people a month";

        /// <summary>The row's per-person rate.</summary>
        public static string RateText(NeedGoodRow good)
            => good.MonthlyMet ? FormatPer1000PerMonth(good.Rate) : FormatPerPersonPerDay(good.Rate);

        public static string FormatPerDay(double amount)
            => amount.ToString("0.##", CultureInfo.InvariantCulture) + " a day";

        public static string FormatStock(long amount)
            => amount.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>"—" when the colony draws nothing from stock (a habitable world); otherwise days at today's use.</summary>
        public static string FormatDaysOfStock(double? days)
            => days is double d ? d.ToString("0.#", CultureInfo.InvariantCulture) + " days" : "—";

        /// <summary>The first short day, or null when supplied. <paramref name="now"/> is the current game date.</summary>
        public static DateTime? ShortageStartedOn(DateTime now, int? shortageDay)
            => shortageDay is int d ? now.Date.AddDays(-d) : null;

        public static string ShortageText(ColonyNeedsView needs, DateTime? now)
        {
            if (needs.ShortageDay is not int day)
                return string.IsNullOrEmpty(needs.ShortageState) ? "Supplied" : needs.ShortageState;
            if (now is DateTime date && ShortageStartedOn(date, day) is DateTime started)
                return needs.ShortageState + " since " + DateDisplay.FormatDate(started);
            return needs.ShortageState + " (day " + day.ToString(CultureInfo.InvariantCulture) + ")";
        }

        public static string SatisfactionText(ColonyNeedsView needs)
            => needs.Satisfaction.ToString("0.#", CultureInfo.InvariantCulture) + " / "
                + needs.SatisfactionTarget.ToString("0.#", CultureInfo.InvariantCulture);

        public static string FactorText(double factor)
            => factor.ToString("0.##", CultureInfo.InvariantCulture) + "×";

        /// <summary>"-" before the first monthly draw; "Met" or "Short" after; food and water stay Supplied/Short.</summary>
        public static string StatusText(NeedGoodRow good)
        {
            if (good.MonthlyMet)
                return good.Met is bool met ? (met ? "Met" : good.BonusOnly ? "Short (no penalty)" : "Short") : "-";
            return good.Short ? "Short" : "Supplied";
        }

        /// <summary>Drawn in the warning colour. A bonus-only good is never a warning.</summary>
        public static bool StatusIsShort(NeedGoodRow good)
            => good.MonthlyMet ? good.Met == false && !good.BonusOnly : good.Short;

        public static string FormatSatisfactionDelta(double delta)
            => delta.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture);

        public static string SatisfactionPartLine(SatisfactionPartView part)
            => part.Label + "  " + FormatSatisfactionDelta(part.Delta);

        public static void Display(int colonyId, WorkforceView view, GlobalUIState uiState, ColonyNeedsView? needs = null, DateTime? now = null,
            MigrationView? migration = null)
        {
            if (!_drafts.TryGetValue(colonyId, out var draft) || draft.ColonyId != colonyId)
            {
                draft = new Draft { ColonyId = colonyId, Target = (int)Math.Clamp(view.Target, 0, int.MaxValue) };
                _drafts[colonyId] = draft;
            }

            if (ImGui.BeginTable("##workforce-summary", 2, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg))
            {
                SummaryRow("Required", view.Required.ToString("N0"), "Staff the enabled installations need (CrewReq × count).");
                SummaryRow("Employed", view.Employed.ToString("N0"), "Own residents at work.");
                SummaryRow("Commuters", view.Commuters.ToString("N0"), "Contract staff from blocs on this body. They stay bloc residents.");
                SummaryRow("Civilians", view.Civilians.ToString("N0"), "Residents not at work. The academy, recruitment and NPC crews draw only from these.");
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                PlainText.Colored(Styles.DescriptiveColor, view.TargetSet ? "Target (set)" : "Target");
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(120f);
                ImGui.InputInt("##staff-target", ref draft.Target);
                if (draft.Target < 0)
                    draft.Target = 0;
                ImGui.SameLine();
                if (ImGui.Button("Apply"))
                    uiState.GameClient?.SubmitCommandAsync(new SetStaffTargetCommand(colonyId, draft.Target));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Wanted headcount (own staff plus commuters). Lay-offs apply at once; hiring ramps daily.");
                ImGui.SameLine();
                if (!view.TargetSet)
                    ImGui.BeginDisabled();
                if (ImGui.Button("Reset"))
                {
                    uiState.GameClient?.SubmitCommandAsync(new SetStaffTargetCommand(colonyId, null));
                    draft.Target = (int)Math.Clamp(view.Required, 0, int.MaxValue);
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Reset the target to Required.");
                if (!view.TargetSet)
                    ImGui.EndDisabled();
                ImGui.EndTable();
            }

            if (view.BaseStaffWagePerDay > 0 || view.StaffWagesPerMonth > 0)
            {
                ImGui.TextUnformatted("Staff wages " + Stringify.Money(view.StaffWagesPerMonth, 2, CultureInfo.CurrentCulture)
                    + " a month (" + Stringify.Money(view.StaffWagePerDay, 2, CultureInfo.CurrentCulture) + " a day each).");
                string exactWages = Stringify.MoneyExactTip(view.StaffWagesPerMonth, 2, CultureInfo.CurrentCulture);
                if (exactWages.Length > 0 && ImGui.IsItemHovered())
                    PlainText.Tooltip(exactWages + " a month");
                DrawWageLevel(colonyId, view, uiState);
            }

            if (needs != null)
                DrawConsumption(needs, now);

            if (migration != null)
            {
                ImGui.Spacing();
                MigrationDisplay.Display(migration);
            }

            ImGui.Spacing();
            ImGui.TextUnformatted("Tiers");
            if (ImGui.BeginTable("##workforce-tiers", 4, Styles.TableFlags | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Tier");
                ImGui.TableSetupColumn("Rank", ImGuiTableColumnFlags.WidthFixed, 50);
                ImGui.TableSetupColumn("Required");
                ImGui.TableSetupColumn("Staffed");
                ImGui.TableHeadersRow();
                foreach (var tier in view.Tiers)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(tier.Tier);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(tier.TierRank.ToString(CultureInfo.InvariantCulture));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(tier.Required.ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(StaffedPercent(tier.Staffed));
                }
                ImGui.EndTable();
                if (view.Tiers.Count == 0)
                    ImGui.TextDisabled("No tiers.");
            }

            ImGui.Spacing();
            ImGui.TextUnformatted("Facilities");
            if (ImGui.BeginTable("##workforce-facilities", 5, Styles.TableFlags | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY,
                    new Vector2(0, Math.Min(220f, ImGui.GetContentRegionAvail().Y * 0.4f))))
            {
                ImGui.TableSetupColumn("Facility");
                ImGui.TableSetupColumn("Count", ImGuiTableColumnFlags.WidthFixed, 50);
                ImGui.TableSetupColumn("Tier");
                ImGui.TableSetupColumn("Required");
                ImGui.TableSetupColumn("Staffed");
                ImGui.TableHeadersRow();
                foreach (var facility in view.Facilities)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(facility.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(facility.Count.ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(facility.Tier);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(facility.Required.ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(StaffedPercent(facility.Staffed));
                }
                ImGui.EndTable();
                if (view.Facilities.Count == 0)
                    ImGui.TextDisabled("No facilities.");
            }

            ImGui.Spacing();
            ImGui.TextUnformatted("Contracts");
            decimal funds = 0;
            var faction = uiState.GameClient?.Galaxy.Faction;
            if (faction != null)
                funds = faction.Funds - faction.AccruedThisMonth;

            if (ImGui.BeginTable("##workforce-contracts", 7, Styles.TableFlags | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Bloc");
                ImGui.TableSetupColumn("Contracted");
                ImGui.TableSetupColumn("Labour pool");
                ImGui.TableSetupColumn("Count", ImGuiTableColumnFlags.WidthFixed, 90);
                ImGui.TableSetupColumn("Contract", ImGuiTableColumnFlags.WidthFixed, 80);
                ImGui.TableSetupColumn("End", ImGuiTableColumnFlags.WidthFixed, 60);
                ImGui.TableSetupColumn("Relocate", ImGuiTableColumnFlags.WidthFixed, 160);
                ImGui.TableHeadersRow();
                foreach (var row in view.Contracts)
                {
                    if (!draft.Counts.TryGetValue(row.ColonyId, out int count))
                        count = 1;
                    ImGui.PushID(row.ColonyId);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.FactionName);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.Contracted.ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.LabourPool.ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(80f);
                    ImGui.InputInt("##count", ref count);
                    if (count < 1)
                        count = 1;
                    draft.Counts[row.ColonyId] = count;

                    ImGui.TableNextColumn();
                    ActionButton("Contract", ContractReason(view, row, count), () =>
                        uiState.GameClient?.SubmitCommandAsync(new ContractStaffCommand(colonyId, row.ColonyId, count)));

                    ImGui.TableNextColumn();
                    ActionButton("End", EndReason(row, count), () =>
                        uiState.GameClient?.SubmitCommandAsync(new ContractStaffCommand(
                            colonyId, row.ColonyId, -Math.Min(count, row.Contracted))));

                    ImGui.TableNextColumn();
                    ActionButton(RelocateButtonLabel(), RelocateReason(row, count, funds), () =>
                        uiState.GameClient?.SubmitCommandAsync(new RelocateCommutersCommand(
                            colonyId, row.ColonyId, Math.Min(count, row.Contracted))));
                    ImGui.PopID();
                }
                ImGui.EndTable();
                if (view.Contracts.Count == 0)
                    ImGui.TextDisabled("No other factions on this body.");
            }
        }

        /// <summary>The wage level tooltip: the trade-off either way.</summary>
        public const string WageLevelTip =
            "This colony's staff wage, as a share of the standard wage (own staff and commuters alike).\n"
            + "Higher wages cost more credits, but raise satisfaction and attract migrants.\n"
            + "Lower wages save credits, but reduce satisfaction, and an unhappy colony loses people.";

        /// <summary>"Wage level 120% ($2.40 a day each)".</summary>
        public static string WageLevelText(WorkforceView view, CultureInfo? culture = null)
            => "Wage level " + (view.WageLevel * 100).ToString("0", CultureInfo.InvariantCulture) + "% ("
                + Stringify.Money(view.StaffWagePerDay, 2, culture) + " a day each)";

        /// <summary>The level one step down or up, clamped to the engine's range (the engine clamps again).</summary>
        public static double StepWageLevel(double level, int steps)
            => Math.Clamp(Math.Round(level + steps * WageLevelStep, 1, MidpointRounding.AwayFromZero), MinWageLevel, MaxWageLevel);

        /// <summary>Mirrors the engine's range (Workforce.MinWageLevel / MaxWageLevel / WageLevelStep).</summary>
        public const double MinWageLevel = 0.0, MaxWageLevel = 3.0, WageLevelStep = 0.1;

        static void DrawWageLevel(int colonyId, WorkforceView view, GlobalUIState uiState)
        {
            bool atMin = view.WageLevel <= MinWageLevel;
            if (atMin)
                ImGui.BeginDisabled();
            if (ImGui.Button("-##wage-level"))
                uiState.GameClient?.SubmitCommandAsync(new SetColonyWageLevelCommand(colonyId, StepWageLevel(view.WageLevel, -1)));
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip("Lower the wage level by 10%.");
            if (atMin)
                ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.TextUnformatted(WageLevelText(view, CultureInfo.CurrentCulture));
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(WageLevelTip);
            ImGui.SameLine();
            bool atMax = view.WageLevel >= MaxWageLevel;
            if (atMax)
                ImGui.BeginDisabled();
            if (ImGui.Button("+##wage-level"))
                uiState.GameClient?.SubmitCommandAsync(new SetColonyWageLevelCommand(colonyId, StepWageLevel(view.WageLevel, 1)));
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip("Raise the wage level by 10%.");
            if (atMax)
                ImGui.EndDisabled();
            ImGui.SameLine();
            bool standard = view.WageLevel == 1.0;
            if (standard)
                ImGui.BeginDisabled();
            if (ImGui.Button("Standard##wage-level"))
                uiState.GameClient?.SubmitCommandAsync(new SetColonyWageLevelCommand(colonyId, 1.0));
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip("Back to the standard wage (100%).");
            if (standard)
                ImGui.EndDisabled();
        }

        static void DrawConsumption(ColonyNeedsView needs, DateTime? now)
        {
            ImGui.Spacing();
            ImGui.TextUnformatted("Consumption");
            if (ImGui.BeginTable("##workforce-needs", 6, Styles.TableFlags | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Good");
                ImGui.TableSetupColumn("Rate");
                ImGui.TableSetupColumn("Use");
                ImGui.TableSetupColumn("Stock");
                ImGui.TableSetupColumn("Days of stock");
                ImGui.TableSetupColumn("Status");
                ImGui.TableHeadersRow();
                foreach (var good in Goods(needs))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(good.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(RateText(good));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(FormatPerDay(good.PerDay));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(FormatStock(good.Stock));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(FormatDaysOfStock(good.DaysOfStock));
                    ImGui.TableNextColumn();
                    bool shortStatus = StatusIsShort(good);
                    if (shortStatus)
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                    ImGui.TextUnformatted(StatusText(good));
                    if (shortStatus)
                        ImGui.PopStyleColor();
                }
                ImGui.EndTable();
            }
            ImGui.TextUnformatted(WaterPerPersonText(needs.WaterPerPersonToday));
            if (ImGui.IsItemHovered())
                PlainText.Tooltip("Last month's average: " + needs.WaterPerPersonMonth.ToString("0.#", CultureInfo.InvariantCulture)
                    + " kg a day.\nUnder 1 kg people die of thirst; under 4 the colony is short; under 10 they ration (and leave if another need goes unmet);"
                    + "\nabove 10 they use the water buildings' spare output, up to 200 kg, for a satisfaction bonus.");

            if (ImGui.BeginTable("##workforce-needs-summary", 2, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg))
            {
                bool shorting = needs.ShortageState != "Supplied" && needs.ShortageDay != null;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(Styles.DescriptiveColor, "Shortage");
                ImGui.TableNextColumn();
                if (shorting)
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                ImGui.TextUnformatted(ShortageText(needs, now));
                if (shorting)
                    ImGui.PopStyleColor();
                SummaryRow("Deaths", needs.DeathsTotal.ToString("N0"), "Deaths from shortage since the clock started.");
                SummaryRow("Leavers", needs.LeftTotal.ToString("N0"), "People who left because of the shortage.");
                SatisfactionRow(needs);
                SummaryRow("Growth", FactorText(needs.GrowthFactor), "Population growth multiplier. 0 while short. Includes the goods growth factor.");
                SummaryRow("Output", FactorText(needs.OutputFactor), "Industry, mining and research multiplier.");
                SummaryRow("Medical", FactorText(needs.MedicalFactor), "Shortage-death multiplier: 0.5 while medical supplies are met, else 1.");
                SummaryRow("Goods growth", FactorText(needs.GoodsGrowthFactor), "Population growth from goods alone (already part of Growth).");
                SummaryRow("Migration pull", FactorText(needs.LuxuryMigrationPull), "Migration destination rank multiplier: 1.2 while luxuries are met, times the wage level pull (0.5 at 0%, 1 at 100%, 1.5 at 200%).");
                if (needs.SpiceKnown)
                    SummaryRow("Spice bonus", SpiceBonusText(needs), "Satisfaction target bonus while last month's spice was met. No penalty when it is short.");
                if (needs.WormsHere)
                    WormRow(needs);
                ImGui.EndTable();
            }
        }

        static void SatisfactionRow(ColonyNeedsView needs)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Satisfaction");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(SatisfactionText(needs));
            if (!ImGui.IsItemHovered())
                return;
            ImGui.BeginTooltip();
            ImGui.TextUnformatted("Current satisfaction and the target it moves toward (20% every 30 days).");
            foreach (var part in needs.SatisfactionParts)
                ImGui.TextUnformatted(SatisfactionPartLine(part));
            ImGui.EndTooltip();
        }

        static void WormRow(ColonyNeedsView needs)
        {
            bool struck = needs.WormHarvestFactorToday < 1;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Styles.DescriptiveColor, "Worms");
            ImGui.TableNextColumn();
            if (struck)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
            ImGui.TextUnformatted(WormText(needs));
            if (struck)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Worms now and then cost the spice harvesters part of a day's harvest. Other mines are safe.");
        }

        static void SummaryRow(string name, string value, string tip)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            PlainText.Colored(Styles.DescriptiveColor, name);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(value);
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(tip);
                ImGui.EndTooltip();
            }
        }

        static void ActionButton(string label, string? reason, Action submit)
        {
            if (reason != null)
                ImGui.BeginDisabled();
            if (ImGui.Button(label))
                submit();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && reason != null)
                PlainText.Tooltip(reason);
            if (reason != null)
                ImGui.EndDisabled();
        }
    }
}
